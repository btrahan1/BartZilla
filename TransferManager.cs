using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BartZilla;

public class TransferItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Direction { get; set; } = "upload"; // upload = local->remote, download = remote->local
    public string FileName { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string DestPath { get; set; } = "";
    public long TotalBytes { get; set; }
    public long TransferredBytes { get; set; }
    public double SpeedBytesPerSec { get; set; }
    public double EtaSeconds { get; set; }
    public string Status { get; set; } = "queued"; // queued, active, completed, skipped, failed, cancelled
    public string? Error { get; set; }
    public string PeerHost { get; set; } = "";
    public int PeerPort { get; set; } = 8765;
    public string PeerPin { get; set; } = "";
    public bool IsFolder { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedUtc { get; set; }

    [JsonIgnore]
    public CancellationTokenSource? Cts { get; set; }

    public Dictionary<string, object> ToDto() => new()
    {
        ["id"] = Id,
        ["direction"] = Direction,
        ["fileName"] = FileName,
        ["sourcePath"] = SourcePath,
        ["destPath"] = DestPath,
        ["totalBytes"] = TotalBytes,
        ["transferredBytes"] = TransferredBytes,
        ["speedBytesPerSec"] = Math.Round(SpeedBytesPerSec, 0),
        ["etaSeconds"] = Math.Round(EtaSeconds, 0),
        ["status"] = Status,
        ["error"] = Error ?? "",
        ["isFolder"] = IsFolder,
        ["createdUtc"] = CreatedUtc.ToString("O"),
        ["completedUtc"] = CompletedUtc?.ToString("O") ?? ""
    };
}

public class TransferManager
{
    private const int MaxConcurrency = 2;
    private const int BufferSize = 1 << 20; // 1 MB

    private readonly ConcurrentQueue<TransferItem> _queue = new();
    private readonly List<TransferItem> _active = new();
    private readonly List<TransferItem> _finished = new(); // completed/skipped/failed/cancelled
    private readonly object _sync = new();
    private readonly HttpClient _http;
    private readonly System.Threading.Timer _processTimer;
    private bool _processing;

    public event Action? Changed;

    public TransferManager()
    {
        _http = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
        {
            // No overall timeout — multi-GB transfers must never be cut off.
            // (HttpClient.Timeout caps at ~24.8 days, so use Infinite.)
            Timeout = System.Threading.Timeout.InfiniteTimeSpan
        };
        _processTimer = new System.Threading.Timer(_ => Pump(), null, 250, 250);
    }

    public void Enqueue(TransferItem item)
    {
        item.Status = "queued";
        _queue.Enqueue(item);
        Changed?.Invoke();
        Pump();
    }

    public void EnqueueRange(IEnumerable<TransferItem> items)
    {
        foreach (var i in items) Enqueue(i);
    }

    public List<TransferItem> GetAll()
    {
        lock (_sync)
        {
            return _active.Concat(_finished).Concat(_queue).ToList();
        }
    }

    public List<TransferItem> GetActive()
    {
        lock (_sync) { return _active.ToList(); }
    }

    public List<TransferItem> GetFinished()
    {
        lock (_sync) { return _finished.ToList(); }
    }

    public void Cancel(string id)
    {
        TransferItem? item = Find(id);
        if (item == null) return;
        item.Cts?.Cancel();
        if (item.Status == "queued")
        {
            item.Status = "cancelled";
            item.CompletedUtc = DateTime.UtcNow;
            lock (_sync) { _finished.Add(item); }
            Changed?.Invoke();
        }
    }

    public void Retry(string id)
    {
        TransferItem? item = Find(id);
        if (item == null) return;
        if (item.Status is "failed" or "cancelled")
        {
            item.Status = "queued";
            item.Error = null;
            item.TransferredBytes = 0;
            item.SpeedBytesPerSec = 0;
            item.EtaSeconds = 0;
            item.Cts = null;
            lock (_sync) { _finished.Remove(item); }
            _queue.Enqueue(item);
            Changed?.Invoke();
            Pump();
        }
    }

    public void ClearFinished()
    {
        lock (_sync) { _finished.Clear(); }
        Changed?.Invoke();
    }

    public void Remove(string id)
    {
        lock (_sync)
        {
            _active.RemoveAll(t => t.Id == id);
            _finished.RemoveAll(t => t.Id == id);
        }
        Changed?.Invoke();
    }

    private TransferItem? Find(string id)
    {
        lock (_sync)
        {
            return _active.Concat(_finished).Concat(_queue).FirstOrDefault(t => t.Id == id);
        }
    }

    private void Pump()
    {
        lock (_sync)
        {
            if (_processing) return;
            _processing = true;
        }
        try
        {
            while (true)
            {
                TransferItem item;
                lock (_sync)
                {
                    if (_active.Count >= MaxConcurrency || _queue.IsEmpty) break;
                    if (!_queue.TryDequeue(out item!)) break;
                    if (item.Status == "cancelled") continue;
                    item.Status = "active";
                    item.Cts = new CancellationTokenSource();
                    _active.Add(item);
                }
                _ = Task.Run(() => ProcessAsync(item));
            }
        }
        finally
        {
            lock (_sync) { _processing = false; }
        }
    }

    private async Task ProcessAsync(TransferItem item)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (item.Direction == "upload")
                await UploadAsync(item, sw);
            else
                await DownloadAsync(item, sw);

            lock (_sync)
            {
                if (item.Status == "active") item.Status = "completed";
                item.CompletedUtc = DateTime.UtcNow;
                _active.Remove(item);
                _finished.Add(item);
            }
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                item.Status = "cancelled";
                item.CompletedUtc = DateTime.UtcNow;
                _active.Remove(item);
                _finished.Add(item);
            }
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                item.Status = "failed";
                item.Error = ex.Message;
                item.CompletedUtc = DateTime.UtcNow;
                _active.Remove(item);
                _finished.Add(item);
            }
        }
        finally
        {
            item.Cts?.Dispose();
            Changed?.Invoke();
        }
    }

    // ---------- Upload: local file -> remote PUT ----------

    private async Task UploadAsync(TransferItem item, Stopwatch sw)
    {
        var token = item.Cts!.Token;
        var fi = new FileInfo(item.SourcePath);
        item.TotalBytes = fi.Length;

        var destPath = ResolveConflict(item, fi.Length, fi.LastWriteTimeUtc);
        if (destPath == null) return; // skipped
        item.DestPath = destPath;

        var url = $"http://{item.PeerHost}:{item.PeerPort}/api/fs/upload?path={Uri.EscapeDataString(destPath)}&mtime={ToUnixMs(fi.LastWriteTimeUtc)}";
        using var request = new HttpRequestMessage(HttpMethod.Put, url);
        if (!string.IsNullOrEmpty(item.PeerPin))
            request.Headers.Add("X-BartZilla-Pin", item.PeerPin);

        await using var fs = new FileStream(item.SourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, BufferSize, FileOptions.SequentialScan);
        var progress = new ProgressStream(fs, item, sw);
        using var content = new StreamContent(progress, BufferSize);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content = content;

        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();

        item.TransferredBytes = item.TotalBytes;
        item.SpeedBytesPerSec = item.TotalBytes / Math.Max(sw.Elapsed.TotalSeconds, 0.001);
    }

    // ---------- Download: remote GET -> local file ----------

    private async Task DownloadAsync(TransferItem item, Stopwatch sw)
    {
        var token = item.Cts!.Token;

        // Conflict handling for downloads (local destination).
        if (File.Exists(item.DestPath))
        {
            var policy = SettingsService.Current.ConflictPolicy;
            if (policy == ConflictPolicy.SkipSame)
            {
                // We can't know remote size/mtime without an extra request; treat as overwrite-safe:
                // fetch headers first via a HEAD-like GET is not available, so just overwrite.
            }
            if (policy == ConflictPolicy.Rename)
            {
                var destDir = Path.GetDirectoryName(item.DestPath) ?? "";
                var name = Path.GetFileNameWithoutExtension(item.DestPath);
                var ext = Path.GetExtension(item.DestPath);
                for (int i = 1; i < 10000; i++)
                {
                    var candidate = Path.Combine(destDir, $"{name} ({i}){ext}");
                    if (!File.Exists(candidate)) { item.DestPath = candidate; break; }
                }
            }
        }

        var url = $"http://{item.PeerHost}:{item.PeerPort}/api/fs/download?path={Uri.EscapeDataString(item.SourcePath)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(item.PeerPin))
            request.Headers.Add("X-BartZilla-Pin", item.PeerPin);

        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();

        var totalFromHeader = response.Content.Headers.ContentLength;
        item.TotalBytes = totalFromHeader ?? 0;

        var destPath = item.DestPath;
        var partPath = destPath + ".bartzilla.part";
        var dir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        long lastBytes = 0;
        var lastTime = sw.Elapsed.TotalSeconds;

        await using var remoteStream = await response.Content.ReadAsStreamAsync(token);
        await using var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, FileOptions.SequentialScan);

        var buffer = new byte[BufferSize];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int read = await remoteStream.ReadAsync(buffer, token);
            if (read <= 0) break;
            await fileStream.WriteAsync(buffer.AsMemory(0, read), token);
            item.TransferredBytes += read;

            var now = sw.Elapsed.TotalSeconds;
            if (now - lastTime >= 0.5)
            {
                var delta = item.TransferredBytes - lastBytes;
                item.SpeedBytesPerSec = delta / (now - lastTime);
                item.EtaSeconds = item.SpeedBytesPerSec > 0
                    ? Math.Max(0, (item.TotalBytes - item.TransferredBytes) / item.SpeedBytesPerSec)
                    : 0;
                lastBytes = item.TransferredBytes;
                lastTime = now;
            }
        }

        fileStream.Flush();
        fileStream.Close();

        if (File.Exists(destPath)) File.Delete(destPath);
        File.Move(partPath, destPath);

        item.TransferredBytes = item.TotalBytes > 0 ? item.TotalBytes : item.TransferredBytes;
        item.SpeedBytesPerSec = item.TotalBytes / Math.Max(sw.Elapsed.TotalSeconds, 0.001);
    }

    // ---------- Conflict resolution ----------

    /// <summary>Returns the final destination path, or null if the transfer should be skipped.</summary>
    private string? ResolveConflict(TransferItem item, long size, DateTime mtimeUtc)
    {
        var policy = SettingsService.Current.ConflictPolicy;
        var dest = item.DestPath;

        if (!File.Exists(dest)) return dest;

        switch (policy)
        {
            case ConflictPolicy.SkipSame:
                var existing = new FileInfo(dest);
                if (existing.Length == size &&
                    Math.Abs((existing.LastWriteTimeUtc - mtimeUtc).TotalSeconds) < 2)
                {
                    lock (_sync)
                    {
                        item.Status = "skipped";
                        item.CompletedUtc = DateTime.UtcNow;
                        _active.Remove(item);
                        _finished.Add(item);
                    }
                    return null;
                }
                return dest; // not identical -> overwrite

            case ConflictPolicy.Overwrite:
                return dest;

            case ConflictPolicy.Rename:
            default:
                var dir = Path.GetDirectoryName(dest) ?? "";
                var name = Path.GetFileNameWithoutExtension(dest);
                var ext = Path.GetExtension(dest);
                for (int i = 1; i < 10000; i++)
                {
                    var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
                    if (!File.Exists(candidate)) return candidate;
                }
                return dest + ".copy";
        }
    }

    private static long ToUnixMs(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    // ---------- SSE status stream ----------

    public async Task StreamStatusAsync(HttpResponse response, CancellationToken ct)
    {
        response.Headers.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";

        var jsonOpts = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var lastSent = DateTime.MinValue;

        while (!ct.IsCancellationRequested && !response.HttpContext.RequestAborted.IsCancellationRequested)
        {
            if ((DateTime.UtcNow - lastSent).TotalMilliseconds >= 250)
            {
                lastSent = DateTime.UtcNow;
                var payload = JsonSerializer.Serialize(new
                {
                    transfers = GetAll().Select(t => t.ToDto()),
                    overall = GetOverallStats()
                }, jsonOpts);

                var bytes = Encoding.UTF8.GetBytes($"data: {payload}\n\n");
                await response.Body.WriteAsync(bytes, ct);
                await response.Body.FlushAsync(ct);
            }
            await Task.Delay(100, ct);
        }
    }

    public Dictionary<string, object> GetOverallStats()
    {
        lock (_sync)
        {
            var active = _active.Where(t => t.Status == "active").ToList();
            var totalSpeed = active.Sum(t => t.SpeedBytesPerSec);
            var totalBytes = active.Sum(t => t.TotalBytes);
            var doneBytes = active.Sum(t => t.TransferredBytes);
            var eta = totalSpeed > 0 ? (totalBytes - doneBytes) / totalSpeed : 0;
            return new Dictionary<string, object>
            {
                ["speedBytesPerSec"] = Math.Round(totalSpeed, 0),
                ["etaSeconds"] = Math.Round(eta, 0),
                ["activeCount"] = active.Count,
                ["queuedCount"] = _queue.Count,
                ["totalBytes"] = totalBytes,
                ["transferredBytes"] = doneBytes
            };
        }
    }
}

