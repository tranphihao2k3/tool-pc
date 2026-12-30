$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
Add-Type -AssemblyName System.Windows.Forms
function Show-DeploymentDialog($dialog,$message){
 $owner=New-Object Windows.Forms.Form
 try{
  $owner.ShowInTaskbar=$false
  $owner.FormBorderStyle='None'
  $owner.StartPosition='CenterScreen'
  $owner.Width=1
  $owner.Height=1
  $owner.TopMost=$true
  $owner.Show()
  $owner.Activate()
  if($dialog){return $dialog.ShowDialog($owner)}
  return [Windows.Forms.MessageBox]::Show($owner,$message,'LapTool',4,48,256)
 }finally{$owner.Dispose()}
}
function Confirm-Task($message){
 if((Show-DeploymentDialog $null $message) -ne 'Yes'){throw 'Đã hủy thao tác.'}
}
function Check-AnswerMedia {
 foreach($volume in [IO.DriveInfo]::GetDrives()){
  if($volume.DriveType -notin 'CDRom','Removable' -or !$volume.IsReady){continue}
  $answer=Join-Path $volume.RootDirectory.FullName 'autounattend.xml'
  if(Test-Path -LiteralPath $answer){
   throw "Phát hiện $answer có thể đổi chế độ Windows Setup. Tháo USB hoặc đĩa cài tự động, sau đó chọn ISO gốc và quét lại."
  }
 }
}
function Check-Setup($file,$name){
 $sig=Get-AuthenticodeSignature -LiteralPath $file
 if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '(^|, )O=Microsoft Corporation,' -or ($name -and (Get-Item -LiteralPath $file).VersionInfo.ProductName -notmatch $name)){throw 'Bộ cài không đúng sản phẩm hoặc chữ ký Microsoft không hợp lệ.'}
}
function Run-Setup($file,$arguments){
 if($arguments -like '/download*'){
  $p=Start-Process -FilePath $file -ArgumentList $arguments -PassThru -WorkingDirectory $dir -WindowStyle Hidden
  while(!$p.WaitForExit(2500)){
   $bytes=(Get-ChildItem -LiteralPath (Join-Path $dir 'Office\Data') -Recurse -File -ErrorAction SilentlyContinue|Measure-Object Length -Sum).Sum
   [Console]::WriteLine("LAP_PHASE:Đang tải Office · $([math]::Round($bytes/1MB)) MB trong thư mục tải · Có thể mất vài phút")
  }
 }elseif($arguments -like '/configure*'){
  $p=Start-Process -FilePath $file -ArgumentList $arguments -PassThru -Wait -WorkingDirectory $dir -WindowStyle Hidden
 }else{
  $p=Start-Process -FilePath $file -ArgumentList $arguments -PassThru -Wait -WorkingDirectory (Split-Path $file)
 }
 return ('{0:X8}' -f $p.ExitCode)
}
try{
 if($action -eq 'officeScan'){Get-OfficeState|ConvertTo-Json -Depth 4 -Compress;return}
 # WINDOWS_TASK
 $installing=$action -in 'install','offline'
 if($installing){
  [Console]::WriteLine('LAP_PHASE:Kiểm tra Office và chờ xác nhận')
  $state=Get-OfficeState
  $add=([xml]$xml).Configuration.Add
  if(!$clean -and (($state.version -match 'x86' -and $add.OfficeClientEdition -eq '64') -or ($state.version -match 'x64' -and $add.OfficeClientEdition -eq '32'))){
   throw 'Office trên máy khác kiến trúc. Chọn cùng 32/64-bit hoặc bật Cài mới sau khi xem danh sách gỡ.'
  }
  $summary="Cài "+$add.Product.ID+" · "+$add.OfficeClientEdition+"-bit · "+$add.Product.Language.ID
  if($clean){
   if(!$state.remove.Count -and !$state.legacy.Count){throw 'Không tìm thấy bản Office cần gỡ. Hãy quét lại.'}
   if($state.legacy.Count -and $state.protected.Count){throw 'Dừng để bảo vệ Project và Visio MSI.'}
   $summary+="`nGỡ trước: "+(($state.remove+$state.legacy) -join ', ')+". Nếu cài mới lỗi, bản cũ không tự khôi phục."
  }
  Assert-OfficeClosed
  Confirm-Task ($summary+"`nĐồng ý điều khoản Microsoft Office (microsoft.com/useterms) và bắt đầu cài tự động? Giữ kết nối mạng và không mở Office cho tới khi hoàn tất.")
  $xml=$xml.Replace('Level="Full" AcceptEULA="FALSE"','Level="None" AcceptEULA="TRUE"')
 }
 if($action -eq 'install'){
  $dir=Join-Path $env:LOCALAPPDATA ('LapTool\Office\'+$add.Product.ID+'-'+$add.OfficeClientEdition+'-'+$add.Product.Language.ID)
  [IO.Directory]::CreateDirectory($dir)|Out-Null
 }else{
 $folder=New-Object Windows.Forms.FolderBrowserDialog
 $folder.Description='Chọn thư mục bộ cài Office • LapTool lưu XML và setup.exe tại đây'
 if((Show-DeploymentDialog $folder) -ne 'OK'){throw 'Chưa chọn thư mục.'}
 $dir=$folder.SelectedPath
 }
 $exe=Join-Path $dir 'setup.exe'
 $cfg=Join-Path $dir ('LapTool-'+[guid]::NewGuid().ToString('N').Substring(0,8)+'.xml')
 if($action -eq 'offline' -and !(Test-Path -LiteralPath (Join-Path $dir 'Office\Data'))){throw 'Chọn thư mục chứa Office\Data đã tải.'}
 if($action -ne 'xml' -and !(Test-Path -LiteralPath $exe)){
  [Console]::WriteLine('LAP_PHASE:Đang tải Office Deployment Tool từ Microsoft')
  if($action -eq 'offline'){throw 'Thiếu setup.exe của Office Deployment Tool.'}
  $temp=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
  New-Item -ItemType Directory -Path $temp|Out-Null
  try{
   [Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
   $web=New-Object Net.WebClient
   $page=$web.DownloadString('https://www.microsoft.com/en-us/download/details.aspx?id=49117')
   $url=[regex]::Match($page,'https://download\.microsoft\.com/download/[\w./-]+/officedeploymenttool[\w.-]*\.exe','IgnoreCase').Value
   if(!$url){throw 'Không tìm được liên kết ODT.'}
   $odt=Join-Path $temp 'odt.exe'
   $web.DownloadFile($url,$odt)
   Check-Setup $odt ''
   if((Run-Setup $odt ('/quiet /extract:"'+$temp+'"')) -ne '00000000'){throw 'Không giải nén được ODT.'}
   Check-Setup (Join-Path $temp 'setup.exe') 'Office'
   [IO.File]::Copy((Join-Path $temp 'setup.exe'),$exe)
  }catch{throw ($_.Exception.Message+' Tải ODT từ Microsoft và giải nén setup.exe vào thư mục đã chọn.')}
  finally{foreach($file in @($odt,(Join-Path $temp 'setup.exe'))){if($file){Remove-Item -LiteralPath $file -ErrorAction SilentlyContinue}}}
 }
 if($action -ne 'xml'){Check-Setup $exe 'Office'}
 [IO.File]::WriteAllText($cfg,$xml)
 if($action -eq 'xml'){"Đã lưu $cfg";return}
 $mode='/download'
 if($installing){
  if($action -eq 'install'){
   $rc=Run-Setup $exe ('/download "'+$cfg+'"')
   if($rc -ne '00000000'){throw "Không tải được bộ cài (0x$rc). Chưa gỡ Office."}
  }
  Assert-OfficeClosed
  if($clean){[Console]::WriteLine('LAP_PHASE:Kiểm tra bộ cài và gỡ phiên bản cũ');Invoke-OfficeClean $state}
  [Console]::WriteLine('LAP_PHASE:Đang cài Office · Vui lòng giữ LapTool mở')
  $mode='/configure'
 }
 $code=Run-Setup $exe ($mode+' "'+$cfg+'"')
 if($code -ne '00000000'){throw "Office Deployment Tool trả mã 0x$code"}
 if($installing){
  $after=Get-OfficeState
  if($after.products -notcontains $add.Product.ID){throw 'ODT đã chạy nhưng chưa xác minh được sản phẩm mới. Hãy quét lại Office.'}
  $missing=@($selectedApps -split ','|Where-Object {$after.apps -notcontains $_})
  if($missing.Count){throw ('Chưa tìm thấy sau khi cài: '+($missing -join ', '))}
 }
 "ODT $mode hoàn tất • $dir"
}catch{[Console]::WriteLine($_.Exception.Message);exit 1}
