#Requires -Version 7.0
# Local x64 build only. No driver service or network changes during packaging.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$DriverFolder,
    [Parameter(Mandatory)][string]$Destination,
    [string]$LicenseFolder = $DriverFolder
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $root) { throw 'Choose a new lab output directory.' }
$app = Join-Path $root 'App'
[IO.Directory]::CreateDirectory($app) | Out-Null
& (Join-Path $PSScriptRoot '..\Tunnelito\installer\Prepare-TunBypass.ps1') -PublishDir $app -DriverFolder $DriverFolder -LicenseFolder $LicenseFolder
$project = Join-Path $PSScriptRoot '..\Tunnelito\Tunnelito.csproj'
& dotnet publish $project -c Release -r win-x64 --self-contained true -p:TunnelitoMullvadLab=true -p:DebugType=None --nologo -o $app -v:minimal
if ($LASTEXITCODE) {throw 'Failed to build Tunnelito Lab.'}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Обход TUN.txt') -Destination $app
foreach ($name in 'Tunnelito.exe','Tunnelito.dll','TunnelitoFirewall.dll','mullvad\mullvad-split-tunnel.sys','Обход TUN.txt') {
    if (!(Test-Path -LiteralPath (Join-Path $app $name) -PathType Leaf)) { throw "Missing $name" }
}
$zip = Join-Path $root 'Tunnelito-Mullvad-Lab-win-x64.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $entries = @($archive.Entries | Where-Object Name)
    if ($entries.Count -ne @(Get-ChildItem -LiteralPath $app -Recurse -File -Force).Count) { throw 'Archive entry count mismatch.' }
    foreach ($entry in $entries) {
        $path = Join-Path $root $entry.FullName
        $stream = $entry.Open()
        try {
            if ((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath $path).Hash) {
                throw "Archive mismatch $($entry.FullName)"
            }
        } finally { $stream.Dispose() }
    }
} finally { $archive.Dispose() }
$hash = Get-FileHash -LiteralPath $zip
$hash.Hash + '  ' + [IO.Path]::GetFileName($zip) | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
Write-Output "Verified $($entries.Count) files · $zip"
Write-Output $hash.Hash
