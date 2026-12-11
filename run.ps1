$ErrorActionPreference = "Stop"
$dir = Join-Path $env:TEMP "LapTool"
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$exe = Join-Path $dir "LapTool.exe"
$url = "https://github.com/tranphihao2k3/tool-pc/releases/latest/download/LapTool.exe"

Write-Host "Dang tai LapTool ban moi nhat tu GitHub..." -ForegroundColor Cyan
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Invoke-WebRequest -Uri $url -OutFile $exe -UseBasicParsing
Write-Host "Tai xong! Dang mo LapTool..." -ForegroundColor Green
Start-Process -FilePath $exe
