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
