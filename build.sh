#!/bin/zsh
set -eu
project=${0:A:h}
app=${1:-"$project/dist/YouTube Downloader.app"}
if [[ $# -gt 0 ]]; then
    shift
fi

if [[ ! -x "$project/tools/yt-dlp_macos" || ! -x "$project/tools/deno" || ! -x "$project/tools/lgpl/ffmpeg" ]]; then
    "$project/scripts/fetch-tools.sh"
fi

contents="$app/Contents"
resources="$contents/Resources"
mkdir -p "$contents/MacOS" "$resources/tools" "$resources/Third-Party/FFmpeg"

cp "$project/tools/yt-dlp_macos" "$resources/tools/yt-dlp"
cp "$project/tools/deno" "$resources/tools/"
cp "$project/tools/lgpl/ffmpeg" "$resources/tools/"
cp "$project"/tools/lgpl/licenses/* "$resources/Third-Party/FFmpeg/"
cp "$project/tools/lgpl/BUILDINFO.txt" "$resources/Third-Party/FFmpeg/"
for notice in "$project"/tools/*.license(N); do
    cp "$notice" "$resources/Third-Party/"
done
xcrun swift "$project/Assets.swift" "$resources"
iconutil -c icns "$resources/AppIcon.iconset" -o "$resources/AppIcon.icns"
rm -r "$resources/AppIcon.iconset"
cp "$project/Info.plist" "$contents/Info.plist"
xcrun swiftc -swift-version 5 -target arm64-apple-macos13.0 -O "$@" \
    -o "$contents/MacOS/YouTubeDownloader" "$project/main.swift" "$project/Downloader.swift" \
    "$project/DownloaderView.swift" "$project/ResumeStore.swift" \
    "$project/CompletionNotifications.swift" "$project/DroppedVideoLink.swift"
for executable in "$resources"/tools/*; do
    codesign --force --sign - "$executable"
done
codesign --force --sign - "$app"
codesign --verify --deep --strict "$app"
