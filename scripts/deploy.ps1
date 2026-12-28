param(
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\DICEOMANCER",
    [string]$Configuration = "Release",
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot

if (-not (Test-Path (Join-Path $GameDir "winhttp.dll"))) {
    Write-Host "BepInEx not detected in $GameDir, running setup-bepinex.ps1..." -ForegroundColor Yellow
    & (Join-Path $PSScriptRoot "setup-bepinex.ps1") -GameDir $GameDir
}

if (-not $SkipBuild) {
    Write-Host "Building ModTheDice.Core ($Configuration)..." -ForegroundColor Cyan
    & dotnet build (Join-Path $repoRoot "ModTheDice.sln") -c $Configuration -p:GameDir="$GameDir" --no-restore
    if ($LASTEXITCODE -ne 0) {
        & dotnet build (Join-Path $repoRoot "ModTheDice.sln") -c $Configuration -p:GameDir="$GameDir"
        if ($LASTEXITCODE -ne 0) { throw "Build failed." }
    }
}

# Deploy ModTheDice.Core to BepInEx/plugins/ModTheDice/
$coreOut = Join-Path $repoRoot "src\ModTheDice.Core\bin\$Configuration\ModTheDice.Core.dll"
$coreDest = Join-Path $GameDir "BepInEx\plugins\ModTheDice"
New-Item -ItemType Directory -Force -Path $coreDest | Out-Null
Copy-Item -Path $coreOut -Destination $coreDest -Force
Write-Host "Deployed ModTheDice.Core -> $coreDest" -ForegroundColor Green

Write-Host "Done! Official mods now live in standalone repos (install via ModTheDice-Installer or in-game GitHub Downloader)." -ForegroundColor Cyan
