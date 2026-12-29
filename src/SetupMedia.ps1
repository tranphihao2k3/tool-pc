$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$own=$false
try{
 $disk=Get-DiskImage -ImagePath $iso
 if(!$disk.Attached){$disk=Mount-DiskImage -ImagePath $iso -PassThru;$own=$true}
 $letter=($disk|Get-Volume|Select-Object -First 1).DriveLetter
 if(!$letter){throw 'Không gắn được ISO.'}
 $root=$letter+':\'
 $sig=Get-AuthenticodeSignature -LiteralPath ($root+'setup.exe')
 if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation,' -or !(Test-Path -LiteralPath ($root+'efi\boot\bootx64.efi'))){throw 'Cần ISO Windows x64 gốc có chữ ký hợp lệ.'}
 if((Test-Path -LiteralPath ($root+'autounattend.xml')) -or (Test-Path -LiteralPath ($root+'sources\$OEM$'))){throw 'ISO đã tùy chỉnh. Hãy dùng ISO gốc.'}
 $wim=$root+'sources\install.wim'
 $esd=$root+'sources\install.esd'
 if(!(Test-Path -LiteralPath $wim) -and !(Test-Path -LiteralPath $esd)){throw 'Thiếu install.wim hoặc install.esd.'}
 $volume=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($dest))
 if($volume.AvailableFreeSpace -lt (Get-Item -LiteralPath $iso).Length){throw 'Thiếu dung lượng để chép ISO.'}
 $split=$volume.DriveFormat -eq 'FAT32' -and (Test-Path -LiteralPath $wim) -and (Get-Item -LiteralPath $wim).Length -ge 4GB
 $extra=@()
 if($split){$extra=@('/XF','install.wim')}
 & "$env:SystemRoot\System32\robocopy.exe" ($root+'.') (Join-Path $dest '.') /E /R:1 /W:1 /XJ /NFL /NDL /NJH /NJS /NP @extra | Out-Null
 if($LASTEXITCODE -ge 8){throw "Lỗi sao chép bộ cài ($LASTEXITCODE)."}
 if($split){
  $swm=Join-Path $dest 'sources\install.swm'
  & "$env:SystemRoot\System32\dism.exe" /Split-Image "/ImageFile:$wim" "/SWMFile:$swm" /FileSize:3700 | Out-Null
  if($LASTEXITCODE -ne 0){throw "Lỗi tách WIM ($LASTEXITCODE)."}
 }
}catch{[Console]::WriteLine($_.Exception.Message);exit 1}
finally{if($own){Dismount-DiskImage -ImagePath $iso -ErrorAction SilentlyContinue|Out-Null}}
