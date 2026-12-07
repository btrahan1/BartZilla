# BartZilla 🦖

Fast, native **peer-to-peer LAN file transfers** for Windows — a FileZilla-inspired dual-pane app with zero SMB/password friction and zero browser "Save As" dialogs.

Built with **.NET 9** (WinForms + WebView2 + embedded Kestrel). One PC runs the app; other PCs on the LAN are auto-discovered via UDP broadcast (or connected manually by IP). Transfers stream **disk → HTTP → disk** natively in C# — gigabytes never pass through JavaScript.

## Features

- **Dual-pane UI** (This PC ↔ Remote PC) with drive pills + free-space bars, breadcrumbs, bookmarks, search filter, multi-select, drag & drop, context menus, rename / new folder / delete.
- **LAN auto-discovery** — UDP beacon on port `8766` every 3 s; peers appear in the Remote dropdown automatically. Manual IP connect for broadcast-filtered networks.
- **Native transfer engine** — parallel transfers (2×), live MB/s + ETA, per-file progress bars, cancel / retry / clear, Active / Completed / Failed tabs, SSE live updates.
- **Folder transfers** — recursive walk + per-file queueing in both directions, with accurate total progress.
- **Conflict policies** — skip identical (size + mtime), overwrite, or rename-keep-both.
- **PIN auth** — remote filesystem endpoints require `X-BartZilla-Pin`; PINs are remembered per peer.
- **Streaming everything** — downloads use range-enabled `FileStream`s, uploads stream to `.bartzilla.part` then atomically rename with mtime preservation. 40+ GB files are fine.
- **System tray** — kaiju icon with Open / Copy LAN Address / Settings / Exit; optional minimize-to-tray.
- **Mobile fallback** — open `http://<pc-ip>:8765/` from a phone or tablet for a clean single-pane browser with PIN unlock, drag-drop upload zone, and download buttons.

## Build & Run (development)

```powershell
dotnet build
dotnet run
```

Requires the **.NET 9 SDK** and the **WebView2 Runtime** (preinstalled on Windows 11 / Edge; [download here](https://developer.microsoft.com/microsoft-edge/webview2/) for older systems).

## Publish (deploy to other PCs)

```powershell
.\publish.ps1
```

Produces `publish\BartZilla.exe` — a **self-contained single-file** build (~70 MB) that runs on any Windows 10/11 x64 PC **without installing .NET**. Copy the whole `publish\` folder (exe + `wwwroot\`) to the target machine and run it.

## Default settings

| Setting | Default | Where |
|---|---|---|
| HTTP port | `8765` | Settings gear (⚙) in the app |
| Discovery port | `8766` (UDP) | fixed |
| Home PIN | `1234` | Settings gear — clear it to disable PIN |
| Conflict policy | Skip identical | Settings gear |
| Config file | `%AppData%\BartZilla\settings.json` | |

## API surface (for curious tinkerers)

- `GET /api/info` — machine name, OS, LAN IPs, `requiresPin`
- `GET /api/fs/drives` · `GET /api/fs/list?path=` · `POST /api/fs/mkdir` · `POST /api/fs/rename` · `DELETE /api/fs/delete?path=`
- `GET /api/fs/download?path=` (streaming, range support) · `PUT /api/fs/upload?path=&mtime=` (streaming, atomic)
- `GET /api/fs/walk?path=` · `GET /api/fs/zip?path=` (streaming folder zip)
- `GET /api/transfers` · `GET /api/transfers/events` (SSE) · `POST /api/transfers/enqueue|cancel|retry|clear`
- `GET /api/peers` · `POST /api/peers/manual`
- `GET|POST /api/settings` (loopback only)

Remote `/api/fs/*` calls require the header `X-BartZilla-Pin: <pin>` when a PIN is configured.

## Project layout

```
BartZilla.csproj          net9.0-windows · WinForms · WebView2 · Kestrel
Program.cs                entry point, Kestrel host, API route wiring
MainForm.cs               dark WinForms window + WebView2 + system tray
KaijuIcon.cs              runtime-generated kaiju tray/app icon
SettingsService.cs        %AppData%\BartZilla\settings.json persistence
PeerDiscoveryService.cs   UDP 8766 beacon/listener + manual peers
FileApiEndpoints.cs       filesystem REST + streaming endpoints
TransferManager.cs        native streaming transfer queue (SSE status)
wwwroot\                  dark dual-pane UI (zero external CDNs)
publish.ps1               self-contained single-file publish
```