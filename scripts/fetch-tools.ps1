$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$project = Split-Path -Parent $PSScriptRoot
$tools = Join-Path $project "tools"
$lgpl = Join-Path $tools "lgpl"
$winLicenses = Join-Path $lgpl "win-licenses"

New-Item -ItemType Directory -Force -Path $tools, $lgpl, $winLicenses | Out-Null

$YTDLP_VERSION = "2026.12.06"
$DENO_VERSION = "v2.9.9"
$FFMPEG_RELEASE = "autobuild-2026-12-15-12-47"
$FFMPEG_ZIP_NAME = "ffmpeg-n8.1.4-24-ge1b5b997de-win64-lgpl-8.1.zip"
$FFMPEG_ZIP_SHA256 = "9c1d54e73a86353e3b0e3e93c4d022738d55dbd72d58878ed83742b1e9428891"

$tmpdir = Join-Path ([System.IO.Path]::GetTempPath()) ("yt-tools-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tmpdir | Out-Null

function Get-ExpectedSha256($file, $matchName) {
    foreach ($line in Get-Content $file) {
        if ($line -match "^([0-9A-Fa-f]{64})\s+(.+)$") {
            if ($Matches[2].Trim() -eq $matchName) {
                return $Matches[1].ToLowerInvariant()
            }
        }
    }
    throw "Checksum entry '$matchName' not found in $file"
}

function Assert-Sha256($path, $expected) {
    $actual = (Get-FileHash -Path $path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $expected.ToLowerInvariant()) {
        throw "Checksum mismatch for ${path}: expected $expected, got $actual"
    }
}

try {
    $ytDlpDest = Join-Path $tools "yt-dlp.exe"
    if (-not (Test-Path $ytDlpDest)) {
        Write-Host "Fetching yt-dlp ($YTDLP_VERSION)..."
        $tmpYt = Join-Path $tmpdir "yt-dlp.exe"
        & curl.exe -fsSL "https://github.com/yt-dlp/yt-dlp/releases/download/$YTDLP_VERSION/yt-dlp.exe" -o $tmpYt
        if ($LASTEXITCODE -ne 0) { throw "Failed to download yt-dlp.exe" }
        $expected = Get-ExpectedSha256 (Join-Path $tools "SHA2-256SUMS") "yt-dlp.exe"
        Assert-Sha256 $tmpYt $expected
        Move-Item -Force $tmpYt $ytDlpDest
    }

    $denoDest = Join-Path $tools "deno.exe"
    if (-not (Test-Path $denoDest)) {
        Write-Host "Fetching deno ($DENO_VERSION)..."
        $tmpDenoZip = Join-Path $tmpdir "deno.zip"
        & curl.exe -fsSL "https://github.com/denoland/deno/releases/download/$DENO_VERSION/deno-x86_64-pc-windows-msvc.zip" -o $tmpDenoZip
        if ($LASTEXITCODE -ne 0) { throw "Failed to download deno zip" }
        $expected = Get-ExpectedSha256 (Join-Path $tools "deno-x86_64-pc-windows-msvc.zip.sha256sum") "deno-x86_64-pc-windows-msvc.zip"
        Assert-Sha256 $tmpDenoZip $expected
        $denoExtract = Join-Path $tmpdir "deno_extract"
        Expand-Archive -Path $tmpDenoZip -DestinationPath $denoExtract -Force
        $denoExe = Get-ChildItem -Path $denoExtract -Filter "deno.exe" -Recurse | Select-Object -First 1
        if (-not $denoExe) { throw "Could not locate deno.exe in archive" }
        Move-Item -Force $denoExe.FullName $denoDest
    }

    $ffmpegDest = Join-Path $lgpl "ffmpeg.exe"
    if (-not (Test-Path $ffmpegDest)) {
        Write-Host "Fetching ffmpeg ($FFMPEG_RELEASE)..."
        $tmpFfmpegZip = Join-Path $tmpdir "ffmpeg.zip"
        & curl.exe -fsSL "https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/$FFMPEG_RELEASE/$FFMPEG_ZIP_NAME" -o $tmpFfmpegZip
        if ($LASTEXITCODE -ne 0) { throw "Failed to download ffmpeg zip" }
        Assert-Sha256 $tmpFfmpegZip $FFMPEG_ZIP_SHA256
        $ffmpegExtract = Join-Path $tmpdir "ffmpeg_extract"
        Expand-Archive -Path $tmpFfmpegZip -DestinationPath $ffmpegExtract -Force
        $ffmpegExe = Get-ChildItem -Path $ffmpegExtract -Filter "ffmpeg.exe" -Recurse | Select-Object -First 1
        if (-not $ffmpegExe) { throw "Could not locate ffmpeg.exe in archive" }
        Move-Item -Force $ffmpegExe.FullName $ffmpegDest
        $licenseFile = Get-ChildItem -Path $ffmpegExtract -Filter "LICENSE.txt" -Recurse | Select-Object -First 1
        if ($licenseFile) {
            Copy-Item -Force $licenseFile.FullName (Join-Path $winLicenses "LICENSE.txt")
        }
    }

    Write-Host "All Windows tools ready in $tools"
} finally {
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $tmpdir
}
