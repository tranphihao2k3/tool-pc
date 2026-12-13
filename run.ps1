$ErrorActionPreference = "Stop"
$dir = Join-Path $env:LOCALAPPDATA "LapTool"
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$exe = Join-Path $dir "LapTool.exe"
$url = "https://github.com/tranphihao2k3/tool-pc/releases/latest/download/LapTool.exe"

Write-Host "Dang tai LapTool ban moi nhat tu GitHub..." -ForegroundColor Cyan
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Invoke-WebRequest -Uri $url -OutFile $exe -UseBasicParsing

try {
    $desk = [Environment]::GetFolderPath("Desktop")
    if ($desk -and (Test-Path $desk)) {
        $wsh = New-Object -ComObject WScript.Shell
        $lnk = $wsh.CreateShortcut((Join-Path $desk "LapTool.lnk"))
        $lnk.TargetPath = $exe
        $lnk.WorkingDirectory = $dir
        $lnk.IconLocation = "$exe,0"
        $lnk.Description = "LapTool - Bo Cong Cu Kiem Tra & Toi Uu Laptop / PC (LapLapCanTho.store)"
        $lnk.Save()
        Write-Host "Da ghim bieu tuong LapTool ra man hinh Desktop!" -ForegroundColor Yellow
    }
} catch {}

Write-Host "Tai xong! Dang mo LapTool..." -ForegroundColor Green
Start-Process -FilePath $exe
