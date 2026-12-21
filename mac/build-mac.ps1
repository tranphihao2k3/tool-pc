param([string]$Version = "v1.0.0-mac")

$ErrorActionPreference = "Stop"
$macDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$outDir = Join-Path $macDir "dist"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

Push-Location $macDir
try {
    $env:CGO_ENABLED = "0"
    $env:GOOS = "darwin"

    $env:GOARCH = "arm64"
    Write-Host "Building lapdoctor-mac-arm64 (Apple Silicon M1-M4)..."
    go build -trimpath -ldflags="-s -w -X main.appVersion=$Version" -o (Join-Path $outDir "lapdoctor-mac-arm64") .

    $env:GOARCH = "amd64"
    Write-Host "Building lapdoctor-mac-amd64 (Intel Mac)..."
    go build -trimpath -ldflags="-s -w -X main.appVersion=$Version" -o (Join-Path $outDir "lapdoctor-mac-amd64") .

    Write-Host "Done! Output in $outDir"
} finally {
    Pop-Location
}
