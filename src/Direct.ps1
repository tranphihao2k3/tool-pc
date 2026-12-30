$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$own=$false
function Inventory {
 $diskMap=@{}
 foreach($disk in Get-Disk){$diskMap[[string]$disk.Number]=$disk}
 $parts=@(Get-Partition|ForEach-Object {
  $p=$_
  $d=$diskMap[[string]$p.DiskNumber]
  if(!$d){throw 'Danh sách ổ đĩa đã thay đổi. Hãy quét lại.'}
  $letter=if($p.DriveLetter -match '[A-Z]'){[string]$p.DriveLetter}else{''}
  $v=if($letter){$p|Get-Volume -ErrorAction SilentlyContinue|Select-Object -First 1}else{$null}
  $stage=$false
  $encryption=if($p.IsBoot -and $letter){Get-LapEncryptionState $letter}else{''}
  if($letter -and $v.FileSystem -eq 'NTFS' -and !$p.IsBoot -and !$p.IsSystem -and !$d.IsOffline -and !$d.IsReadOnly -and $d.BusType -notin 'USB','File Backed Virtual','iSCSI','Spaces' -and ($mode -eq 'boot' -or $v.SizeRemaining -gt 14GB)){
    $encryption=Get-LapEncryptionState $letter
    $stage=($encryption -eq 'clear')
  }
  [ordered]@{disk=$p.DiskNumber;num=$p.PartitionNumber;name=$d.FriendlyName;style=[string]$d.PartitionStyle;letter=$letter;kind=$p.Type;gb=[math]::Round($p.Size/1GB,2);free=[math]::Floor($v.SizeRemaining/1GB);stage=$stage;encryption=$encryption;os=$p.IsBoot;efi=$p.IsSystem;id=([string]$d.UniqueId+'_'+$p.Offset+'_'+$p.Size)}
 })
 return $parts
}
function Bcd {
 $r=& "$env:SystemRoot\System32\bcdedit.exe" @args
 if($LASTEXITCODE){throw "BCD: $r"}
}
try{
 if($mode -eq 'inventory'){@{parts=@(Inventory)}|ConvertTo-Json -Compress -Depth 4;return}
 if($mode -in 'boot','check'){
  $inventory=@(Inventory)
  $chosen=@($inventory|Where-Object {$_.letter -eq $target -and $_.id -eq $targetId -and !$_.efi})
  if($chosen.Count -ne 1 -or $target -eq $letterStage){throw 'Phân vùng đích thay đổi. Hãy quét lại.'}
  $part=@($inventory|Where-Object {$_.letter -eq $letterStage -and $_.stage -and $_.id -eq $stageId})
  if($part.Count -ne 1){throw 'Ổ chứa bộ cài không còn phù hợp.'}
  if(!(@(Get-Partition|Where-Object {$_.IsSystem -and $_.Type -eq 'System'}).Count)){throw 'Cần máy UEFI/GPT.'}
  if($mode -eq 'check'){
   $required=[math]::Ceiling((Get-Item -LiteralPath $iso).Length/1GB)+6
   if($part[0].free -lt $required){throw "Ổ chứa cần ít nhất $required GB trống, chưa tính ứng dụng và driver."}
   $dest=$chosen[0]
   "UEFI/GPT · Đích dự kiến Disk $($dest.disk), phân vùng $($dest.num) ($($dest.gb) GB). Giữ ổ $letterStage với $($part[0].free) GB trống. Hãy kiểm tra dung lượng gói ứng dụng và sao lưu trước khi cài."
   return
  }
  if(!(Test-Path -LiteralPath "$dir\Autounattend.xml") -or !(Test-Path -LiteralPath "$dir\setup.exe")){throw 'Không tìm thấy bộ cài đã chuẩn bị.'}
  $sdi=$dir+'\boot\boot.sdi'
  $wim=$dir+'\sources\boot.wim'
  if(!(Test-Path $sdi) -or !(Test-Path $wim)){throw 'Thiếu tệp WinPE.'}
  $dev=[guid]::NewGuid().ToString('B')
  $loader=[guid]::NewGuid().ToString('B')
  $file=$wim.Substring(2)
  $ram="ramdisk=[$letterStage"+":]$file,$dev"
  try{
   Bcd /create $dev /d 'LapTool RAM' /device
   Bcd /set $dev ramdisksdidevice ("partition="+$letterStage+":")
   Bcd /set $dev ramdisksdipath $sdi.Substring(2)
   Bcd /create $loader /d 'LapTool Windows Setup' /application osloader
   Bcd /set $loader device $ram
   Bcd /set $loader osdevice $ram
   Bcd /set $loader path '\windows\system32\boot\winload.efi'
   Bcd /set $loader systemroot '\windows'
   Bcd /set $loader winpe yes
   Bcd /set $loader detecthal yes
   Set-Content -LiteralPath "$dir\boot-ids.txt" -Value @($loader,$dev)
   Bcd /bootsequence $loader /addfirst
  }catch{
   & "$env:SystemRoot\System32\bcdedit.exe" /delete $loader /cleanup |Out-Null
   & "$env:SystemRoot\System32\bcdedit.exe" /delete $dev |Out-Null
   throw
  }
  return
 }
 if($mode -eq 'prepare'){
  $wim="$dir\sources\boot.wim"
  $mount=New-Item -ItemType Directory -Path "$dir\Mount"
  (Get-Item $wim).IsReadOnly=$false
  Mount-WindowsImage -ImagePath $wim -Index 2 -Path $mount.FullName |Out-Null
  try{
    $system=Join-Path $mount.FullName 'Windows\System32'
    $folder=Split-Path $dir -Leaf
    $cmd=@'
@echo off
wpeinit
for %%i in (C D E F G H I J K L M N O P Q R S T U V W X Y Z) do if exist "%%i:\FOLDER\Autounattend.xml" (
 echo Do NOT format %%i: - Windows installation media.
 "%%i:\FOLDER\setup.exe" /unattend:"%%i:\FOLDER\Autounattend.xml"
 goto end
)
echo Windows installation media not found.
:end
pause
wpeutil reboot
'@
    Set-Content "$system\LapSetup.cmd" $cmd.Replace('FOLDER',$folder) -Encoding ASCII
    Set-Content "$system\winpeshl.ini" "[LaunchApps]`r`n%SYSTEMROOT%\System32\cmd.exe, /c %SYSTEMROOT%\System32\LapSetup.cmd" -Encoding ASCII -Force
    Dismount-WindowsImage -Path $mount.FullName -Save|Out-Null
  }catch{Dismount-WindowsImage -Path $mount.FullName -Discard -ErrorAction SilentlyContinue|Out-Null;throw}
  return
 }
 $disk=Get-DiskImage -ImagePath $iso
 if(!$disk.Attached){$disk=Mount-DiskImage -ImagePath $iso -PassThru;$own=$true}
 $root=[string]($disk|Get-Volume|Select-Object -First 1).DriveLetter+':\'
 $sig=Get-AuthenticodeSignature -LiteralPath ($root+'setup.exe')
 if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation,' -or !(Test-Path ($root+'efi\boot\bootx64.efi'))){throw 'Cần ISO Windows Microsoft x64.'}
 $path=$root+'sources\install.wim'
 if(!(Test-Path $path)){$path=$root+'sources\install.esd'}
 $images=@()
 try{
  $fs=[IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
  try{
   $hdr=New-Object byte[] 208
   if($fs.Read($hdr,0,208) -eq 208 -and [Text.Encoding]::ASCII.GetString($hdr,0,5) -eq 'MSWIM'){
    $flags=$hdr[79]
    $sz=[BitConverter]::ToUInt64($hdr,72) -band 0x00FFFFFFFFFFFFFF
    $off=[BitConverter]::ToInt64($hdr,80)
    if(($flags -band 4) -eq 0 -and $off -gt 0 -and $sz -gt 0 -and $sz -lt 16MB){
     $fs.Seek($off,[IO.SeekOrigin]::Begin)|Out-Null
     $xbuf=New-Object byte[] ([int]$sz)
     $read=0
     while($read -lt $xbuf.Length){
      $n=$fs.Read($xbuf,$read,$xbuf.Length-$read)
      if($n -le 0){break}
      $read+=$n
     }
     if($read -eq $xbuf.Length){
      $start=if($xbuf.Length -ge 2 -and $xbuf[0] -eq 0xFF -and $xbuf[1] -eq 0xFE){2}else{0}
      $xstr=[Text.Encoding]::Unicode.GetString($xbuf,$start,$xbuf.Length-$start).Trim([char]0)
      [xml]$xdoc=$xstr
      $images=@($xdoc.WIM.IMAGE|ForEach-Object {@{index=[int]$_.INDEX;name=if($_.NAME){[string]$_.NAME}else{[string]$_.DISPLAYNAME}}})
     }
    }
   }
  }finally{$fs.Dispose()}
 }catch{$images=@()}
 if(!$images.Count){$images=@(Get-WindowsImage -ImagePath $path|ForEach-Object {@{index=$_.ImageIndex;name=$_.ImageName}})}
 if(!$images.Count){throw 'Không đọc được phiên bản Windows.'}
 @{images=$images}|ConvertTo-Json -Depth 3 -Compress
}catch{[Console]::WriteLine($_.Exception.Message);exit 1}
finally{if($own){Dismount-DiskImage -ImagePath $iso -ErrorAction SilentlyContinue|Out-Null}}
