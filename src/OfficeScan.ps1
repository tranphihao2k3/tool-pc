function Assert-OfficeClosed {
 if(Get-Process WINWORD,EXCEL,POWERPNT,MSACCESS,MSPUB,OUTLOOK,ONENOTE,VISIO,WINPROJ -ErrorAction SilentlyContinue){throw 'Hãy đóng ứng dụng Office rồi thử lại. Chưa gỡ.'}
}
function Get-OfficeState {
 $ids=@();$msi=@();$other=@();$build=@();$folders=@()
 foreach($reg in 'HKLM:\SOFTWARE\Microsoft','HKLM:\SOFTWARE\WOW6432Node\Microsoft'){
  $key="$reg\Office\ClickToRun\Configuration"
  if(Test-Path $key){
   $c=Get-ItemProperty $key
   $ids+=@($c.ProductReleaseIds -split ','|ForEach-Object {$_.Trim()}|Where-Object {$_})
   $build+="$($c.VersionToReport) · $($c.Platform)"
   if($c.InstallationPath){$folders+="$($c.InstallationPath)\root\Office16"}
  }
  foreach($entry in Get-ItemProperty "$reg\Windows\CurrentVersion\Uninstall\*" -ErrorAction SilentlyContinue){
   if($entry.Publisher -notmatch '^Microsoft' -or !$entry.WindowsInstaller){continue}
   $title=$entry.DisplayName
   if($title -match '^Microsoft (Office )?(Visio|Project)\b'){$other+=$title}
   elseif($title -match '^Microsoft (Office|Word|Excel|PowerPoint|Outlook|Access|Publisher|OneNote)\b.*(2007|2010|2013|2016)' -and $title -notmatch 'Update|Runtime|Interop|Add.in|MUI|Proof|Language|Viewer|Component|Redistributable'){$msi+=$title}
  }
 }
 foreach($base in @($env:ProgramFiles,[Environment]::GetEnvironmentVariable('ProgramFiles(x86)'),$env:ProgramW6432)|Select-Object -Unique){
  if($base){foreach($sub in 'root\Office16','Office16','Office15','Office14','Office12'){$folders+="$base\Microsoft Office\$sub"}}
 }
 $names=[ordered]@{WINWORD='Word';EXCEL='Excel';POWERPNT='PowerPoint';OUTLOOK='Outlook';ONENOTE='OneNote';MSACCESS='Access';MSPUB='Publisher';VISIO='Visio';WINPROJ='Project'}
 $found=@(foreach($app in $names.Keys){
  foreach($folder in $folders){if(Test-Path -LiteralPath "$folder\$app.exe" -PathType Leaf){$names[$app];break}}
 })
 $ids=@($ids|Sort-Object -Unique)
 $suites=@($ids|Where-Object {$_ -match '^(O365|ProPlus|Professional|Standard|HomeBusiness|HomeStudent|Home20|Personal|Mondo|Word|Excel|PowerPoint|Access|Outlook|Publisher|OneNote)[a-z0-9]*(Retail|Volume)$'})
 [pscustomobject]@{products=$ids;remove=$suites;legacy=@($msi|Sort-Object -Unique);protected=@($other|Sort-Object -Unique);version=($build|Sort-Object -Unique) -join ', ';apps=$found}
}
function Invoke-OfficeClean($state){
 if($state.legacy.Count -and $state.protected.Count){throw 'Có Visio hoặc Project dạng MSI. Dừng để bảo toàn các sản phẩm này.'}
 if(!$state.remove.Count -and !$state.legacy.Count){throw 'Không có bộ Office được hỗ trợ để gỡ. Hãy quét lại.'}
 $add=([xml]$xml).Configuration.Add
 $arch=if($add.OfficeClientEdition -eq '64'){'x64'}else{'x86'}
 $lang=$add.Product.Language.ID
 $files=@(Get-ChildItem -LiteralPath (Join-Path $dir 'Office\Data') -Directory -ErrorAction SilentlyContinue|Where-Object {
  $core=Get-Item -LiteralPath "$($_.FullName)\stream.$arch.x-none.dat" -ErrorAction SilentlyContinue
  $local=Get-Item -LiteralPath "$($_.FullName)\stream.$arch.$lang.dat" -ErrorAction SilentlyContinue
  $core.Length -gt 100MB -and $local.Length -gt 0
 })
 $cab=Get-Item -LiteralPath (Join-Path $dir ("Office\Data\v"+$add.OfficeClientEdition+".cab")) -ErrorAction SilentlyContinue
 if(!$files.Count -or !$cab.Length){throw 'Bộ cài chưa đủ dữ liệu hoặc sai kiến trúc, ngôn ngữ. Chưa gỡ Office.'}
 $current=Get-OfficeState
 if((($state.remove+$state.legacy) -join ',') -ne (($current.remove+$current.legacy) -join ',') -or ($state.legacy.Count -and $current.protected.Count)){throw 'Office đã thay đổi. Hãy quét lại.'}
 if($state.remove.Count){
  $items=($state.remove|ForEach-Object {'<Product ID="'+$_+'"/>'}) -join ''
  $uninstall=$cfg+'.remove.xml'
  [IO.File]::WriteAllText($uninstall,'<Configuration><Remove All="FALSE">'+$items+'</Remove><Display Level="None"/></Configuration>')
  $rc=Run-Setup $exe ('/configure "'+$uninstall+'"')
  if($rc -ne '00000000'){throw "Gỡ Office trả mã 0x$rc. Dừng cài mới."}
  if((Get-OfficeState).remove.Count){throw 'Vẫn còn Office Click-to-Run. Dừng cài mới, hãy quét lại.'}
 }
 if($state.legacy.Count){[IO.File]::WriteAllText($cfg,$xml.Replace('</Configuration>','<RemoveMSI/></Configuration>'))}
}
