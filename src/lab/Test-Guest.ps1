param([Parameter(Mandatory)][string]$PasswordFile,
      [ValidateSet('Public','Dev')][string]$Edition='Public',
      [string]$VM='Tunnelito-Lab-1',[string]$User='LabUser',
      [string]$VBox="$env:ProgramFiles\Oracle\VirtualBox\VBoxManage.exe")
$ErrorActionPreference='Stop'
function Invoke-VBox {
    & $VBox @args
    if($LASTEXITCODE){throw "VirtualBox failed with code $LASTEXITCODE"}
}
$auth=@("--username=$User","--passwordfile=$PasswordFile")
$id='Tunnelito-'+$Edition+'-'+[guid]::NewGuid().ToString('N').Substring(0,8)
$work=Join-Path $env:TEMP $id
$guest="C:\Users\$User\$id"
$bin=Join-Path $work 'bin'
New-Item -ItemType Directory $bin | Out-Null
Write-Output "Results: $work"
Invoke-VBox list runningvms
foreach($name in 'Checks','MigrationChecks','DirectNetworkChecks','OnboardingChecks'){
    $project=Join-Path $PSScriptRoot "../Tunnelito.$name"
    & dotnet publish $project -c Release -r win-x64 --self-contained true "-p:TunnelitoEdition=$Edition" -p:NuGetAudit=false -o $bin -v:q
    if($LASTEXITCODE){throw "Build failed: $name"}
}
$commands=@(
    "Tunnelito.Checks.exe --edition $Edition",
    "Tunnelito.Checks.exe --offline-recovery",
    "Tunnelito.MigrationChecks.exe",
    "Tunnelito.DirectNetworkChecks.exe",
    "Onboarding.exe",
    "Onboarding.exe --configured"
)
$lines=@('@echo off','cd /d "%~dp0"','set failed=0')
foreach($command in $commands){
    $lines+="echo RUN $command"
    $lines+="start /wait /b $command"
    $lines+='if errorlevel 1 (echo FAILED & set failed=1)'
}
$lines+='exit /b %failed%'
$lines | Set-Content "$bin\run.cmd" -Encoding ASCII
tar.exe -acf "$work\tests.zip" -C $bin .
if($LASTEXITCODE){throw 'Packaging failed'}
$expectedHash=(Get-FileHash -LiteralPath "$work\tests.zip" -Algorithm SHA256).Hash
foreach($attempt in 1..2){
    & $VBox guestcontrol $VM copyto @auth "$work\tests.zip" "$guest.zip"
    $copyExit=$LASTEXITCODE
    $digest=& $VBox guestcontrol $VM run @auth --timeout=30000 --exe=C:\Windows\System32\certutil.exe -- -hashfile "$guest.zip" SHA256
    if($digest -contains $expectedHash){break}
    if($attempt -eq 2){throw "Guest package hash mismatch after transfer (exit $copyExit)"}
}
function Invoke-LabCommand([string]$Command){
    Invoke-VBox guestcontrol $VM run @auth --timeout=240000 --exe=C:\Windows\System32\cmd.exe -- /c $Command
}
Invoke-LabCommand "mkdir $guest && tar -xf $guest.zip -C $guest"
try {
    Invoke-LabCommand "$guest\run.cmd > $guest\report.txt 2>&1"
} finally {
    Invoke-VBox guestcontrol $VM copyfrom @auth "$guest\report.txt" "$work\report.txt"
    Get-Content "$work\report.txt"
    Invoke-VBox guestcontrol $VM copyfrom @auth --recursive "$guest\screenshots" "$work"
}
$report=Get-Content "$work\report.txt"
$expected=@(1,18,16,6,1,1)
$index=-1
$count=0
foreach($line in $report){
    if($line -like 'RUN *'){
        if($index -ge 0 -and $count -ne $expected[$index]){throw "Incomplete suite: $($commands[$index])"}
        $index++
        if($index -ge $commands.Count -or $line -ne "RUN $($commands[$index])"){throw "Unexpected command: $line"}
        $count=0
    } elseif($line -like 'PASS *'){
        $count++
    } elseif($line -match '^FAIL'){throw "Guest failure: $line"}
}
if($index -ne $commands.Count-1 -or $count -ne $expected[-1] -or $report[-1] -ne 'PASS configured'){
    throw 'Missing final guest results'
}
