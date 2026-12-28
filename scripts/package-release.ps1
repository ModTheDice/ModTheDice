param(
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\DICEOMANCER",
    [string]$Configuration = "Release",
    [string]$OutputDir = "",
    [switch]$SkipModBuild,
    [switch]$SelfContainedInstaller
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "dist"
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

# 1. Build ModTheDice.Core and package ModTheDice-Payload.zip (requires local GameDir)
if (-not $SkipModBuild) {
    if (-not (Test-Path (Join-Path $GameDir "Diceomancer_Data\Managed\Assembly-CSharp.dll"))) {
        throw "DICEOMANCER Managed assemblies not found at '$GameDir'. Pass -GameDir or use -SkipModBuild."
    }

    Write-Host "Building ModTheDice.Core..." -ForegroundColor Cyan
    & dotnet build (Join-Path $repoRoot "ModTheDice.sln") -c $Configuration -p:GameDir="$GameDir" --no-restore
    if ($LASTEXITCODE -ne 0) {
        & dotnet build (Join-Path $repoRoot "ModTheDice.sln") -c $Configuration -p:GameDir="$GameDir"
        if ($LASTEXITCODE -ne 0) { throw "Core build failed." }
    }

    $stageDir = Join-Path $OutputDir "payload_stage"
    if (Test-Path $stageDir) { Remove-Item -Recurse -Force $stageDir }

    $coreDest = Join-Path $stageDir "BepInEx\plugins\ModTheDice"
    New-Item -ItemType Directory -Force -Path $coreDest | Out-Null
    Copy-Item (Join-Path $repoRoot "src\ModTheDice.Core\bin\$Configuration\ModTheDice.Core.dll") $coreDest -Force

    $payloadZip = Join-Path $OutputDir "ModTheDice-Payload.zip"
    if (Test-Path $payloadZip) { Remove-Item -Force $payloadZip }
    Compress-Archive -Path (Join-Path $stageDir "*") -DestinationPath $payloadZip -Force
    Remove-Item -Recurse -Force $stageDir
    Write-Host "Packaged Core payload -> $payloadZip" -ForegroundColor Green
}

# 2. Publish ModTheDice.Installer (single-file win-x64 executable)
$installerProj = Join-Path $repoRoot "src\ModTheDice.Installer\ModTheDice.Installer.csproj"
$pubDir = Join-Path $OutputDir "installer_publish"
if (Test-Path $pubDir) { Remove-Item -Recurse -Force $pubDir }

$scFlag = if ($SelfContainedInstaller) { "true" } else { "false" }
$compFlag = if ($SelfContainedInstaller) { "true" } else { "false" }
Write-Host "Publishing ModTheDice-Installer (win-x64, SelfContained=$scFlag)..." -ForegroundColor Cyan
& dotnet publish $installerProj -c $Configuration -r win-x64 `
    -p:PublishSingleFile=true `
    -p:SelfContained=$scFlag `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=$compFlag `
    -o $pubDir
if ($LASTEXITCODE -ne 0) { throw "Installer publish failed." }

$exeSuffix = if ($SelfContainedInstaller) { "ModTheDice-Installer-win-x64-standalone.exe" } else { "ModTheDice-Installer-win-x64.exe" }
$finalExe = Join-Path $OutputDir $exeSuffix
Copy-Item (Join-Path $pubDir "ModTheDice-Installer.exe") $finalExe -Force
Remove-Item -Recurse -Force $pubDir

Write-Host "Published Installer -> $finalExe" -ForegroundColor Green
