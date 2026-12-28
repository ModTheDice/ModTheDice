param(
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\DICEOMANCER",
    [string]$BepInExVersion = "5.4.23.5"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$libsDir = Join-Path $repoRoot "libs"
$bepInExCache = Join-Path $libsDir "BepInEx"
$zipPath = Join-Path $libsDir "BepInEx_win_x64_$BepInExVersion.zip"

New-Item -ItemType Directory -Force -Path $libsDir | Out-Null

if (-not (Test-Path (Join-Path $bepInExCache "BepInEx\core\BepInEx.dll"))) {
    Write-Host "Downloading BepInEx $BepInExVersion (win_x64)..." -ForegroundColor Cyan
    $url = "https://github.com/BepInEx/BepInEx/releases/download/v$BepInExVersion/BepInEx_win_x64_$BepInExVersion.zip"
    & curl.exe -fSL $url -o $zipPath
    if ($LASTEXITCODE -ne 0) { throw "Failed to download BepInEx from $url" }
    New-Item -ItemType Directory -Force -Path $bepInExCache | Out-Null
    & tar.exe -xf $zipPath -C $bepInExCache
    if ($LASTEXITCODE -ne 0) { throw "Failed to extract $zipPath" }
}

Write-Host "Installing BepInEx into $GameDir..." -ForegroundColor Cyan
Copy-Item -Path (Join-Path $bepInExCache "*") -Destination $GameDir -Recurse -Force

$pluginsDir = Join-Path $GameDir "BepInEx\plugins"
$modsDir = Join-Path $GameDir "Mods"
New-Item -ItemType Directory -Force -Path $pluginsDir | Out-Null
New-Item -ItemType Directory -Force -Path $modsDir | Out-Null

Write-Host "BepInEx $BepInExVersion installed successfully!" -ForegroundColor Green
Write-Host "  GameDir : $GameDir"
Write-Host "  Plugins : $pluginsDir"
Write-Host "  Mods    : $modsDir"
