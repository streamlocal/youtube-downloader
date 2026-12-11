# YouTube Downloader

A native macOS (Apple Silicon / `arm64`, macOS 13+) SwiftUI desktop app for downloading YouTube videos with quality selection, file size estimation, drag-and-drop links, completion notifications, and crash-safe resume recovery.

## Features

- **Native SwiftUI macOS UI**: Clean single-window interface (`DownloaderView.swift`) with paste button, drag-and-drop YouTube link support (`DroppedVideoLink.swift`), video preview, and live transfer progress/speed chart.
- **Quality & format selection**: Parses available `yt-dlp` formats (`Downloader.swift`), estimates combined video + audio file size, and defaults to up to 1080p MP4/compatible streams when available.
- **Resumable downloads**: Persists stage directories, file locks (`flock`), and move checkpoints (`ResumeStore.swift`) in Application Support so interrupted or quit transfers can be resumed or discarded safely without overwriting existing files.
- **Completion notifications**: Posts macOS user notifications (`CompletionNotifications.swift`) that reveal the saved video in Finder when clicked.
- **Self-contained app bundle**: Bundles `yt-dlp`, `deno`, and static LGPL `ffmpeg` inside `Contents/Resources/tools/` alongside third-party license notices (`Contents/Resources/Third-Party/`).

## Project Structure

- `main.swift` — `NSApplicationDelegate` lifecycle, `yt-dlp` process orchestration, lookup/download state machine, and verification hooks
- `Downloader.swift` — format selection, size estimation, POSIX pipe `ToolProcess` runner, and `TransferJob`
- `DownloaderView.swift` — SwiftUI interface and live transfer status view
- `ResumeStore.swift` — atomic manifest persistence, file locking, and safe save checkpoints
- `CompletionNotifications.swift` — `UNUserNotificationCenter` integration
- `DroppedVideoLink.swift` — `NSItemProvider` URL/text drop handling
- `Assets.swift` — programmatic `CoreGraphics` generator for `AppIcon.icns`
- `Info.plist` — macOS bundle metadata (`local.youtube-downloader.desktop`, v1.4)
- `build.sh` — compiles the Swift binary, generates `AppIcon.icns`, bundles tools and licenses, and ad-hoc codesigns the `.app`
- `scripts/fetch-tools.sh` — downloads and SHA-256 verifies pinned `yt-dlp`, `deno`, and LGPL `ffmpeg` binaries
- `tests/` — pipe read test (`pipe-check.swift`), resume store unit check (`resume-store-check/main.swift`), and local HTTP fixture servers (`resume-fixtures/`, `resume-audio-fixture/`)
- `ui/` — earlier web UI prototype (`index.html`, `app.css`, `app.js`) kept for reference (the app runs purely on native SwiftUI)

## Building from Source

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

## Running Tests

Pipe buffering check:

```zsh
xcrun swift tests/pipe-check.swift
```

Resume store & safe move verification:

```zsh
xcrun swiftc -swift-version 5 tests/resume-store-check/main.swift Downloader.swift ResumeStore.swift -o tests/resume-store-check/check
./tests/resume-store-check/check "$(mktemp -d)"
```

## Third-Party Software & Licenses

The built `.app` bundles:
- **yt-dlp** (`2026.12.06`) — Unlicense (`tools/yt-dlp.license`)
- **Deno** (`2.9.9`) — MIT (`tools/Deno.license`)
- **FFmpeg** (`7.1.1`, static LGPL `arm64` build from [`myndrai/myndr-ffmpeg-lgpl`](https://github.com/myndrai/myndr-ffmpeg-lgpl)) — LGPL (`tools/lgpl/BUILDINFO.txt`, `tools/lgpl/licenses/`)
