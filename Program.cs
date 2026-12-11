using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.StaticFiles;

namespace BartZilla;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        var settings = SettingsService.Load();

        var builder = WebApplication.CreateBuilder();
        builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.UseUrls($"http://0.0.0.0:{settings.Port}");
        builder.WebHost.ConfigureKestrel(options =>
        {
            // Allow multi-GB uploads/downloads with no body limits or rate timeouts.
            options.Limits.MaxRequestBodySize = null;
            options.Limits.MinRequestBodyDataRate = null;
            options.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(30);
            options.Limits.RequestHeadersTimeout = TimeSpan.FromMinutes(5);
        });

        builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
            policy.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));
        builder.Services.AddSingleton<TransferManager>();
        builder.Services.AddSingleton<PeerDiscoveryService>();

        var app = builder.Build();

        // Static files from wwwroot (copied next to the exe).
        var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (Directory.Exists(wwwroot))
        {
            app.UseDefaultFiles();
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(wwwroot),
                ContentTypeProvider = new FileExtensionContentTypeProvider()
            });
        }

        app.UseCors();

        // PIN gate for remote filesystem endpoints.
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path;
            if (!HttpMethods.IsOptions(ctx.Request.Method) && path.StartsWithSegments("/api/fs"))
            {
                var pin = SettingsService.Current.Pin;
                if (!string.IsNullOrEmpty(pin))
                {
                    // Localhost bypass: the app's own UI (WebView2) and any local process
                    // talking to 127.0.0.1 is trusted — the Local Pane must never prompt for a PIN.
                    // Only remote peers (non-loopback) must present X-BartZilla-Pin.
                    var isLoopback = ctx.Connection.RemoteIpAddress is null
                        || System.Net.IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress);

                    if (!isLoopback)
                    {
                        var provided = ctx.Request.Headers["X-BartZilla-Pin"].ToString();
                        if (provided != pin)
                        {
                            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            ctx.Response.ContentType = "application/json";
                            await ctx.Response.WriteAsync("{\"error\":\"PIN required\",\"code\":\"pin_required\"}", Encoding.UTF8);
                            return;
                        }
                    }
                }
            }
            await next();
        });

        app.MapFileApi();

        // ---- Transfer endpoints ----
        app.MapGet("/api/transfers", (TransferManager tm) => Results.Json(new
        {
            transfers = tm.GetAll().Select(t => t.ToDto()),
            overall = tm.GetOverallStats()
        }));

        app.MapGet("/api/transfers/events", async (HttpContext ctx, TransferManager tm, CancellationToken ct) =>
        {
            await tm.StreamStatusAsync(ctx.Response, ct);
        });

        app.MapPost("/api/transfers/enqueue", async (HttpContext ctx, TransferManager tm) =>
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
            var root = doc.RootElement;

            var direction = root.TryGetProperty("direction", out var d) ? d.GetString() ?? "upload" : "upload";
            var host = root.TryGetProperty("host", out var h) ? h.GetString() ?? "" : "";
            var port = root.TryGetProperty("port", out var p) ? p.GetInt32() : 8765;
            var pin = root.TryGetProperty("pin", out var pn) ? pn.GetString() ?? "" : "";

            var items = new List<TransferItem>();

            if (root.TryGetProperty("items", out var itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in itemsEl.EnumerateArray())
                {
                    var src = el.TryGetProperty("sourcePath", out var sp) ? sp.GetString() ?? "" : "";
                    var dst = el.TryGetProperty("destPath", out var dp) ? dp.GetString() ?? "" : "";
                    var isFolder = el.TryGetProperty("isFolder", out var f) && f.GetBoolean();
                    if (string.IsNullOrEmpty(src)) continue;
                    items.Add(new TransferItem
                    {
                        Direction = direction,
                        FileName = Path.GetFileName(src.TrimEnd('\\', '/')),
                        SourcePath = src,
                        DestPath = dst,
                        IsFolder = isFolder,
                        PeerHost = host,
                        PeerPort = port,
                        PeerPin = pin
                    });
                }
            }

            tm.EnqueueRange(items);
            return Results.Json(new { ok = true, count = items.Count });
        });

        app.MapPost("/api/transfers/cancel", async (HttpContext ctx, TransferManager tm) =>
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
            var id = doc.RootElement.TryGetProperty("id", out var i) ? i.GetString() : null;
            if (id != null) tm.Cancel(id);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/transfers/retry", async (HttpContext ctx, TransferManager tm) =>
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
            var id = doc.RootElement.TryGetProperty("id", out var i) ? i.GetString() : null;
            if (id != null) tm.Retry(id);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/transfers/clear", (TransferManager tm) =>
        {
            tm.ClearFinished();
            return Results.Json(new { ok = true });
        });

        // ---- Peers ----
        app.MapGet("/api/peers", (PeerDiscoveryService discovery) =>
            Results.Json(discovery.GetPeers().Select(p => new
            {
                machineName = p.MachineName,
                instanceId = p.InstanceId,
                host = p.Host,
                port = p.Port,
                version = p.Version,
                requiresPin = p.RequiresPin,
                isManual = p.IsManual
            })));

        app.MapPost("/api/peers/manual", async (HttpContext ctx, PeerDiscoveryService discovery) =>
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
            var host = doc.RootElement.TryGetProperty("host", out var h) ? h.GetString() : null;
            var port = doc.RootElement.TryGetProperty("port", out var p) ? p.GetInt32() : 8765;
            var name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (!string.IsNullOrWhiteSpace(host)) discovery.AddManualPeer(host, port, name);
            return Results.Json(new { ok = true });
        });

        // ---- Settings (local only) ----
        app.MapGet("/api/settings", () =>
        {
            var s = SettingsService.Current;
            return Results.Json(new
            {
                port = s.Port,
                pin = s.Pin,
                startMinimized = s.StartMinimized,
                conflictPolicy = s.ConflictPolicy.ToString(),
                minimizeToTray = s.MinimizeToTray
            });
        });

        app.MapPost("/api/settings", async (HttpContext ctx) =>
        {
            if (!IsLoopback(ctx))
            {
                return Results.StatusCode(403);
            }
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
            var root = doc.RootElement;
            var s = SettingsService.Current;
            if (root.TryGetProperty("pin", out var pin)) s.Pin = pin.GetString() ?? "";
            if (root.TryGetProperty("port", out var port) && port.GetInt32() is > 0 and <= 65535) s.Port = port.GetInt32();
            if (root.TryGetProperty("startMinimized", out var sm)) s.StartMinimized = sm.GetBoolean();
            if (root.TryGetProperty("minimizeToTray", out var mt)) s.MinimizeToTray = mt.GetBoolean();
            if (root.TryGetProperty("conflictPolicy", out var cp))
            {
                if (Enum.TryParse<ConflictPolicy>(cp.GetString(), true, out var policy)) s.ConflictPolicy = policy;
            }
            SettingsService.Save();
            return Results.Json(new { ok = true });
        });

        // ---- QR code (SVG, offline) ----
        app.MapGet("/api/qr", (string? text) =>
        {
            if (string.IsNullOrWhiteSpace(text))
                return Results.Json(new { error = "text parameter required" }, statusCode: 400);
            try
            {
                var svg = QrCodeSvg.GenerateSvg(text, ecLevel: 'M', margin: 4, moduleSize: 8,
                    darkColor: "#0b0e14", lightColor: "#ffffff");
                return Results.Content(svg, "image/svg+xml", Encoding.UTF8);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 500);
            }
        });

        // ---- LAN IP list (sorted: real home LAN first, virtual adapters last) ----
        app.MapGet("/api/lanips", () =>
        {
            var ips = FileApiEndpoints.GetLocalIPv4Addresses()
                .Select(ip => new { ip, score = IpScore(ip) })
                .OrderByDescending(x => x.score)
                .Select(x => x.ip)
                .ToList();
            return Results.Json(ips);
        });

        _ = app.RunAsync();

        var form = new MainForm(settings.Port);
        if (settings.StartMinimized)
        {
            form.WindowState = FormWindowState.Minimized;
            form.ShowInTaskbar = false;
            form.Hide();
        }
        Application.Run(form);

        try { app.StopAsync().GetAwaiter().GetResult(); } catch { }
    }

    private static bool IsLoopback(HttpContext ctx) =>
        ctx.Connection.RemoteIpAddress is null || IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress);

    /// <summary>
    /// Scores an IPv4 address for "best address to show a phone":
    /// real home LAN ranges first (192.168.x.x, 10.x.x.x), then other private
    /// ranges (172.16-31.x.x, e.g. WSL/Hyper-V virtual adapters), then anything else.
    /// </summary>
    private static int IpScore(string ip)
    {
        if (ip.StartsWith("192.168.")) return 100;
        if (ip.StartsWith("10.")) return 90;
        if (ip.StartsWith("172."))
        {
            var parts = ip.Split('.');
            if (parts.Length >= 2 && int.TryParse(parts[1], out var second) && second >= 16 && second <= 31)
                return 50; // private but likely a virtual adapter
        }
        return 10;
    }
}