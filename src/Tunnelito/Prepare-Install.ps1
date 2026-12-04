param([string]$ResultFile,[string]$ResumeToken='', [string]$DataFolder='', [int]$OnlyProcessId=0)
$ErrorActionPreference='Stop'
if(!$DataFolder){$DataFolder=$env:TUNNELITO_DATA_DIR;if(!$DataFolder){$DataFolder=Join-Path $env:LOCALAPPDATA 'Tunnelito';$legacy=Join-Path $env:LOCALAPPDATA 'RelayDesk';if(!(Test-Path -LiteralPath $DataFolder) -and (Test-Path -LiteralPath $legacy)){$DataFolder=$legacy}}}
New-Item -ItemType Directory -Path $DataFolder -Force | Out-Null
$resumePath=Join-Path $DataFolder 'update-resume.json'
if($ResumeToken -and $ResumeToken -notmatch '^[a-fA-F0-9]{32}$'){throw 'Invalid restart token'}
if($ResultFile){[IO.File]::WriteAllText($ResultFile,'')}
$identity=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$sessionId=(Get-Process -Id $PID).SessionId
$ownedApps=@(Get-CimInstance Win32_Process -Filter "Name='RelayDesk.exe' OR Name='Tunnelito.exe'" | Where-Object {
 if($_.CommandLine -match '--network-guard'){return $false}
 if($_.SessionId -ne $sessionId){return $false}
 $owner=Invoke-CimMethod -InputObject $_ -MethodName GetOwnerSid
 return $owner.Sid -eq $identity
})
$overlayHosts=@($ownedApps | Where-Object {$_.CommandLine -match '(?i)(?:^|\s)--overlay-host(?:\s|$)' -and (!$OnlyProcessId -or $_.CommandLine -match ('(?i)(?:^|\s)--overlay-host\s+'+$OnlyProcessId+'(?:\s|$)'))})
$apps=@($ownedApps | Where-Object {$_.CommandLine -notmatch '(?i)(?:^|\s)--overlay-host(?:\s|$)' -and (!$OnlyProcessId -or $_.ProcessId -eq $OnlyProcessId)})
foreach($app in $apps){
 $suspendedPending=''
 $token=[guid]::NewGuid().ToString('N')
 $prepared=$false;$modern=$false;$deadline=[DateTime]::UtcNow.AddSeconds(60)
 do {
  $brand=if((Get-Item -LiteralPath $app.ExecutablePath).VersionInfo.FileMajorPart -eq 0 -and (Get-Item -LiteralPath $app.ExecutablePath).VersionInfo.FileMinorPart -lt 37){'RelayDesk'}else{'Tunnelito'}
  $pipe=New-Object IO.Pipes.NamedPipeClientStream('.',($brand+'.Update.'+$app.ProcessId),[IO.Pipes.PipeDirection]::InOut)
  try {
   $pipe.Connect(700)
   $writer=New-Object IO.StreamWriter($pipe);$writer.AutoFlush=$true
   $reader=New-Object IO.StreamReader($pipe)
   $writer.WriteLine($token)
   $read=$reader.ReadLineAsync()
   if(!$read.Wait(10000)){throw 'Tunnelito did not acknowledge update request'}
   $reply=$read.Result;$modern=$true
   if($reply -eq 'READY'){$prepared=$true;break}
   if($reply -ne 'BUSY'){throw ('Tunnelito update request failed: '+$reply)}
  } catch [TimeoutException] {break}
  finally {$pipe.Dispose()}
  Start-Sleep -Milliseconds 250
 } while([DateTime]::UtcNow -lt $deadline)
 if($modern -and !$prepared){throw 'Tunnelito is busy. Installation has not changed application files.'}
 if(!$prepared){
  # Compatibility with releases predating the installer handshake.
  $settingsPath=Join-Path $DataFolder 'settings.json'
  $settings=if(Test-Path -LiteralPath $settingsPath){Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json}else{$null}
  $children=@(Get-CimInstance Win32_Process -Filter ('ParentProcessId='+$app.ProcessId))
  $vpn=@($children | Where-Object {$_.Name -match 'sing.?box|xray|mihomo'})
  $zapret=@($children | Where-Object {$_.Name -match '^winws2?\.exe$'})
  $profileId=if($settings){[string]$settings.LastConnectedProfileId}else{''}
  foreach($core in $vpn){if($core.CommandLine -match '([a-fA-F0-9]{32})\.runtime\.(json|yaml)'){$profileId=$Matches[1];break}}
  $state=@{Token=$token;CreatedUtc=[DateTime]::UtcNow.ToString('o');Vpn=($vpn.Count -gt 0);Zapret=($zapret.Count -gt 0);ProfileId=$profileId;SelectedProfileId=$profileId;Page=0;Section=-1;Hidden=$false;Minimized=$false;Draft=@{}}
  [IO.File]::WriteAllText($resumePath+'.tmp',(ConvertTo-Json -InputObject $state -Depth 6));Move-Item -LiteralPath ($resumePath+'.tmp') -Destination $resumePath -Force
  Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class TunnelitoCloseWindow {
 delegate bool EnumWindowsProc(IntPtr h,IntPtr l);
 [DllImport("user32.dll")]static extern bool EnumWindows(EnumWindowsProc p,IntPtr l);
 [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(IntPtr h,StringBuilder s,int n);
 [DllImport("user32.dll")]static extern bool PostMessage(IntPtr h,uint m,IntPtr w,IntPtr l);
 public static void Close(uint process) { EnumWindows((h,l)=>{uint p;GetWindowThreadProcessId(h,out p);var title=new StringBuilder(512);GetWindowText(h,title,512);if(p==process&&(title.ToString().StartsWith("Tunnelito")||title.ToString().StartsWith("Tunnelito")))PostMessage(h,0x0010,IntPtr.Zero,IntPtr.Zero);return true;},IntPtr.Zero); }
}
'@
  $pending=Join-Path $DataFolder 'pending-app-update.json'
  if(Test-Path -LiteralPath $pending){$suspendedPending=$pending+'.manual-'+$token;Move-Item -LiteralPath $pending -Destination $suspendedPending}
  [TunnelitoCloseWindow]::Close($app.ProcessId)
 }
 try {
  $deadline=[DateTime]::UtcNow.AddSeconds(60)
  while(Get-Process -Id $app.ProcessId -ErrorAction SilentlyContinue){
   if([DateTime]::UtcNow -gt $deadline){throw 'Tunnelito did not close; application files have not been replaced'}
   Start-Sleep -Milliseconds 200
  }
 } finally {if($suspendedPending -and (Test-Path -LiteralPath $suspendedPending)){Move-Item -LiteralPath $suspendedPending -Destination (Join-Path $DataFolder 'pending-app-update.json') -Force}}
 $ResumeToken=$token
}
foreach($hostProcess in $overlayHosts){
 $deadline=[DateTime]::UtcNow.AddSeconds(15)
 while(Get-Process -Id $hostProcess.ProcessId -ErrorAction SilentlyContinue){
  if([DateTime]::UtcNow -gt $deadline){throw 'Overlay did not close with its application; files have not been replaced'}
  Start-Sleep -Milliseconds 100
 }
}
if($ResumeToken){
 if(!(Test-Path -LiteralPath $resumePath)){throw 'Restart snapshot missing'}
 $state=Get-Content -LiteralPath $resumePath -Raw | ConvertFrom-Json
 if($state.Token -ne $ResumeToken){throw 'Restart snapshot token mismatch'}
}
if($ResultFile){[IO.File]::WriteAllText($ResultFile,$ResumeToken)}
Write-Output 'PASS Tunnelito closed for installation; restart snapshot prepared'
