# BartZilla — Architecture & Technical Spec

**BartZilla** is a fast, native Windows peer-to-peer LAN file transfer app inspired by FileZilla: dual-pane (**Local PC** on the left, **Remote PC** on the right), drag-and-drop files & folders in either direction, a live transfer queue with MB/s and progress bars, UDP LAN auto-discovery, and zero Windows SMB/password or browser "Save As" friction.

## Tech Stack & Project Configuration
- **Framework:** `.NET 9` (`net9.0-windows`) WinForms + `Microsoft.Web.WebView2` (`1.0.4314.35`)
- **Embedded HTTP Server:** ASP.NET Core **Kestrel** via `<FrameworkReference Include="Microsoft.AspNetCore.App" />` inside `BartZilla.csproj` (NOT `System.Net.HttpListener`, which requires Windows admin `netsh` URL ACLs to bind LAN interfaces).
- **Kestrel Settings:**
  - Listen on `http://0.0.0.0:<port>` (default port `8765`, configurable in settings).
  - Set `options.Limits.MaxRequestBodySize = null;` and disable min request body data rate timeouts so 40+ GB `.gguf` files transfer cleanly at any Wi-Fi/LAN speed.
  - Serve `wwwroot/` static files so the WebView2 UI loads from `http://localhost:<port>/` (and phones/tablets on the LAN can also visit `http://<ip>:<port>/` to use a clean mobile upload/download fallback!).
- **Single-File Friendly:** Keep all frontend assets (`index.html`, `style.css`, `app.js`) self-contained in `wwwroot/` with zero external CDN dependencies.

## Core Architecture
1. **LAN Auto-Discovery (`PeerDiscoveryService.cs`):**
   - UDP broadcast beacon on port `8766` every 3 seconds announcing `{ machineName, instanceId, port, version, requiresPin }`.
   - Listens on UDP `8766` (with `ReuseAddress = true` and `EnableBroadcast = true`) to maintain a live list of discovered peers on the LAN (pruning peers unseen for >12 seconds), plus support for manually adding/connecting by IP (`192.168.0.x:8765`) for networks where UDP broadcast is filtered.
2. **Simple Shared Home PIN Auth (`SettingsService.cs`):**
   - Persists settings in `%AppData%\BartZilla\settings.json`: `Port` (default `8765`), `Pin` (default `"1234"`, editable in UI, can be cleared to disable), `RememberedPeerPins` (dictionary of `peerId -> pin` so you only enter a peer's PIN once), `StartMinimized`, `ConflictPolicy` (`skip_same`, `overwrite`, `rename`).
   - All remote `/api/fs/*` endpoints require header `X-BartZilla-Pin` matching the host's configured PIN (if a PIN is set). Local loopback requests from the app's own WebView2 UI include a per-session local token or localhost bypass for the **Local Pane** endpoints (`/api/local/*`).
3. **Filesystem & Streaming API (`FileApiEndpoints.cs`):**
   - `GET /api/info` — Machine name, OS, version, `requiresPin`, local LAN IPv4 addresses.
   - `GET /api/fs/drives` — Ready logical drives (`C:\`, `D:\`, etc.) with volume label, total size, free space.
   - `GET /api/fs/list?path=...` — Directories & files sorted (folders first, then alphabetical) with `name`, `fullPath`, `isDir`, `size`, `modifiedUtc`. Gracefully skips inaccessible system items without crashing.
   - `POST /api/fs/mkdir` — Create directory.
   - `POST /api/fs/rename` — Rename file or folder.
   - `DELETE /api/fs/delete` — Delete file or folder (with confirmation in UI).
   - `GET /api/fs/download?path=...` — Raw streaming file download (`FileStream` with `enableRangeProcessing: true`, zero full-file RAM buffering).
   - `PUT /api/fs/upload?path=...&mtime=...` — Raw streaming file upload directly to disk (`Stream.CopyToAsync` into a `.bartzilla.part` temp file, then atomic rename on completion and optional `LastWriteTimeUtc` preservation).
   - `GET /api/fs/walk?path=...` — Recursively lists relative file paths & sizes under a folder so folder transfers can be queued file-by-file with accurate total progress.
   - `GET /api/fs/zip?path=...` — Streaming `.zip` download of a folder (handy for phone/tablet browser fallback).
4. **Native Transfer Engine (`TransferManager.cs`):**
   - Runs inside the C# host process so **Local ↔ Remote** transfers stream directly disk-to-HTTP-to-disk without passing gigabytes through WebView2 JavaScript!
   - Supports queuing individual files or entire recursive folders in either direction (**Upload: Local → Remote** or **Download: Remote → Local**).
   - Tracks per-item and overall progress: `id`, `direction`, `fileName`, `sourcePath`, `destPath`, `totalBytes`, `transferredBytes`, `speedBytesPerSec`, `etaSeconds`, `status` (`queued`, `active`, `completed`, `skipped`, `failed`, `cancelled`), `error`.
   - Configurable concurrency (default 2 parallel transfers) + conflict handling (**Skip identical size & mtime**, **Overwrite**, **Rename**).
   - Pause/cancel individual jobs or clear completed jobs.
   - Pushes live progress updates (throttled ~4–5×/sec) via SSE (`GET /api/transfers/events`) or polling (`GET /api/transfers`).
5. **Windows Desktop & System Tray (`MainForm.cs`):**
   - Clean dark-themed WinForms window hosting `WebView2` (`http://localhost:<port>/`).
   - System tray icon (`NotifyIcon`) with context menu: **Open BartZilla**, **Copy LAN Address**, **Settings**, **Exit**.
   - Closing the window optionally minimizes to tray (or exits cleanly with a toggle) so BartZilla can stay running quietly in the background on every PC.
   - Custom BartZilla kaiju-themed vector SVG favicon/app branding.

## Dual-Pane FileZilla-Style UI (`wwwroot/`)
- **Top Bar:** BartZilla kaiju logo + title, **This PC** hostname & LAN IP pill, **Remote PC** dropdown (auto-populated from UDP LAN discovery + manual IP/port connect box + PIN prompt when needed), **Settings** gear modal (PIN, Port, Conflict Policy, Minimize-to-Tray).
- **Main Split View (Resizable Dual-Pane):**
  - **Left Pane (Local PC):** Drive selector pills (`C:\`, `D:\`...) with free-space bars, clickable breadcrumb path bar, quick-jump bookmarks (`Desktop`, `Downloads`, `Projects`), search/filter box, refresh/up/new-folder/rename/delete toolbar, sortable table (Name, Size, Modified).
  - **Right Pane (Remote PC):** Same crisp controls for the selected remote peer (or a friendly "Waiting for peers on your LAN... Run BartZilla on another PC or enter an IP" empty state).
  - **Transfers:** Drag-and-drop files or folders from Left → Right or Right → Left, plus explicit **Upload →** and **← Download** action buttons, multi-select (`Ctrl+Click`, `Shift+Click`, checkboxes), and right-click context menu.
- **Bottom Panel (Live Transfer Queue):**
  - Tabs: **Active & Queued**, **Completed**, **Failed**.
  - Overall speed (MB/s), ETA, total progress bar, per-file progress bars, cancel/retry/clear buttons.
- **Responsive Mobile Fallback:** When opened from a non-localhost browser (e.g., phone visiting `http://192.168.0.104:8765`), shows a clean single-pane remote browser with PIN unlock, multi-file upload dropzone, and direct download / folder-zip buttons.
