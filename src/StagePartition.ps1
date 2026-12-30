$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
[Console]::OutputEncoding=[Text.Encoding]::UTF8

function Get-StagePlan {
 if($env:SystemDrive -ne 'C:' -or $gb -lt 16 -or $gb -gt 64){throw 'Chỉ hỗ trợ Windows trên C và phân vùng tạm 16–64 GiB.'}
 $p=Get-Partition -DriveLetter C
 $d=Get-Disk -Number $p.DiskNumber
 $v=Get-Volume -DriveLetter C
 if(!$p.IsBoot -or $p.Type -ne 'Basic' -or $p.IsReadOnly -or $v.FileSystem -ne 'NTFS' -or $v.HealthStatus -ne 'Healthy' -or $d.HealthStatus -ne 'Healthy' -or $d.IsReadOnly -or $d.IsOffline -or $d.BusType -notin 'SATA','ATA','NVMe','SCSI','RAID','SAS','MMC','UFS','IDE'){
   throw 'Cần ổ C nội bộ NTFS, trạng thái tốt và có quyền ghi.'
 }
 if($d.PartitionStyle -ne 'GPT' -or !(Get-Partition -DiskNumber $d.Number | Where-Object {$_.IsSystem -and $_.Type -eq 'System'})){throw 'Cần UEFI và phân vùng EFI trên cùng đĩa GPT với C.'}
 if(!$d.UniqueId -or !$p.Guid -or $expected -ne ([string]$d.UniqueId+'_'+$p.Offset+'_'+$p.Size)){throw 'Ổ C đã thay đổi. Hãy quét lại.'}
 $state=Get-LapEncryptionState C
 if($state -ne 'clear'){throw "Không thể tách C. $state"}
 if(Get-Volume -FileSystemLabel LAPTOOL_SETUP -ErrorAction SilentlyContinue){throw 'Đã có LAPTOOL_SETUP. Hãy quét lại thay vì tách thêm.'}
 $limit=Get-PartitionSupportedSize -DriveLetter C
 if(!$limit.SizeMin -or $limit.SizeMin -gt $p.Size){throw 'Windows không xác định được mức thu nhỏ an toàn.'}
 $max=[math]::Floor(([double]$p.Size-$limit.SizeMin)/1GB)
 $max=[math]::Min([double]$max,[math]::Floor($p.Size/1GB)-64)
 $max=[math]::Max(0.0,[math]::Min([double]$max,[math]::Floor($v.SizeRemaining/1GB)-20))
 if($gb -gt $max){throw "Chỉ tách được tối đa $max GiB. C cần giữ 64 GiB tổng và 20 GiB trống. Hãy giảm dung lượng hoặc dùng USB."}
 $bytes=$gb*1GB
 $after=$p.Size-$bytes
 $offset=$p.Offset+$after
 if($offset%1MB){throw 'Ranh giới phân vùng không phù hợp. Hãy dùng USB.'}
 [pscustomobject]@{source=$p;after=$after;offset=$offset;bytes=$bytes
   token=("$($d.Number):$($p.PartitionNumber):$($p.Guid):${offset}:$bytes" -replace '[{}]','')
   summary="Disk $($d.Number) · C còn trống $([math]::Floor($v.SizeRemaining/1GB)) GiB · Có thể tách $max GiB`r`nC từ $([math]::Round($p.Size/1GB,1)) xuống $([math]::Round($after/1GB,1)) GiB · Ổ mới $gb GiB"}
}

$started=$false
try {
 if(!([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Hãy chạy LapTool bằng quyền Administrator.'}
 $plan=Get-StagePlan
 if(!$apply){$plan | Select-Object token,summary | ConvertTo-Json -Compress;return}
 if($approved -cne $plan.token){throw 'Phân vùng đã thay đổi sau khi xác nhận. Hãy quét lại.'}
 $p=$plan.source
 $started=$true
 Resize-Partition -InputObject $p -Size $plan.after -Confirm:$false | Out-Null
 $current=Get-Partition -DriveLetter C
 if($current.Guid -ne $p.Guid -or $current.DiskNumber -ne $p.DiskNumber -or $current.Size -ne $plan.after -or $current.Offset+$current.Size -ne $plan.offset){throw 'Không xác minh được ranh giới mới của C.'}
 $new=New-Partition -DiskNumber $current.DiskNumber -Offset $plan.offset -Size $plan.bytes -AssignDriveLetter -ErrorAction Stop
 if(!$new.Guid -or !$new.DriveLetter -or $new.Guid -eq $p.Guid){throw 'Không xác định được phân vùng vừa tạo.'}
 $part=Get-Partition -DriveLetter $new.DriveLetter
 if($part.Guid -ne $new.Guid -or $part.DiskNumber -ne $current.DiskNumber -or $part.Offset -ne $plan.offset -or $part.Size -ne $plan.bytes -or $part.IsBoot -or $part.IsSystem -or $part.Type -ne 'Basic'){throw 'Không thể xác minh phân vùng mới. Đã dừng trước khi định dạng.'}
 $raw=$part | Get-Volume
 if(!$raw -or $raw.FileSystem -notin '','RAW',$null){throw 'Ổ mới không ở trạng thái RAW. Đã dừng trước khi định dạng.'}
 Format-Volume -Partition $part -FileSystem NTFS -NewFileSystemLabel LAPTOOL_SETUP -Confirm:$false | Out-Null
 $result=$part | Get-Volume
 if($result.FileSystem -ne 'NTFS' -or $result.FileSystemLabel -ne 'LAPTOOL_SETUP'){throw 'Chưa xác minh được định dạng NTFS.'}
 @{letter=[string]$part.DriveLetter;id=([string](Get-Disk -Number $part.DiskNumber).UniqueId+'_'+$part.Offset+'_'+$part.Size)} | ConvertTo-Json -Compress
}catch{
 if($started){[Console]::WriteLine('Ổ đĩa có thể đã thay đổi. Không tạo lại. Hãy kiểm tra Disk Management (diskmgmt.msc).')}
 [Console]::WriteLine($_.Exception.Message);exit 1
}
