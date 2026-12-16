$ErrorActionPreference = "Stop"

$project = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$ffmpeg = Join-Path $project "tools\lgpl\ffmpeg.exe"
$fixture = Join-Path $project "tests\win-fixture"
$verifyBuild = Join-Path $project "tests\win-verify-bin"
$serverScript = Join-Path $project "tests\resume-fixtures\server.py"

if (-not (Test-Path $ffmpeg)) {
    throw "Missing $ffmpeg. Run scripts/fetch-tools.ps1 first."
}

if (Test-Path $fixture) { Remove-Item -Recurse -Force $fixture }
if (Test-Path $verifyBuild) { Remove-Item -Recurse -Force $verifyBuild }
New-Item -ItemType Directory -Force -Path $fixture | Out-Null

Write-Host "Building VERIFY executable..."
dotnet build (Join-Path $project "windows\YouTubeDownloader\YouTubeDownloader.csproj") `
    -c Release `
    -p:DefineConstants=VERIFY `
    -o $verifyBuild | Out-Null
if ($LASTEXITCODE -ne 0) { throw "VERIFY build failed" }

$exe = Join-Path $verifyBuild "YouTubeDownloader.exe"

Write-Host "Generating synthetic video/audio fixtures..."
& $ffmpeg -y -v error -f lavfi -i testsrc=duration=24:size=640x360:rate=24 -c:v mpeg4 -b:v 1200k (Join-Path $fixture "video.mp4")
if ($LASTEXITCODE -ne 0) { throw "Failed to generate video.mp4" }
& $ffmpeg -y -v error -f lavfi -i sine=frequency=440:duration=24 -c:a aac -b:a 128k (Join-Path $fixture "audio.m4a")
if ($LASTEXITCODE -ne 0) { throw "Failed to generate audio.m4a" }

Set-Content -Path (Join-Path $fixture "mode") -Value "normal" -NoNewline

$serverLogOut = Join-Path $fixture "server.out.log"
$serverLogErr = Join-Path $fixture "server.err.log"
$serverProc = Start-Process -FilePath "python" -ArgumentList @($serverScript, $fixture) -PassThru -WindowStyle Hidden -RedirectStandardOutput $serverLogOut -RedirectStandardError $serverLogErr

function Invoke-Scenario([string]$dirName, [string]$scenario) {
    $dir = Join-Path $project "tests\win-$dirName"
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $psi = [System.Diagnostics.ProcessStartInfo]::new($exe)
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.Environment["NO_PROXY"] = "localhost,127.0.0.1"
    $psi.Environment["no_proxy"] = "localhost,127.0.0.1"
    $psi.Environment["DOWNLOADER_TEST_INFO_JSON"] = (Join-Path $fixture "info.json")
    $psi.Environment["DOWNLOADER_TEST_DIRECTORY"] = $dir
    $psi.Environment["DOWNLOADER_TEST_URL"] = "https://youtu.be/aqz-KE-bpKQ"
    $psi.Environment["DOWNLOADER_TEST_SCENARIO"] = $scenario
    $p = [System.Diagnostics.Process]::Start($psi)
    $stdout = $p.StandardOutput.ReadToEnd()
    $stderr = $p.StandardError.ReadToEnd()
    $p.WaitForExit()
    if ($stdout) { Write-Host $stdout.TrimEnd() }
    if ($stderr) { Write-Host $stderr.TrimEnd() }
    if ($p.ExitCode -ne 0) {
        throw "Scenario '$scenario' ($dirName) failed with exit code $($p.ExitCode)"
    }
    return $dir
}

try {
    $deadline = (Get-Date).AddSeconds(15)
    while (-not (Test-Path (Join-Path $fixture "info.json")) -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 100
    }
    if (-not (Test-Path (Join-Path $fixture "info.json"))) {
        throw "Fixture server did not create info.json"
    }

    foreach ($old in Get-ChildItem (Join-Path $project "tests") -Directory -Filter "win-run-*") {
        Remove-Item -Recurse -Force $old.FullName
    }

    Write-Host "`n--- Scenario: drop-text ---"
    Invoke-Scenario "run-drop-text" "drop-text" | Out-Null

    Write-Host "`n--- Scenario: drop-url ---"
    Set-Content -Path (Join-Path $fixture "mode") -Value "slow" -NoNewline
    $dropDir = Invoke-Scenario "run-drop-url" "drop-url"

    Write-Host "`n--- Scenario: complete (with screenshots) ---"
    Set-Content -Path (Join-Path $fixture "mode") -Value "slow" -NoNewline
    $completeDir = Invoke-Scenario "run-complete" "complete"

    Write-Host "`n--- Scenario: cancel ---"
    Set-Content -Path (Join-Path $fixture "mode") -Value "slow" -NoNewline
    Invoke-Scenario "run-cancel" "cancel" | Out-Null

    Write-Host "`n--- Scenario: quit + restore ---"
    Set-Content -Path (Join-Path $fixture "mode") -Value "slow" -NoNewline
    $quitDir = Invoke-Scenario "run-quit" "quit"
    Set-Content -Path (Join-Path $fixture "mode") -Value "normal" -NoNewline
    Invoke-Scenario "run-quit" "restore" | Out-Null

    Write-Host "`n--- Scenario: quit + reject-resume + start-over ---"
    Set-Content -Path (Join-Path $fixture "mode") -Value "slow" -NoNewline
    $rejectDir = Invoke-Scenario "run-reject" "quit"
    Set-Content -Path (Join-Path $fixture "mode") -Value "reject" -NoNewline
    Invoke-Scenario "run-reject" "reject-resume" | Out-Null
    Set-Content -Path (Join-Path $fixture "mode") -Value "normal" -NoNewline
    Invoke-Scenario "run-reject" "start-over" | Out-Null

    Write-Host "`n--- Scenario: quit + discard ---"
    Set-Content -Path (Join-Path $fixture "mode") -Value "slow" -NoNewline
    Invoke-Scenario "run-discard" "quit" | Out-Null
    Invoke-Scenario "run-discard" "discard" | Out-Null

    Write-Host "`n--- Verifying muxed MP4 integrity via ffmpeg ---"
    foreach ($dir in @($dropDir, $completeDir, $quitDir, $rejectDir)) {
        $movies = @(Get-ChildItem -Path $dir -Filter "*.mp4")
        if ($movies.Count -ne 1) {
            throw "Expected exactly 1 .mp4 in $dir, found $($movies.Count)"
        }
        & $ffmpeg -v error -xerror -i $movies[0].FullName -map 0:v:0 -map 0:a:0 -f null -
        if ($LASTEXITCODE -ne 0) {
            throw "ffmpeg verification failed for $($movies[0].FullName)"
        }
        Write-Host "Verified readable A/V stream: $($movies[0].Name)"
    }

    Write-Host "`nALL WINDOWS VERIFICATION SCENARIOS PASSED!"
} finally {
    if ($serverProc -and -not $serverProc.HasExited) {
        Stop-Process -Id $serverProc.Id -Force -ErrorAction SilentlyContinue
    }
}
