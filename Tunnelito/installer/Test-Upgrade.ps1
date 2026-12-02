param([Parameter(Mandatory=$true)][string]$Installer,[Parameter(Mandatory=$true)][string]$Report,[switch]$Automatic)
$ErrorActionPreference='Stop'
$result=[ordered]@{Installed=$false;Profiles=$false;Routing=$false;Certificate=$false;Resume=$false;DataMoved=$false;Error=''}
try {
 $data=Join-Path $env:LOCALAPPDATA 'RelayDesk';$newData=Join-Path $env:LOCALAPPDATA 'Tunnelito'
 if(!(Test-Path -LiteralPath $data)){throw 'Expected legacy data directory'}
 $before=Get-Content (Join-Path $data 'settings.json') -Raw|ConvertFrom-Json
 $oldProfiles=Get-Content (Join-Path $data 'profiles.json') -Raw|ConvertFrom-Json
 if(Test-Path (Join-Path $newData 'profiles.json')){$additional=Get-Content (Join-Path $newData 'profiles.json') -Raw|ConvertFrom-Json;$oldProfiles=@($oldProfiles)+@($additional|Where-Object {$_.Id -notin @($oldProfiles.Id)})}
 $cert=(Get-FileHash (Join-Path $data 'https-inspection\authority.dpapi')).Hash
 $backup=Join-Path $env:LOCALAPPDATA ('Tunnelito-migration-backups\before-upgrade-'+[guid]::NewGuid().ToString('N'));New-Item -ItemType Directory -Path $backup -Force|Out-Null
 foreach($name in @('profiles.json','settings.json')){Copy-Item -LiteralPath (Join-Path $data $name) -Destination $backup}
 if($Automatic){
  $roots=@((Join-Path $env:ProgramFiles 'RelayDesk'),(Join-Path $env:ProgramFiles 'Tunnelito'))
  $oldApp=@(Get-CimInstance Win32_Process -Filter "Name='Tunnelito.exe'"|Where-Object {$_.ExecutablePath -in @($roots|ForEach-Object {Join-Path $_ 'Tunnelito.exe'}) -and $_.CommandLine -notmatch '--overlay-host|--network-guard'})
  if($oldApp.Count -ne 1){throw 'Expected one legacy application'}
  $oldInstall=Split-Path $oldApp[0].ExecutablePath -Parent;$activeData=if($oldInstall -eq $roots[0]){$data}else{$newData}
  $downloads=Join-Path $activeData 'application-updates';New-Item -ItemType Directory -Path $downloads -Force|Out-Null
  $copy=Join-Path $downloads 'Tunnelito-Setup-0.37.0-x64.exe';Copy-Item -LiteralPath $Installer -Destination $copy
  $tokenFile=Join-Path $backup 'resume-token.txt'
  & (Join-Path $PSScriptRoot '..\Prepare-Install.ps1') -OnlyProcessId $oldApp[0].ProcessId -DataFolder $activeData -ResultFile $tokenFile
  $token=[IO.File]::ReadAllText($tokenFile);$hash=(Get-FileHash $copy).Hash
  $process=Start-Process powershell.exe -WindowStyle Hidden -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-File',('"'+(Join-Path $oldInstall 'Apply-Update.ps1')+'"'),'-ParentId',$oldApp[0].ProcessId,'-Installer',('"'+$copy+'"'),'-Sha256',$hash,'-DataFolder',('"'+$activeData+'"'),'-InstallDirectory',('"'+$oldInstall+'"'),'-ResumeToken',$token) -PassThru
 }else{$process=Start-Process -FilePath $Installer -WindowStyle Hidden -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',('/LOG="'+(Join-Path $backup 'install.log')+'"')) -PassThru}
 if(!$process.WaitForExit(180000)){throw 'Installer/update did not finish in three minutes'};if($process.ExitCode -ne 0){throw ('Installer exited '+$process.ExitCode)}
 $exe=Join-Path $env:ProgramFiles 'Tunnelito\Tunnelito.exe';$result.Installed=(Get-Item $exe).VersionInfo.ProductVersion -like '0.37.0*'
 $deadline=[DateTime]::UtcNow.AddSeconds(30);while(!(Test-Path -LiteralPath (Join-Path $newData 'migration-complete.json')) -and [DateTime]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 250}
 $result.DataMoved=(Test-Path -LiteralPath $newData) -and !(Test-Path -LiteralPath $data)
 $newProfiles=Get-Content (Join-Path $newData 'profiles.json') -Raw|ConvertFrom-Json
 function Normalize($profiles){
  foreach($profile in $profiles){if($profile.Config){try{$profile.Config=($profile.Config|ConvertFrom-Json)}catch{}}}
  $text=ConvertTo-Json -InputObject @($profiles) -Depth 100 -Compress
  $oldPrefix=($data|ConvertTo-Json -Compress).Trim('"');$newPrefix=($newData|ConvertTo-Json -Compress).Trim('"')
  $text=$text.Replace($oldPrefix,$newPrefix)
  $oldInstall=((Join-Path $env:ProgramFiles 'RelayDesk')|ConvertTo-Json -Compress).Trim('"');$newInstall=((Join-Path $env:ProgramFiles 'Tunnelito')|ConvertTo-Json -Compress).Trim('"')
  return $text.Replace($oldInstall,$newInstall)
 }
 $result.Profiles=(Normalize $oldProfiles) -eq (Normalize $newProfiles)
 $after=Get-Content (Join-Path $newData 'settings.json') -Raw|ConvertFrom-Json
 $result.Routing=($before.Connection|ConvertTo-Json -Compress) -eq ($after.Connection|ConvertTo-Json -Compress) -and ($before.SharedQuickRoutes|ConvertTo-Json -Depth 100 -Compress) -eq ($after.SharedQuickRoutes|ConvertTo-Json -Depth 100 -Compress) -and $before.LastConnectedProfileId -eq $after.LastConnectedProfileId
 $result.Certificate=$cert -eq (Get-FileHash (Join-Path $newData 'https-inspection\authority.dpapi')).Hash
 $deadline=[DateTime]::UtcNow.AddSeconds(60)
 do {
  Start-Sleep -Milliseconds 500
  $app=@(Get-CimInstance Win32_Process -Filter "Name='Tunnelito.exe'"|Where-Object {$_.ExecutablePath -eq $exe -and $_.CommandLine -notmatch '--network-guard|--overlay-host'})
  $core=@(if($app.Count -eq 1){Get-CimInstance Win32_Process -Filter ('ParentProcessId='+$app[0].ProcessId)|Where-Object Name -eq 'sing-box.exe'})
 }while(($app.Count -ne 1 -or $core.Count -eq 0) -and [DateTime]::UtcNow -lt $deadline)
 $result.Resume=$app.Count -eq 1 -and $core.Count -gt 0
 $result.Version=(Get-Item $exe).VersionInfo.ProductVersion;$result.Backup=$backup
}catch{$result.Error=$_.Exception.Message}
finally{[IO.File]::WriteAllText($Report,($result|ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($false))}
