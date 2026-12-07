# BartZilla publish script
# Produces a self-contained single-file BartZilla.exe (win-x64) that runs on any
# Windows 10/11 PC without needing the .NET runtime installed.
#
# Usage:  .\publish.ps1
# Output: .\publish\BartZilla.exe  (copy the whole publish folder to the target PC)

$ErrorActionPreference = "Stop"

$Root    = $PSScriptRoot
$OutDir  = Join-Path $Root "publish"
$Project = Join-Path $Root "BartZilla.csproj"

Write-Host "==> Publishing BartZilla (self-contained, single-file, win-x64)..." -ForegroundColor Cyan

dotnet publish $Project `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -o $OutDir

if ($LASTEXITCODE -ne 0) {
    Write-Host "Publish failed with exit code $LASTEXITCODE" -ForegroundColor Red
    exit $LASTEXITCODE
}

$exe = Join-Path $OutDir "BartZilla.exe"
if (Test-Path $exe) {
    $size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
    Write-Host ""
    Write-Host "==> Done! Executable: $exe ($size MB)" -ForegroundColor Green
    Write-Host "    Copy the entire 'publish' folder (BartZilla.exe + wwwroot\) to the other PC" -ForegroundColor Yellow
    Write-Host "    and run BartZilla.exe. No .NET installation required." -ForegroundColor Yellow
} else {
    Write-Host "Publish completed but BartZilla.exe was not found in $OutDir" -ForegroundColor Red
    exit 1
}