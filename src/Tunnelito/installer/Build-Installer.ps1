param([string]$Compiler = "$PSScriptRoot\tools\InnoSetup\ISCC.exe", [switch]$TestBuild, [switch]$LabBuild, [string]$Repository = '')
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
[xml]$definition = Get-Content -LiteralPath (Join-Path $project 'Tunnelito.csproj')
$version = $definition.Project.PropertyGroup.Version
& (Join-Path $PSScriptRoot 'Test-TextEncoding.ps1') -ProjectDir $project
$publish = Join-Path $project ('release\' + $version)
if ($LabBuild) {
    $publish = Join-Path $env:TEMP ("Tunnelito-Stage-" + [guid]::NewGuid().ToString("N"))
    Write-Output "Lab staging: $publish"
}
if (!(Test-Path -LiteralPath $Compiler)) { throw 'Install Inno Setup 6 and pass -Compiler with the path to ISCC.exe.' }
if ($Repository -and $Repository -notmatch '^[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}$') { throw 'Repository must be owner/repository.' }
& dotnet publish $project -c Release -r win-x64 --self-contained true -o $publish -p:TunnelitoEdition=Public "-p:GitHubRepository=$Repository"
if ($LASTEXITCODE) { throw 'Publish failed' }
& (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') /nologo /target:winexe ('/out:'+(Join-Path $publish 'LegacyRedirect.exe')) (Join-Path $PSScriptRoot 'LegacyRedirect.cs')
if($LASTEXITCODE){throw 'Upgrade compatibility launcher failed to build'}
& (Join-Path $PSScriptRoot 'Prepare-Cores.ps1') -PublishDir $publish
& (Join-Path $PSScriptRoot 'Prepare-TunBypass.ps1') -PublishDir $publish
foreach ($name in "Tunnelito.exe","Tunnelito.dll","TunnelitoFirewall.dll","Prepare-Install.ps1","LegacyRedirect.exe","bundled-cores/manifest.json") {
    if (!(Test-Path -LiteralPath (Join-Path $publish $name) -PathType Leaf)) { throw "Missing installer file: $name" }
}
$unexpected = Get-ChildItem -LiteralPath $publish -Recurse -File | Where-Object {
    $_.Name -in "settings.json","profiles.json","lab-profile.txt","Onboarding.exe" -or $_.Extension -in ".dpapi",".pfx",".log",".key"
}
if ($unexpected) { throw "Unexpected installer files: $($unexpected.Name -join [char]44)" }
$arguments = @("/DAppVersion=$version", "/DPublishDir=$publish")
$outputDir = Join-Path $PSScriptRoot "output"
if ($LabBuild) {
    $outputDir = "$publish-installer"
    New-Item -ItemType Directory -Path $outputDir | Out-Null
    $arguments += "/O$outputDir"
}
if ($TestBuild) { $arguments += '/DTestBuild=1' }
& $Compiler @arguments (Join-Path $PSScriptRoot 'Tunnelito.iss')
if ($LASTEXITCODE) { throw 'Installer compilation failed' }
if (!$TestBuild -and !$LabBuild) {
    $releaseRoot = Join-Path $project 'release'
    Set-Content -LiteralPath (Join-Path $releaseRoot 'current-pending-version.txt') -Value $version
    $syncScript = Join-Path $releaseRoot 'Switch-Current.ps1'
    if ((Test-Path -LiteralPath $syncScript) -and (Test-Path -LiteralPath (Join-Path $releaseRoot 'current'))) {
        $marker = '-File "' + $syncScript + '"'
        $existing = @(Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($marker) })
        if (!$existing.Count) {
            $running = @(Get-Process Tunnelito -ErrorAction SilentlyContinue)
            $waitId = if ($running.Count) { $running[0].Id } else { 0 }
            Start-Process powershell.exe -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-File',('"'+$syncScript+'"'),'-WaitForPid',$waitId) -WindowStyle Hidden | Out-Null
        }
    }
}
$setupName = if ($TestBuild) { 'Tunnelito-Setup-QA.exe' } else { 'Tunnelito-Setup-'+$version+'-x64.exe' }
Get-FileHash -LiteralPath (Join-Path $outputDir $setupName) -Algorithm SHA256
