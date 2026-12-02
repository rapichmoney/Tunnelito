param([Parameter(Mandatory=$true)][string]$Report)
$ErrorActionPreference='Stop'
$data=Join-Path $env:LOCALAPPDATA 'Tunnelito';$exe=Join-Path $env:ProgramFiles 'Tunnelito\Tunnelito.exe'
$result=[ordered]@{Graceful=$false;Crash=$false;ProfilePreserved=$false;Resumed=$false;Error=''}
$resumeNeeded=$false
function MainProcess {return @(Get-CimInstance Win32_Process -Filter "Name='Tunnelito.exe'"|Where-Object {$_.ExecutablePath -eq $exe -and $_.CommandLine -notmatch '--network-guard|--overlay-host'})}
function NetworkOff {
 $deadline=[DateTime]::UtcNow.AddSeconds(15)
 do {
  $proxy=Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
  $routes=@(Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue|Where-Object InterfaceAlias -like 'Tunnelito-*')
  if($proxy.ProxyEnable -ne 1 -and $routes.Count -eq 0){break};Start-Sleep -Milliseconds 250
 }while([DateTime]::UtcNow -lt $deadline)
 if($proxy.ProxyEnable -eq 1 -or $routes.Count -ne 0){throw 'Proxy or TUN routes remained after shutdown'}
 $http=Invoke-WebRequest 'http://www.msftconnecttest.com/connecttest.txt' -UseBasicParsing -TimeoutSec 10
 if($http.StatusCode -ne 200 -or $http.Content -notmatch 'Microsoft Connect Test'){throw 'Direct HTTP test failed'}
 $https=Invoke-WebRequest 'https://ya.ru/' -UseBasicParsing -TimeoutSec 10
 if($https.StatusCode -ne 200){throw 'Direct HTTPS test failed'}
 return $true
}
function ResumeApp {
 Start-Process -FilePath $exe -ArgumentList @('--resume-update',$script:token)|Out-Null
 $deadline=[DateTime]::UtcNow.AddSeconds(60)
 do {
  Start-Sleep -Milliseconds 250;$app=@(MainProcess)
  $cores=@(if($app.Count -eq 1){Get-CimInstance Win32_Process -Filter ('ParentProcessId='+$app[0].ProcessId)|Where-Object Name -eq 'sing-box.exe'})
  $proxy=Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
  $lease=if(Test-Path (Join-Path $data 'proxy-recovery.json')){Get-Content (Join-Path $data 'proxy-recovery.json') -Raw|ConvertFrom-Json}else{$null}
  $ready=$app.Count -eq 1 -and $cores.Count -gt 0 -and $proxy.ProxyEnable -eq 1 -and $lease.OwnerPid -eq $app[0].ProcessId
 }while(!$ready -and [DateTime]::UtcNow -lt $deadline)
 if(!$ready){throw 'VPN and proxy lease did not resume'}
 $script:resumeNeeded=$false
}
try {
 $settings=Get-Content (Join-Path $data 'settings.json') -Raw|ConvertFrom-Json;$originalProfile=$settings.LastConnectedProfileId
 $app=@(MainProcess);if($app.Count -ne 1){throw 'Expected one installed instance'}
 $oldPid=$app[0].ProcessId;$token=[guid]::NewGuid().ToString('N')
 $pipe=[IO.Pipes.NamedPipeClientStream]::new('.','Tunnelito.Update.'+$oldPid,[IO.Pipes.PipeDirection]::InOut)
 try{$pipe.Connect(5000);$writer=[IO.StreamWriter]::new($pipe);$reader=[IO.StreamReader]::new($pipe);$writer.AutoFlush=$true;$writer.WriteLine($token);if($reader.ReadLine() -ne 'READY'){throw 'Application is busy'};$resumeNeeded=$true}finally{$pipe.Dispose()}
 $deadline=[DateTime]::UtcNow.AddSeconds(25);while((Get-Process -Id $oldPid -ErrorAction SilentlyContinue) -and [DateTime]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 100}
 if(Get-Process -Id $oldPid -ErrorAction SilentlyContinue){throw 'Application did not close'}
 $savedState=Get-Content (Join-Path $data 'update-resume.json') -Raw|ConvertFrom-Json
 $result.Graceful=NetworkOff;ResumeApp
 $app=@(MainProcess);$token=[guid]::NewGuid().ToString('N')
 $state=@{Token=$token;CreatedUtc=[DateTime]::UtcNow.ToString('o');Vpn=$savedState.Vpn;Zapret=$savedState.Zapret;ProfileId=$originalProfile;SelectedProfileId=$originalProfile;Page=0;Section=-1;Hidden=$false;Minimized=$false;Draft=@{}}
 [IO.File]::WriteAllText((Join-Path $data 'update-resume.json'),($state|ConvertTo-Json -Depth 8))
 $resumeNeeded=$true;Stop-Process -Id $app[0].ProcessId -Force
 $result.Crash=NetworkOff;ResumeApp
 $after=Get-Content (Join-Path $data 'settings.json') -Raw|ConvertFrom-Json
 $result.ProfilePreserved=$after.LastConnectedProfileId -eq $originalProfile;$result.Resumed=$true
}catch{$result.Error=$_.Exception.Message}
finally {
 if($resumeNeeded -and (MainProcess).Count -eq 0){try{ResumeApp;$result.Resumed=$true}catch{$result.ResumeError=$_.Exception.Message}}
 [IO.File]::WriteAllText($Report,($result|ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($false))
}
