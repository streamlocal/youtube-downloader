# YouTube Downloader

A native macOS (Apple Silicon / `arm64`, macOS 13+) SwiftUI and Windows (x64, Windows 10/11) .NET 9 WPF desktop app for downloading YouTube videos with quality selection, file size estimation, drag-and-drop links, completion notifications, and crash-safe resume recovery.

## Download

Get the latest builds from the [Releases](https://github.com/streamlocal/youtube-downloader/releases/latest) page:

- **macOS (Apple Silicon / `arm64`, macOS 13+)**: Download `YouTube-Downloader-1.4-arm64.zip`, unzip it, and move `YouTube Downloader.app` into `Applications`. (The bundle is ad-hoc signed; if macOS blocks the first launch, Control-click the app and choose **Open**, or allow it in **System Settings → Privacy & Security**.)
- **Windows 10/11 (`x64`)**: Download and run `YouTube-Downloader-1.4.2-win64-setup.exe`. It installs to `C:\Program Files\YouTube Downloader` with a Start Menu shortcut, optional Desktop shortcut, and uninstaller in **Settings → Apps**. (A portable `.zip` is also attached if you prefer not to install.)

## Features

- **Native Desktop UI**: Clean single-window interface (`DownloaderView.swift` on macOS, `windows/YouTubeDownloader/MainWindow.xaml` with Windows 11 Fluent system theme on Windows) with paste button, drag-and-drop YouTube link support, video preview, and live transfer progress/speed chart.
- **Quality & format selection**: Parses available `yt-dlp` formats, estimates combined video + audio file size, and defaults to up to 1080p MP4/compatible streams when available.
- **Resumable downloads**: Persists stage directories, file locks (`flock` on macOS, exclusive `FileShare.None` lock on Windows), and move checkpoints in Application Support / LocalAppData so interrupted or quit transfers can be resumed or discarded safely without overwriting existing files.
- **Completion notifications**: Posts macOS user notifications (`UNUserNotificationCenter`) or Windows toast notifications (`CompletionNotifications.cs`) that reveal the saved video in Finder / File Explorer when clicked.
- **Self-contained bundle**: Bundles `yt-dlp`, `deno`, and static LGPL `ffmpeg` alongside third-party license notices (`Third-Party/`).

## Project Structure

### macOS
- `main.swift` — `NSApplicationDelegate` lifecycle, `yt-dlp` process orchestration, lookup/download state machine, and verification hooks
- `Downloader.swift` — format selection, size estimation, POSIX pipe `ToolProcess` runner, and `TransferJob`
- `DownloaderView.swift` — SwiftUI interface and live transfer status view
- `ResumeStore.swift` — atomic manifest persistence, file locking, and safe save checkpoints
- `CompletionNotifications.swift` — `UNUserNotificationCenter` integration
- `DroppedVideoLink.swift` — `NSItemProvider` URL/text drop handling
- `Assets.swift` — programmatic `CoreGraphics` generator for `AppIcon.icns`
- `Info.plist` — macOS bundle metadata (`local.youtube-downloader.desktop`, v1.4)
- `build.sh` — compiles the Swift binary, generates `AppIcon.icns`, bundles tools and licenses, and ad-hoc codesigns the `.app`
- `scripts/fetch-tools.sh` — downloads and SHA-256 verifies pinned macOS `yt-dlp`, `deno`, and LGPL `ffmpeg` binaries

### Windows
- `windows/YouTubeDownloader/` — .NET 9 WPF Fluent desktop app (`App.xaml`, `MainWindow.xaml`, `DownloaderViewModel.cs`, `Downloader.cs`, `ResumeStore.cs`, `CompletionNotifications.cs`, `DroppedVideoLink.cs`)
- `windows/IconGenerator/` — programmatic WPF `DrawingVisual` generator for multi-resolution `AppIcon.ico` matching `Assets.swift`
- `windows/YouTubeDownloader.Tests/` — unit tests for resume store locking/save checkpoints, URL normalization, format selection, and Windows certificate store export
- `windows/installer/YouTubeDownloader.iss` — Inno Setup 6 installer script (installs to `C:\Program Files\YouTube Downloader` with shortcuts and uninstaller)
- `build.ps1` — publishes a self-contained single-file `YouTubeDownloader.exe` into `dist/YouTube Downloader/` (with `tools/` and `Third-Party/`), compiles `dist/YouTube-Downloader-<version>-win64-setup.exe` with Inno Setup 6, and creates `dist/YouTube-Downloader-<version>-win64.zip`
- `scripts/fetch-tools.ps1` — downloads and SHA-256 verifies pinned Windows `yt-dlp.exe`, `deno.exe`, and LGPL `ffmpeg.exe` binaries

### Shared
- `tests/` — pipe read test (`pipe-check.swift`), resume store unit check (`resume-store-check/main.swift`), local HTTP fixture servers (`resume-fixtures/`, `resume-audio-fixture/`), and Windows end-to-end verification (`tests/resume-fixtures/check-scenarios.ps1`)
- `ui/` — earlier web UI prototype (`index.html`, `app.css`, `app.js`) kept for reference

## Building from Source

### macOS

Requirements:
- macOS 13.0+ on Apple Silicon (`arm64`)
- Xcode Command Line Tools (`xcrun swiftc`, `xcrun swift`, `iconutil`, `codesign`)
- `curl`, `unzip`, `shasum` (for fetching bundled tools)

Build the app bundle (defaults to `dist/YouTube Downloader.app`):

```zsh
./scripts/fetch-tools.sh
./build.sh
```

Or specify a custom output `.app` path (and optional compiler flags like `-DVERIFY`):

```zsh
./build.sh "/Applications/YouTube Downloader.app"
```

### Windows

Requirements:
- Windows 10/11 (x64)
- .NET 9 SDK (`dotnet`)
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`ISCC.exe`, optional if passing `-SkipInstaller`)
- `curl.exe` (built into Windows 10/11)

