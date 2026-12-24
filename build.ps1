param(
    [string]$Output = "",
    [string]$Configuration = "Release",
    [string]$DefineConstants = "",
    [switch]$SkipInstaller,
    [switch]$SkipZip
)

$ErrorActionPreference = "Stop"

$project = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Output)) {
    $Output = Join-Path $project "dist\YouTube Downloader"
}
$Output = [System.IO.Path]::GetFullPath($Output).TrimEnd('\')

$csprojPath = Join-Path $project "windows\YouTubeDownloader\YouTubeDownloader.csproj"
[xml]$csproj = Get-Content -Path $csprojPath
$appVersion = ($csproj.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
if ([string]::IsNullOrWhiteSpace($appVersion)) {
    throw "Could not determine <Version> from $csprojPath"
}

$ytDlp = Join-Path $project "tools\yt-dlp.exe"
$deno = Join-Path $project "tools\deno.exe"
$ffmpeg = Join-Path $project "tools\lgpl\ffmpeg.exe"

if (-not (Test-Path $ytDlp) -or -not (Test-Path $deno) -or -not (Test-Path $ffmpeg)) {
    & (Join-Path $project "scripts\fetch-tools.ps1")
}

Write-Host "Generating AppIcon.ico..."
$iconPath = Join-Path $project "windows\YouTubeDownloader\Assets\AppIcon.ico"
dotnet run --project (Join-Path $project "windows\IconGenerator\IconGenerator.csproj") -c Release -- $iconPath
if ($LASTEXITCODE -ne 0) { throw "IconGenerator failed" }

if (Test-Path $Output) {
    Remove-Item -Recurse -Force $Output
}
New-Item -ItemType Directory -Force -Path $Output | Out-Null

Write-Host "Publishing YouTubeDownloader.exe (win-x64 self-contained)..."
$publishArgs = @(
    "publish",
    (Join-Path $project "windows\YouTubeDownloader\YouTubeDownloader.csproj"),
    "-c", $Configuration,
    "-r", "win-x64",
    "--self-contained", "true",
    "-p:PublishSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:EnableCompressionInSingleFile=true",
    "-p:DebugType=none",
    "-p:DebugSymbols=false",
    "-o", $Output
)
if (-not [string]::IsNullOrWhiteSpace($DefineConstants)) {
    $publishArgs += "-p:DefineConstants=$DefineConstants"
}

& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

$toolsOut = Join-Path $Output "tools"
$thirdPartyOut = Join-Path $Output "Third-Party"
$ffmpegNoticesOut = Join-Path $thirdPartyOut "FFmpeg"
New-Item -ItemType Directory -Force -Path $toolsOut, $thirdPartyOut, $ffmpegNoticesOut | Out-Null

Copy-Item -Force $ytDlp (Join-Path $toolsOut "yt-dlp.exe")
Copy-Item -Force $deno (Join-Path $toolsOut "deno.exe")
Copy-Item -Force $ffmpeg (Join-Path $toolsOut "ffmpeg.exe")

foreach ($notice in Get-ChildItem -Path (Join-Path $project "tools") -Filter "*.license") {
    Copy-Item -Force $notice.FullName (Join-Path $thirdPartyOut $notice.Name)
}
if (Test-Path (Join-Path $project "tools\lgpl\licenses")) {
    Copy-Item -Force (Join-Path $project "tools\lgpl\licenses\*") $ffmpegNoticesOut
}
if (Test-Path (Join-Path $project "tools\lgpl\win-licenses\*")) {
    Copy-Item -Force (Join-Path $project "tools\lgpl\win-licenses\*") $ffmpegNoticesOut
}

@"
ffmpeg 8.1.4 — Windows x64 — static, LGPL (non-GPL, non-nonfree)
Source: FFmpeg-Builds/FFmpeg-Builds (release autobuild-2026-12-15-12-47)
Archive: ffmpeg-n8.1.4-24-ge1b5b997de-win64-lgpl-8.1.zip
SHA-256: 9c1d54e73a86353e3b0e3e93c4d022738d55dbd72d58878ed83742b1e9428891
"@ | Set-Content -Path (Join-Path $ffmpegNoticesOut "BUILDINFO.txt") -Encoding UTF8

$distDir = Split-Path -Parent $Output

if (-not $SkipInstaller) {
    $isccCandidates = @()
    $isccOnPath = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    if ($isccOnPath) { $isccCandidates += $isccOnPath.Source }
    if (${env:ProgramFiles(x86)}) { $isccCandidates += Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe" }
    if ($env:ProgramFiles) { $isccCandidates += Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe" }
    if ($env:LOCALAPPDATA) { $isccCandidates += Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe" }

    $iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) {
        throw "Inno Setup 6 compiler (ISCC.exe) not found. Install Inno Setup 6 or pass -SkipInstaller."
    }

    $issPath = Join-Path $project "windows\installer\YouTubeDownloader.iss"
    $setupBase = "YouTube-Downloader-$appVersion-win64-setup"
    $setupPath = Join-Path $distDir "$setupBase.exe"
    Write-Host "Building installer $setupPath..."
    & $iscc "/DMyAppVersion=$appVersion" "/DSourceDir=$Output" "/O$distDir" "/F$setupBase" $issPath
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup build failed" }
}

if (-not $SkipZip) {
    $zipPath = Join-Path $distDir "YouTube-Downloader-$appVersion-win64.zip"
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    Write-Host "Creating $zipPath..."
    Compress-Archive -Path $Output -DestinationPath $zipPath -CompressionLevel Optimal
}

Write-Host "Build complete: $Output"
