#!/bin/zsh
set -euo pipefail

project=${0:A:h:h}
tools="$project/tools"
lgpl="$tools/lgpl"
mkdir -p "$tools" "$lgpl"

YTDLP_VERSION="2026.12.06"
DENO_VERSION="v2.9.9"
FFMPEG_RELEASE="n7.1.1-4"
FFMPEG_ZIP_NAME="ffmpeg-7.1.1-macos-arm64.zip"
FFMPEG_ZIP_SHA256="31a56b291f0a91dc43d0d79d2a3d326b4c3bc1915a424b361ca6af6b791cc5fc"

tmpdir=$(mktemp -d)
trap 'rm -rf "$tmpdir"' EXIT

if [[ ! -x "$tools/yt-dlp_macos" ]]; then
    echo "Fetching yt-dlp ($YTDLP_VERSION)..."
    curl -fsSL "https://github.com/yt-dlp/yt-dlp/releases/download/$YTDLP_VERSION/yt-dlp_macos" -o "$tmpdir/yt-dlp_macos"
    expected=$(awk '$2 == "yt-dlp_macos" { print $1 }' "$tools/SHA2-256SUMS")
    actual=$(shasum -a 256 "$tmpdir/yt-dlp_macos" | awk '{ print $1 }')
    if [[ "$actual" != "$expected" ]]; then
        echo "yt-dlp checksum mismatch: expected $expected, got $actual" >&2
        exit 1
    fi
    chmod +x "$tmpdir/yt-dlp_macos"
    mv "$tmpdir/yt-dlp_macos" "$tools/yt-dlp_macos"
fi

if [[ ! -x "$tools/deno" ]]; then
    echo "Fetching deno ($DENO_VERSION)..."
    curl -fsSL "https://github.com/denoland/deno/releases/download/$DENO_VERSION/deno-aarch64-apple-darwin.zip" -o "$tmpdir/deno.zip"
    expected=$(awk '{ print $1 }' "$tools/deno-aarch64-apple-darwin.zip.sha256sum")
    actual=$(shasum -a 256 "$tmpdir/deno.zip" | awk '{ print $1 }')
    if [[ "$actual" != "$expected" ]]; then
        echo "deno checksum mismatch: expected $expected, got $actual" >&2
        exit 1
    fi
    unzip -q -o "$tmpdir/deno.zip" deno -d "$tmpdir"
    chmod +x "$tmpdir/deno"
    mv "$tmpdir/deno" "$tools/deno"
fi

if [[ ! -x "$lgpl/ffmpeg" ]]; then
    echo "Fetching ffmpeg ($FFMPEG_RELEASE)..."
    curl -fsSL "https://github.com/myndrai/myndr-ffmpeg-lgpl/releases/download/$FFMPEG_RELEASE/$FFMPEG_ZIP_NAME" -o "$tmpdir/ffmpeg.zip"
    actual=$(shasum -a 256 "$tmpdir/ffmpeg.zip" | awk '{ print $1 }')
    if [[ "$actual" != "$FFMPEG_ZIP_SHA256" ]]; then
        echo "ffmpeg checksum mismatch: expected $FFMPEG_ZIP_SHA256, got $actual" >&2
        exit 1
    fi
    unzip -q -o "$tmpdir/ffmpeg.zip" -d "$tmpdir/ffmpeg_extract"
    ffmpeg_bin=$(find "$tmpdir/ffmpeg_extract" -type f -name ffmpeg | head -n 1)
    if [[ -z "$ffmpeg_bin" ]]; then
        echo "Could not locate ffmpeg binary in downloaded archive" >&2
        exit 1
    fi
    chmod +x "$ffmpeg_bin"
    mv "$ffmpeg_bin" "$lgpl/ffmpeg"
fi

echo "All tools ready in $tools"