Build the self-contained Windows bundle, installer, and portable zip (defaults to `dist\YouTube Downloader`, `dist\YouTube-Downloader-1.4.2-win64-setup.exe`, and `dist\YouTube-Downloader-1.4.2-win64.zip`):

```powershell
.\scripts\fetch-tools.ps1
.\build.ps1
```

## Running Tests

### macOS

Pipe buffering check:

```zsh
xcrun swift tests/pipe-check.swift
```

Resume store & safe move verification:

```zsh
xcrun swiftc -swift-version 5 tests/resume-store-check/main.swift Downloader.swift ResumeStore.swift -o tests/resume-store-check/check
./tests/resume-store-check/check "$(mktemp -d)"
```

### Windows

Unit tests:

```powershell
dotnet run --project windows/YouTubeDownloader.Tests/YouTubeDownloader.Tests.csproj -c Release
```

End-to-end UI, download, cancel, drag-and-drop, and resume recovery verification (requires Python 3):

```powershell
.\tests\resume-fixtures\check-scenarios.ps1
```

## Third-Party Software & Licenses

The built bundles include:
- **yt-dlp** (`2026.12.06`) — Unlicense (`tools/yt-dlp.license`)
- **Deno** (`2.9.9`) — MIT (`tools/Deno.license`)
- **FFmpeg** (macOS: `7.1.1`, static LGPL `arm64` build from [`myndrai/myndr-ffmpeg-lgpl`](https://github.com/myndrai/myndr-ffmpeg-lgpl); Windows: `8.1.4`, static LGPL `win64` build from [`FFmpeg-Builds/FFmpeg-Builds`](https://github.com/FFmpeg-Builds/FFmpeg-Builds)) — LGPL (`tools/lgpl/BUILDINFO.txt`, `tools/lgpl/licenses/`)
