$ErrorActionPreference='Stop'
$old=Join-Path $env:ProgramFiles 'RelayDesk'
$current=Join-Path $env:ProgramFiles 'Tunnelito'
if(!(Test-Path -LiteralPath (Join-Path $current 'Tunnelito.exe')) -or !(Test-Path -LiteralPath $old)){exit}
$registration=Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\RelayDesk-Desktop-A7B02E29-4D16-47F0-B8F3-3B829E1F024D_is1'
if($registration.InstallLocation.TrimEnd('\') -ne $current){throw 'Installation has not migrated'}
$deadline=[DateTime]::UtcNow.AddMinutes(3)
do {
 Start-Sleep -Seconds 2
 $active=@(Get-CimInstance Win32_Process|Where-Object {($_.ExecutablePath -and $_.ExecutablePath.StartsWith($old+'\',[StringComparison]::OrdinalIgnoreCase)) -or ($_.Name -eq 'powershell.exe' -and $_.CommandLine -and $_.CommandLine.Contains($old+'\Apply-Update.ps1'))})
}while($active.Count -gt 0 -and [DateTime]::UtcNow -lt $deadline)
if($active.Count -gt 0){exit}
$backupRoot=Join-Path $env:LOCALAPPDATA 'Tunnelito-migration-backups'
New-Item -ItemType Directory -Path $backupRoot -Force|Out-Null
$destination=Join-Path $backupRoot ('installation-'+[Guid]::NewGuid().ToString('N'))
if([IO.Path]::GetFullPath($old) -ne (Join-Path $env:ProgramFiles 'RelayDesk') -or ![IO.Path]::GetFullPath($destination).StartsWith([IO.Path]::GetFullPath($backupRoot)+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Invalid migration boundaries'}
if((Get-Item -LiteralPath $old).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Legacy installation is a link'}
Move-Item -LiteralPath $old -Destination $destination