/// <summary>Wraps a stream and reports read progress + live speed on the owning TransferItem.</summary>
file sealed class ProgressStream : Stream
{
    private readonly Stream _inner;
    private readonly TransferItem _item;
    private readonly Stopwatch _sw;
    private long _lastBytes;
    private double _lastSeconds;

    public ProgressStream(Stream inner, TransferItem item, Stopwatch sw)
    {
        _inner = inner;
        _item = item;
        _sw = sw;
        _lastSeconds = sw.Elapsed.TotalSeconds;
    }

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int read = _inner.Read(buffer, offset, count);
        Report(read);
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int read = await _inner.ReadAsync(buffer, cancellationToken);
        Report(read);
        return read;
    }

    private void Report(int read)
    {
        if (read <= 0) return;
        _item.TransferredBytes += read;
        var now = _sw.Elapsed.TotalSeconds;
        if (now - _lastSeconds >= 0.4)
        {
            var delta = _item.TransferredBytes - _lastBytes;
            _item.SpeedBytesPerSec = delta / (now - _lastSeconds);
            _item.EtaSeconds = _item.SpeedBytesPerSec > 0 && _item.TotalBytes > 0
                ? Math.Max(0, (_item.TotalBytes - _item.TransferredBytes) / _item.SpeedBytesPerSec)
                : 0;
            _lastBytes = _item.TransferredBytes;
            _lastSeconds = now;
        }
    }

    public override void Flush() => _inner.Flush();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }
}