function Get-LapEncryptionState([string]$drive){
 try{
  if($drive -notmatch '^[A-Z]$'){throw 'Drive'}
  $v=Get-CimInstance -Namespace 'root\CIMV2\Security\MicrosoftVolumeEncryption' -ClassName Win32_EncryptableVolume -Filter "DriveLetter='${drive}:'" -ErrorAction Stop
  if(!$v){throw 'Volume'}
  $r=Invoke-CimMethod -InputObject $v -MethodName GetConversionStatus -ErrorAction Stop
  if($r.ReturnValue -ne 0 -or $null -eq $r.ConversionStatus){throw 'Status'}
  switch($r.ConversionStatus){
   0 {return 'clear'}
   1 {return 'Ổ đã mã hóa bằng BitLocker, kể cả khi bảo vệ đang tạm ngưng.'}
   2 {return 'BitLocker đang mã hóa ổ.'}
   3 {return 'BitLocker đang giải mã. Chờ hoàn tất rồi quét lại.'}
   4 {return 'BitLocker đang tạm dừng mã hóa.'}
   5 {return 'BitLocker đang tạm dừng giải mã.'}
  }
 }catch{}
 return "Chưa đọc được BitLocker. Mở LapTool bằng quyền quản trị hoặc kiểm tra bằng lệnh manage-bde -status ${drive}:"
}
