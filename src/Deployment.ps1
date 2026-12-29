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
 if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '(^|, )O=Microsoft Corporation,' -or (Get-Item -LiteralPath $file).VersionInfo.ProductName -notmatch $name){throw 'Bộ cài không đúng sản phẩm hoặc chữ ký Microsoft không hợp lệ.'}
}
function Run-Setup($file,$arguments){
 $p=Start-Process -FilePath $file -ArgumentList $arguments -PassThru -Wait -WorkingDirectory (Split-Path $file)
 return ('{0:X8}' -f $p.ExitCode)
}
try{
 if($action -in 'scan','upgrade'){
  $dlg=New-Object Windows.Forms.OpenFileDialog
  $dlg.Filter='Windows ISO|*.iso'
  $dlg.Title='Chọn ISO Windows gốc từ Microsoft'
  if((Show-DeploymentDialog $dlg) -ne 'OK'){throw 'Chưa chọn ISO.'}
  $iso=$dlg.FileName
  Confirm-Task ("Quét ISO bằng Windows Setup với điều khoản Microsoft (/EULA Accept)? "+$iso)
  $own=$false
  try{
   $disk=Get-DiskImage -ImagePath $iso
   if(!$disk.Attached){$disk=Mount-DiskImage -ImagePath $iso -PassThru;$own=$true}
   $drive=($disk|Get-Volume|Select-Object -First 1).DriveLetter
   if(!$drive){throw 'Không đọc được ổ ISO.'}
   Check-AnswerMedia
   $exe=$drive+':\setup.exe'
   Check-Setup $exe 'Windows'
   $base='/Auto Upgrade /DynamicUpdate '+$updates
   $code=Run-Setup $exe ($base+' /Quiet /Compat ScanOnly /EULA Accept')
   $reason=@{'C1900208'='Ứng dụng hoặc driver không tương thích';'C1900200'='Máy chưa đáp ứng yêu cầu';'C190020E'='Thiếu dung lượng';'C1900204'='Không hỗ trợ giữ ứng dụng và dữ liệu với ISO này'}
   if($code -ne 'C1900210'){throw ("Quét tương thích 0x$code. "+$reason[$code]+' Xem nhật ký Windows Setup trong Panther.')}
   if($action -eq 'scan'){"Đạt kiểm tra tương thích • $iso • 0x$code";return}
   Confirm-Task ("Đã qua kiểm tra tương thích. Bắt đầu cài Windows trên "+$env:SystemDrive+" từ "+$iso+"?"+[Environment]::NewLine+"Giữ ứng dụng và dữ liệu. Máy sẽ khởi động lại. Chỉ tiếp tục khi đã sao lưu, lưu khóa khôi phục BitLocker nếu có và đóng các ứng dụng.")
   Check-AnswerMedia
   $code=Run-Setup $exe ($base+' /EULA Accept')
   if($code -ne '00000000'){throw "Windows Setup trả mã 0x$code"}
   $own=$false
   'Đã chạy Windows Setup. Kiểm tra kết quả sau khi khởi động lại.'
  }finally{if($own){Dismount-DiskImage -ImagePath $iso -ErrorAction SilentlyContinue|Out-Null}}
  return
 }
 $folder=New-Object Windows.Forms.FolderBrowserDialog
 $folder.Description='Chọn thư mục bộ cài Office • LapTool lưu XML và setup.exe tại đây'
 if((Show-DeploymentDialog $folder) -ne 'OK'){throw 'Chưa chọn thư mục.'}
 $dir=$folder.SelectedPath
 $exe=Join-Path $dir 'setup.exe'
 $cfg=Join-Path $dir ('LapTool-'+[guid]::NewGuid().ToString('N').Substring(0,8)+'.xml')
 if($action -eq 'offline' -and !(Test-Path -LiteralPath (Join-Path $dir 'Office\Data'))){throw 'Chọn thư mục chứa Office\Data đã tải.'}
 if($action -ne 'xml' -and !(Test-Path -LiteralPath $exe)){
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
   Check-Setup $odt 'Microsoft|Office|Extractor'
   if((Run-Setup $odt ('/quiet /extract:"'+$temp+'"')) -ne '00000000'){throw 'Không giải nén được ODT.'}
   [IO.File]::Copy((Join-Path $temp 'setup.exe'),$exe)
  }catch{throw ($_.Exception.Message+' Tải ODT từ Microsoft và giải nén setup.exe vào thư mục đã chọn.')}
  finally{foreach($file in @($odt,(Join-Path $temp 'setup.exe'))){if($file){Remove-Item -LiteralPath $file -ErrorAction SilentlyContinue}}}
 }
 if($action -ne 'xml'){Check-Setup $exe 'Office'}
 [IO.File]::WriteAllText($cfg,$xml)
 if($action -eq 'xml'){"Đã lưu $cfg";return}
 $mode='/download'
 if($action -ne 'download'){
  Confirm-Task ("Áp dụng cấu hình Office trên máy này? Có thể thay đổi các ứng dụng Office hiện có. Đóng Office trước khi tiếp tục." +[Environment]::NewLine+$xml)
  $mode='/configure'
 }
 $code=Run-Setup $exe ($mode+' "'+$cfg+'"')
 if($code -ne '00000000'){throw "Office Deployment Tool trả mã 0x$code"}
 "ODT $mode hoàn tất • $dir"
}catch{[Console]::WriteLine($_.Exception.Message);exit 1}
