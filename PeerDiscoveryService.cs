using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BartZilla;

public class PeerInfo
{
    public string MachineName { get; set; } = "";
    public string InstanceId { get; set; } = "";
    public int Port { get; set; }
    public string Version { get; set; } = "1.0.0";
    public bool RequiresPin { get; set; }
    public string Host { get; set; } = "";
    public DateTime LastSeenUtc { get; set; }
    public bool IsManual { get; set; }
}

public class PeerDiscoveryService : IDisposable
{
    public const int DiscoveryPort = 8766;
    private const int BeaconIntervalMs = 3000;
    private const int PruneAfterMs = 12000;

    private readonly UdpClient _listener;
    private readonly UdpClient _broadcaster = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly System.Threading.Timer _beaconTimer;
    private readonly string _instanceId = Guid.NewGuid().ToString("N")[..12];
    private readonly List<PeerInfo> _peers = new();
    private readonly object _sync = new();

    public event Action? PeersChanged;

    public PeerDiscoveryService()
    {
        _listener = new UdpClient(new IPEndPoint(IPAddress.Any, DiscoveryPort));
        _listener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _listener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Broadcast, true);
        _listener.EnableBroadcast = true;

        _ = Task.Run(ListenLoopAsync);

        _beaconTimer = new System.Threading.Timer(_ => SendBeacon(), null, 500, BeaconIntervalMs);
    }

    private void SendBeacon()
    {
        try
        {
            var settings = SettingsService.Current;
            var payload = JsonSerializer.Serialize(new
            {
                type = "bartzilla-beacon",
                machineName = Environment.MachineName,
                instanceId = _instanceId,
                port = settings.Port,
                version = "1.0.0",
                requiresPin = !string.IsNullOrEmpty(settings.Pin)
            });

            var bytes = Encoding.UTF8.GetBytes(payload);
            _broadcaster.Send(bytes, bytes.Length, new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));
        }
        catch
        {
            // Network hiccup; ignore.
        }
    }

    private async Task ListenLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var result = await _listener.ReceiveAsync(_cts.Token);
                var text = Encoding.UTF8.GetString(result.Buffer);
                HandleBeacon(text, result.RemoteEndPoint);
            }
            catch (OperationCanceledException) { break; }
            catch
            {
                await Task.Delay(200);
            }
        }
    }

    private void HandleBeacon(string text, IPEndPoint remote)
    {
        try
        {
            var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("type", out var typeEl) ||
                typeEl.GetString() != "bartzilla-beacon") return;
            if (!doc.RootElement.TryGetProperty("instanceId", out var idEl)) return;

            var instanceId = idEl.GetString() ?? "";
            if (string.IsNullOrEmpty(instanceId) || instanceId == _instanceId) return;

            var peer = new PeerInfo
            {
                MachineName = doc.RootElement.TryGetProperty("machineName", out var mn) ? mn.GetString() ?? remote.Address.ToString() : remote.Address.ToString(),
                InstanceId = instanceId,
                Port = doc.RootElement.TryGetProperty("port", out var p) ? p.GetInt32() : 8765,
                Version = doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() ?? "1.0.0" : "1.0.0",
                RequiresPin = doc.RootElement.TryGetProperty("requiresPin", out var rp) && rp.GetBoolean(),
                Host = remote.Address.ToString(),
                LastSeenUtc = DateTime.UtcNow
            };

            lock (_sync)
            {
                var existing = _peers.Find(p => p.InstanceId == instanceId);
                if (existing != null)
                {
                    existing.LastSeenUtc = peer.LastSeenUtc;
                    existing.Port = peer.Port;
                    existing.Host = peer.Host;
                    existing.RequiresPin = peer.RequiresPin;
                    existing.MachineName = peer.MachineName;
                }
                else
                {
                    _peers.Add(peer);
                }
            }

            PeersChanged?.Invoke();
        }
        catch
        {
            // Malformed beacon; ignore.
        }
    }

    public List<PeerInfo> GetPeers()
    {
        var cutoff = DateTime.UtcNow.AddMilliseconds(-PruneAfterMs);
        lock (_sync)
        {
            _peers.RemoveAll(p => !p.IsManual && p.LastSeenUtc < cutoff);
            return _peers.ToList();
        }
    }

    public void AddManualPeer(string host, int port, string? machineName = null)
    {
        if (string.IsNullOrWhiteSpace(host)) return;
        host = host.Trim();
        if (host.Contains("://")) host = host.Split("://", 2)[1];
        if (host.Contains(':')) host = host.Split(':', 2)[0];

        lock (_sync)
        {
            var existing = _peers.Find(p => p.IsManual && p.Host == host && p.Port == port);
            if (existing != null)
            {
                existing.LastSeenUtc = DateTime.UtcNow;
            }
            else
            {
                _peers.Add(new PeerInfo
                {
                    MachineName = machineName ?? host,
                    InstanceId = "manual-" + host + ":" + port,
                    Host = host,
                    Port = port,
                    IsManual = true,
                    LastSeenUtc = DateTime.UtcNow,
                    RequiresPin = true
                });
            }
        }

        PeersChanged?.Invoke();
    }

    public void RemovePeer(string instanceId)
    {
        lock (_sync)
        {
            _peers.RemoveAll(p => p.InstanceId == instanceId);
        }
        PeersChanged?.Invoke();
    }

    public void Dispose()
    {
        _cts.Cancel();
        _beaconTimer.Dispose();
        _listener.Dispose();
        _broadcaster.Dispose();
    }
}

