<#
.SYNOPSIS
    Build the Visage installer.

.DESCRIPTION
    Full build pipeline:
      1. Build Angular production bundle
      2. Publish .NET backend (self-contained, win-x64)
      3. Package Electron app (electron-builder --dir)
      4. Run WiX heat.exe to harvest file lists
      5. Compile + link with candle.exe / light.exe → Visage-1.0.0-Setup.exe

.REQUIREMENTS
    - Node.js + npm
    - .NET 6+ SDK
    - WiX Toolset v3.11+ (candle, light, heat on PATH or in $WixPath)
    - Run from the repo root: .\installer\build.ps1

.EXAMPLE
    .\installer\build.ps1
    .\installer\build.ps1 -WixPath "C:\Program Files (x86)\WiX Toolset v3.11\bin"
#>
param(
    [string]$WixPath = "C:\Program Files (x86)\WiX Toolset v3.11\bin"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path $PSScriptRoot -Parent

# ── Helper ────────────────────────────────────────────────────────────────────
function Step([string]$label) {
    Write-Host "`n==> $label" -ForegroundColor Cyan
}

# ── 1. Angular build ──────────────────────────────────────────────────────────
Step "Building Angular (production)"
Push-Location "$RepoRoot\frontend"
npm ci --prefer-offline
npx ng build --configuration production
Pop-Location

# ── 2. .NET publish (self-contained, win-x64) ─────────────────────────────────
Step "Publishing .NET backend (win-x64 self-contained)"
$BackendPublish = "$RepoRoot\installer\publish\backend"
dotnet publish "$RepoRoot\Visage.Api\Visage.Api.csproj" `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    --output $BackendPublish `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true

# ── 3. Electron packaging ──────────────────────────────────────────────────────
Step "Packaging Electron app"
Push-Location "$RepoRoot\electron"
npm ci --prefer-offline
npx electron-builder --dir --win   # produces dist-electron/win-unpacked/
Pop-Location

$ElectronUnpacked = "$RepoRoot\dist-electron\win-unpacked"
if (-not (Test-Path $ElectronUnpacked)) {
    Write-Error "electron-builder output not found at: $ElectronUnpacked"
}

# ── 4. Copy model files into publish ──────────────────────────────────────────
Step "Copying ONNX model files"
$ModelsPublish = "$RepoRoot\installer\publish\models"
New-Item -ItemType Directory -Force -Path $ModelsPublish | Out-Null

$ModelSrc = "$RepoRoot\Visage.Api\Models"
if (Test-Path $ModelSrc) {
    Copy-Item "$ModelSrc\*" $ModelsPublish -Recurse -Force
} else {
    Write-Warning "Models folder not found at $ModelSrc — installer will have empty models dir."
}

# ── 5. WiX: harvest file lists with heat.exe ─────────────────────────────────
Step "Harvesting file lists with heat.exe"

$HeatExe   = Join-Path $WixPath "heat.exe"
$CandleExe = Join-Path $WixPath "candle.exe"
$LightExe  = Join-Path $WixPath "light.exe"

foreach ($exe in @($HeatExe, $CandleExe, $LightExe)) {
    if (-not (Test-Path $exe)) {
        Write-Error "WiX tool not found: $exe — install WiX Toolset v3 or set -WixPath"
    }
}

$InstallerOut = "$RepoRoot\installer\out"
New-Item -ItemType Directory -Force -Path $InstallerOut | Out-Null

# heat Electron app
& $HeatExe dir $ElectronUnpacked `
    -cg AppFiles -gg -scom -sreg -sfrag -srd -dr AppDir `
    -var var.ElectronUnpacked `
    -o "$InstallerOut\AppFiles.wxs"

# heat backend
& $HeatExe dir $BackendPublish `
    -cg BackendFiles -gg -scom -sreg -sfrag -srd -dr BackendDir `
    -var var.BackendPublish `
    -o "$InstallerOut\BackendFiles.wxs"

# heat models
& $HeatExe dir $ModelsPublish `
    -cg ModelFiles -gg -scom -sreg -sfrag -srd -dr ModelsDir `
    -var var.ModelsPublish `
    -o "$InstallerOut\ModelFiles.wxs"

# ── 6. Compile with candle.exe ────────────────────────────────────────────────
Step "Compiling WiX sources (candle.exe)"

$WxsSources = @(
    "$RepoRoot\installer\visage.wxs",
    "$InstallerOut\AppFiles.wxs",
    "$InstallerOut\BackendFiles.wxs",
    "$InstallerOut\ModelFiles.wxs"
)

& $CandleExe -arch x64 `
    "-dElectronUnpacked=$ElectronUnpacked" `
    "-dBackendPublish=$BackendPublish" `
    "-dModelsPublish=$ModelsPublish" `
    -out "$InstallerOut\" `
    @WxsSources

# ── 7. Link with light.exe ────────────────────────────────────────────────────
Step "Linking installer (light.exe)"

$ObjFiles = Get-ChildItem "$InstallerOut\*.wixobj" | Select-Object -ExpandProperty FullName

$OutExe = "$RepoRoot\installer\Visage-1.0.0-Setup.exe"
& $LightExe `
    -ext WixUIExtension `
    -cultures:en-us `
    -out $OutExe `
    @ObjFiles

Step "Done"
Write-Host "Installer written to: $OutExe" -ForegroundColor Green
