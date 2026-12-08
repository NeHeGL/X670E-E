# Builds X670E-E as a single self-contained .exe (no .NET runtime install
# required on the target machine). All publish settings live in X670E-E.csproj.

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

Write-Host "Publishing X670E-E (Release, self-contained, single file)..." -ForegroundColor Cyan
dotnet publish -c Release
if ($LASTEXITCODE -ne 0) {
    Write-Host "Build failed." -ForegroundColor Red
    exit $LASTEXITCODE
}

$publishDir = Join-Path $PSScriptRoot "bin\Release\net10.0-windows\win-x64\publish"
$exePath = Join-Path $publishDir "X670E-E.exe"

if (-not (Test-Path $exePath)) {
    Write-Host "Build succeeded but X670E-E.exe wasn't found at: $exePath" -ForegroundColor Red
    exit 1
}

$outPath = Join-Path $PSScriptRoot "X670E-E.exe"
Copy-Item $exePath $outPath -Force

# Clean up prior _Status exe name if present
$legacy = Join-Path $PSScriptRoot "X670E-E_Status.exe"
if (Test-Path $legacy) { Remove-Item $legacy -Force }

Write-Host "Done. Executable: $(Resolve-Path $outPath)" -ForegroundColor Green
