$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $root "src"
$pkg  = Join-Path $src  "packages"

# Keep LapDoctor-Frontend.html synchronized with embedded UI
Copy-Item (Join-Path $src "LapDoctor-UI.html") (Join-Path $root "LapDoctor-Frontend.html") -Force

# Prepare portable tools\furmark folder guide for USB usage
$fmDir = Join-Path $root "tools\furmark"
New-Item -ItemType Directory -Force -Path $fmDir | Out-Null
$fmGuide = @"
HƯỚNG DẪN CHÉP FURMARK PORTABLE CHO USB LAPDOCTOR:
1. Tải bản FurMark 1.x hoặc FurMark 2.x (bản ZIP Portable từ geeks3d.com/furmark).
2. Giải nén và chép toàn bộ tệp của FurMark (sao cho có file furmark.exe) vào đúng thư mục này:
   tools\furmark\furmark.exe
3. LapDoctor.exe sẽ tự động nhận diện, gọi chạy FurMark theo độ phân giải bạn chọn, vẽ đồ thị nhiệt độ GPU realtime và tự động ngắt an toàn khi quá nhiệt!
(Nếu chưa chép furmark.exe, LapDoctor vẫn tự động chạy GPU Raymarch Shader tích hợp sẵn để tải nặng GPU và đo nhiệt độ).
"@
Set-Content -Path (Join-Path $fmDir "HUONG-DAN-FURMARK.txt") -Value $fmGuide -Encoding UTF8

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "Không tìm thấy trình biên dịch C# tích hợp sẵn tại $csc"
}

# Managed DLLs to reference & embed inside the single LapDoctor.exe
$lhmDll   = "$pkg\librehardwaremonitorlib.0.9.6\runtimes\win-x64\lib\net472\LibreHardwareMonitorLib.dll"
$ditDll   = "$pkg\diskinfotoolkit.1.1.2\lib\net472\DiskInfoToolkit.dll"
$spdDll   = "$pkg\ramspdtoolkit-ndd.1.4.2\lib\net472\RAMSPDToolkit-NDD.dll"
$hidDll   = "$pkg\hidsharp.2.6.4\lib\netstandard2.0\HidSharp.dll"
$bsDll    = "$pkg\blacksharp.core.1.0.7\lib\net472\BlackSharp.Core.dll"
$memDll   = "$pkg\system.memory.4.6.3\lib\net462\System.Memory.dll"
$bufDll   = "$pkg\system.buffers.4.6.1\lib\net462\System.Buffers.dll"
$vecDll   = "$pkg\system.numerics.vectors.4.6.1\lib\net462\System.Numerics.Vectors.dll"
$unsDll   = "$pkg\system.runtime.compilerservices.unsafe.6.1.2\lib\net462\System.Runtime.CompilerServices.Unsafe.dll"
$wvCore   = "$pkg\microsoft.web.webview2.1.0.4370.26\lib\net462\Microsoft.Web.WebView2.Core.dll"
$wvForms  = "$pkg\microsoft.web.webview2.1.0.4370.26\lib\net462\Microsoft.Web.WebView2.WinForms.dll"
$wvLoad64 = "$pkg\microsoft.web.webview2.1.0.4370.26\build\native\x64\WebView2Loader.dll"
$wvLoad86 = "$pkg\microsoft.web.webview2.1.0.4370.26\build\native\x86\WebView2Loader.dll"
$netStd   = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\netstandard.dll"

$outExe = Join-Path $root "LapTool.exe"
$oldTmp = Join-Path $root "LapTool.exe.old.tmp"
Remove-Item $oldTmp -Force -ErrorAction SilentlyContinue
if (Test-Path $outExe) {
    try {
        $fsTest = [System.IO.File]::OpenWrite($outExe)
        $fsTest.Close()
    } catch {
        Move-Item $outExe $oldTmp -Force -ErrorAction SilentlyContinue
    }
}

$cscArgs = @(
    "/nologo",
    "/optimize+",
    "/target:winexe",
    "/platform:x64",
    "/win32icon:$src\app.ico",
    "/win32manifest:$src\app.manifest",
    "/out:$outExe",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.IO.Compression.dll",
    "/r:System.IO.Compression.FileSystem.dll",
    "/r:System.Management.dll",
    "/r:System.Numerics.dll",
    "/r:System.ServiceProcess.dll",
    "/r:System.Web.Extensions.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Xml.dll",
    "/r:$netStd",
    "/r:$lhmDll",
    "/r:$ditDll",
    "/r:$bsDll",
    "/r:$wvCore",
    "/r:$wvForms",
    "/res:$lhmDll,LibreHardwareMonitorLib.dll",
    "/res:$ditDll,DiskInfoToolkit.dll",
    "/res:$spdDll,RAMSPDToolkit-NDD.dll",
    "/res:$hidDll,HidSharp.dll",
    "/res:$bsDll,BlackSharp.Core.dll",
    "/res:$memDll,System.Memory.dll",
    "/res:$bufDll,System.Buffers.dll",
    "/res:$vecDll,System.Numerics.Vectors.dll",
    "/res:$unsDll,System.Runtime.CompilerServices.Unsafe.dll",
    "/res:$wvCore,Microsoft.Web.WebView2.Core.dll",
    "/res:$wvForms,Microsoft.Web.WebView2.WinForms.dll",
    "/res:$wvLoad64,WebView2Loader_x64.dll",
    "/res:$wvLoad86,WebView2Loader_x86.dll",
    "/res:$src\app.ico,app.ico",
    "/res:$src\LapDoctor-UI.html,LapDoctor-UI.html",
    "$src\JsonLite.cs",
    "$src\VietnameseFontConverter.cs",
    "$src\PhoneLinkService.cs",
    "$src\MediaControlService.cs",
    "$src\LunarCalendarWidget.cs",
    "$src\LowLevelHardware.cs",
    "$src\DiskHealthEngine.cs",
    "$src\StorageDeepInspector.cs",
    "$src\HardwareService.cs",
    "$src\StressService.cs",
    "$src\BurnInService.cs",
    "$src\EventLogService.cs",
    "$src\ToolsService.cs",
    "$src\AppInstallerService.cs",
    "$src\UpdateService.cs",
    "$src\LocalApiServer.cs",
    "$src\Program.cs"
)

Write-Host "Đang biên dịch LapDoctor.exe (Single-File Portable)..."
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Biên dịch thất bại với mã lỗi $LASTEXITCODE"
}
$fi = Get-Item $outExe
Write-Host ("Thành công! Đã tạo " + $fi.FullName + " (" + [math]::Round($fi.Length / 1MB, 2) + " MB)")
