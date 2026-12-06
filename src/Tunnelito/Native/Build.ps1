param([Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference='Stop'
$source=Join-Path $PSScriptRoot 'KillSwitch.cpp'
if((Test-Path -LiteralPath $Output) -and (Get-Item -LiteralPath $Output).LastWriteTimeUtc -gt (Get-Item -LiteralPath $source).LastWriteTimeUtc){exit 0}
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs=& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if(!$vs){throw 'Visual C++ x64 build tools are required for the Windows kill switch.'}
$directory=Split-Path $Output -Parent
New-Item -ItemType Directory -Path $directory -Force|Out-Null
$dev=Join-Path $vs 'Common7\Tools\VsDevCmd.bat'
$command='call "'+$dev+'" -arch=x64 -host_arch=x64 >nul && cl.exe /nologo /LD /EHsc /std:c++17 /O2 /MT /utf-8 /Fo"'+(Join-Path $directory 'KillSwitch.obj')+'" "'+$source+'" /link /IMPLIB:"'+(Join-Path $directory 'TunnelitoFirewall.lib')+'" /OUT:"'+$Output+'"'
$buildPath=$env:Path
try {
    $env:Path=($env:Path -split ';' | Where-Object {$_ -notmatch '[&"|]'}) -join ';'
    & $env:ComSpec /d /s /c $command
    if($LASTEXITCODE){throw 'Native kill switch compilation failed'}
} finally {$env:Path=$buildPath}
