using System.IO.Compression;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace BartZilla;

public record FsEntry(string Name, string FullPath, bool IsDir, long Size, string ModifiedUtc);

public record WalkEntry(string RelativePath, long Size);

public static class FileApiEndpoints
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public static void MapFileApi(this WebApplication app)
    {
        // ---- Info ----
        app.MapGet("/api/info", (HttpContext ctx) =>
        {
            var settings = SettingsService.Current;
            var ips = GetLocalIPv4Addresses();
            return Results.Json(new
            {
                machineName = Environment.MachineName,
                os = Environment.OSVersion.ToString(),
                version = "1.0.0",
                requiresPin = !string.IsNullOrEmpty(settings.Pin),
                localIps = ips,
                userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                isLocal = IsLoopback(ctx)
            }, JsonOpts);
        });

        // ---- Drives ----
        app.MapGet("/api/fs/drives", () =>
        {
            var list = new List<object>();
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!drive.IsReady) continue;
                        list.Add(new
                        {
                            name = drive.Name,
                            label = string.IsNullOrEmpty(drive.VolumeLabel) ? drive.Name.TrimEnd('\\') : drive.VolumeLabel,
                            totalBytes = drive.TotalSize,
                            freeBytes = drive.TotalFreeSpace,
                            driveFormat = drive.DriveFormat
                        });
                    }
                    catch { /* skip inaccessible drives */ }
                }
            }
            catch { }
            return Results.Json(list, JsonOpts);
        });

        // ---- List directory ----
        app.MapGet("/api/fs/list", (string path) =>
        {
            if (!TryNormalize(path, out var full, out var err)) return Results.Json(new { error = err }, JsonOpts, statusCode: 400);
            if (!Directory.Exists(full)) return Results.Json(new { error = "Directory not found." }, JsonOpts, statusCode: 404);

            var entries = new List<FsEntry>();
            try
            {
                foreach (var dir in SafeEnumerateDirectories(full))
                {
                    try
                    {
                        var di = new DirectoryInfo(dir);
                        entries.Add(new FsEntry(di.Name, di.FullName, true, 0, SafeUtc(di)));
                    }
                    catch { }
                }
                foreach (var file in SafeEnumerateFiles(full))
                {
                    try
                    {
                        var fi = new FileInfo(file);
                        entries.Add(new FsEntry(fi.Name, fi.FullName, false, fi.Length, SafeUtc(fi)));
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, JsonOpts, statusCode: 403);
            }

            var sorted = entries
                .OrderByDescending(e => e.IsDir)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return Results.Json(new { path = full, entries = sorted }, JsonOpts);
        });

        // ---- Create directory ----
        app.MapPost("/api/fs/mkdir", async (HttpContext ctx) =>
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
            var path = doc.RootElement.TryGetProperty("path", out var p) ? p.GetString() : null;
            if (string.IsNullOrWhiteSpace(path)) return Results.Json(new { error = "path required" }, JsonOpts, statusCode: 400);
            if (!TryNormalize(path, out var full, out var err)) return Results.Json(new { error = err }, JsonOpts, statusCode: 400);
            try
            {
                Directory.CreateDirectory(full);
                return Results.Json(new { ok = true, path = full }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, JsonOpts, statusCode: 500);
            }
        });

        // ---- Rename ----
        app.MapPost("/api/fs/rename", async (HttpContext ctx) =>
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
            var oldPath = doc.RootElement.TryGetProperty("oldPath", out var o) ? o.GetString() : null;
            var newPath = doc.RootElement.TryGetProperty("newPath", out var n) ? n.GetString() : null;
            if (string.IsNullOrWhiteSpace(oldPath) || string.IsNullOrWhiteSpace(newPath))
                return Results.Json(new { error = "oldPath and newPath required" }, JsonOpts, statusCode: 400);
            if (!TryNormalize(oldPath, out var oldFull, out var err1)) return Results.Json(new { error = err1 }, JsonOpts, statusCode: 400);
            if (!TryNormalize(newPath, out var newFull, out var err2)) return Results.Json(new { error = err2 }, JsonOpts, statusCode: 400);
            try
            {
                if (Directory.Exists(oldFull)) Directory.Move(oldFull, newFull);
                else if (File.Exists(oldFull)) File.Move(oldFull, newFull);
                else return Results.Json(new { error = "Source not found." }, JsonOpts, statusCode: 404);
                return Results.Json(new { ok = true }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, JsonOpts, statusCode: 500);
            }
        });

        // ---- Delete ----
        app.MapDelete("/api/fs/delete", (string path) =>
        {
            if (!TryNormalize(path, out var full, out var err)) return Results.Json(new { error = err }, JsonOpts, statusCode: 400);
            try
            {
                if (Directory.Exists(full)) { Directory.Delete(full, true); return Results.Json(new { ok = true }, JsonOpts); }
                if (File.Exists(full)) { File.Delete(full); return Results.Json(new { ok = true }, JsonOpts); }
                return Results.Json(new { error = "Not found." }, JsonOpts, statusCode: 404);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, JsonOpts, statusCode: 500);
            }
        });

        // ---- Streaming download ----
        app.MapGet("/api/fs/download", (string path) =>
        {
            if (!TryNormalize(path, out var full, out var err)) return Results.Json(new { error = err }, JsonOpts, statusCode: 400);
            if (!File.Exists(full)) return Results.Json(new { error = "File not found." }, JsonOpts, statusCode: 404);

            FileStream fs;
            try { fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan); }
            catch (Exception ex) { return Results.Json(new { error = ex.Message }, JsonOpts, statusCode: 500); }

            return Results.Stream(fs, "application/octet-stream", enableRangeProcessing: true);
        });

        // ---- Streaming upload (.part + atomic rename + mtime) ----
        app.MapPut("/api/fs/upload", async (HttpContext ctx, string path, long? mtime) =>
        {
            if (!TryNormalize(path, out var full, out var err)) return Results.Json(new { error = err }, JsonOpts, statusCode: 400);
            var partPath = full + ".bartzilla.part";
            try
            {
                var dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                await using (var target = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.SequentialScan))
                {
                    await ctx.Request.Body.CopyToAsync(target);
                }

                if (File.Exists(full)) File.Delete(full);
                File.Move(partPath, full);

                if (mtime.HasValue && mtime.Value > 0)
                {
                    try { File.SetLastWriteTimeUtc(full, DateTimeOffset.FromUnixTimeMilliseconds(mtime.Value).UtcDateTime); }
                    catch { }
                }
                return Results.Json(new { ok = true, path = full }, JsonOpts);
            }
            catch (Exception ex)
            {
                try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                return Results.Json(new { error = ex.Message }, JsonOpts, statusCode: 500);
            }
        });

        // ---- Recursive walk ----
        app.MapGet("/api/fs/walk", (string path) =>
        {
            if (!TryNormalize(path, out var full, out var err)) return Results.Json(new { error = err }, JsonOpts, statusCode: 400);
            if (!Directory.Exists(full)) return Results.Json(new { error = "Directory not found." }, JsonOpts, statusCode: 404);

            var results = new List<WalkEntry>();
            var stack = new Stack<string>();
            stack.Push(full);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                try
                {
                    foreach (var dir in SafeEnumerateDirectories(current))
                        stack.Push(dir);
                    foreach (var file in SafeEnumerateFiles(current))
                    {
                        try
                        {
                            var fi = new FileInfo(file);
                            results.Add(new WalkEntry(Path.GetRelativePath(full, file), fi.Length));
                        }
                        catch { }
                    }
                }
                catch { /* skip inaccessible */ }
            }

            return Results.Json(new { path = full, files = results }, JsonOpts);
        });

        // ---- Streaming folder zip ----
        app.MapGet("/api/fs/zip", (string path) =>
        {
            if (!TryNormalize(path, out var full, out var err)) return Results.Json(new { error = err }, JsonOpts, statusCode: 400);
            if (!Directory.Exists(full)) return Results.Json(new { error = "Directory not found." }, JsonOpts, statusCode: 404);

            var folderName = new DirectoryInfo(full).Name;
            if (string.IsNullOrEmpty(folderName)) folderName = "folder";

            // ZipArchive writes its central directory synchronously on Dispose, which Kestrel
            // rejects on the raw response stream. Build into a MemoryStream (async writes) and
            // stream the finished archive to the client instead.
            return Results.Stream(async stream =>
            {
                using var ms = new MemoryStream();
                using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var root = new DirectoryInfo(full);
                    foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories))
                    {
                        try
                        {
                            var entryName = Path.GetRelativePath(root.Parent?.FullName ?? root.FullName, file.FullName)
                                                .Replace('\\', '/');
                            var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression);
                            await using var entryStream = entry.Open();
                            await using var fileStream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
                            await fileStream.CopyToAsync(entryStream);
                        }
                        catch { /* skip unreadable files */ }
                    }
                }
                ms.Position = 0;
                await ms.CopyToAsync(stream);
            }, "application/zip");
        });
    }

    // ---------- helpers ----------

    private static bool IsLoopback(HttpContext ctx) =>
        ctx.Connection.RemoteIpAddress is null ||
        System.Net.IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress);

    private static bool TryNormalize(string? path, out string full, out string error)
    {
        full = "";
        error = "";
        if (string.IsNullOrWhiteSpace(path)) { error = "path is required."; return false; }
        try
        {
            full = Path.GetFullPath(path.Trim());
            return true;
        }
        catch (Exception ex)
        {
            error = "Invalid path: " + ex.Message;
            return false;
        }
    }

    private static string SafeUtc(FileSystemInfo info)
    {
        try { return info.LastWriteTimeUtc.ToString("O"); }
        catch { return ""; }
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string path)
    {
        string[] items;
        try { items = Directory.GetDirectories(path); }
        catch (Exception) { yield break; }
        foreach (var i in items) yield return i;
    }

    private static IEnumerable<string> SafeEnumerateFiles(string path)
    {
        string[] items;
        try { items = Directory.GetFiles(path); }
        catch (Exception) { yield break; }
        foreach (var i in items) yield return i;
    }

    public static List<string> GetLocalIPv4Addresses()
    {
        var list = new List<string>();
        try
        {
            foreach (var ip in System.Net.Dns.GetHostAddresses(System.Net.Dns.GetHostName()))
            {
                if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(ip))
                    list.Add(ip.ToString());
            }
        }
        catch { }
        return list;
    }
}