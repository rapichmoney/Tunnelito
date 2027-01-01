[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishDir,
    [string]$DriverFolder,
    [string]$LicenseFolder = $DriverFolder
)
$ErrorActionPreference = 'Stop'
# Pinned upstream x64 release 1.3.1.0, including its corresponding source revision.
$binary = 'https://raw.githubusercontent.com/mullvad/mullvadvpn-app-binaries/123905c561566a4da4610a1e04f2380fe55c5afa/x86_64-pc-windows-msvc/split-tunnel'
$source = 'https://raw.githubusercontent.com/mullvad/win-split-tunnel/81ada9f3ca1e0233f8cf41617d5aecc8c812089b'
$hashes = [ordered]@{
    'mullvad-split-tunnel.sys' = 'B5C6D9A1C5B467DD82CB4FDB78AAA5314CB8DF945088B4457D95D14C03061654'
    'mullvad-split-tunnel.cat' = 'E66E76CA48B8FF83E466C31504D8D310C49B7790676D12B6D4D7CC2EEAF0A2BA'
    'mullvad-split-tunnel.inf' = '03F2D717CE829CAD5A322F178B52ECD71587DF35A42434B25AA67BA481F5C6A9'
    'LICENSE-GPL.md' = '8951BDA6E616DF7418FF3F80D9699F96DA704DF64F3BC9F0D5BB75A103680456'
    'LICENSE-MPL.txt' = '66A3107D5AD6A058AAB753EAAC2047CCB2ED0E39465DD0FE5844DA3E300D5172'
}
$destination = Join-Path (Resolve-Path -LiteralPath $PublishDir).Path 'mullvad'
$cache = Join-Path $PSScriptRoot 'core-cache\win-split-1.3.1.0-x64'
[IO.Directory]::CreateDirectory($destination) | Out-Null
foreach ($name in $hashes.Keys) {
    $license = $name.StartsWith('LICENSE')
    $from = if ($license) { $LicenseFolder } else { $DriverFolder }
    if (!$from) {
        $from = $cache
        [IO.Directory]::CreateDirectory($cache) | Out-Null
        $cached = Join-Path $cache $name
        if (!(Test-Path -LiteralPath $cached)) {
            $base = if ($license) { $source } else { $binary }
            $tmp = "$cached.$([guid]::NewGuid().ToString('N')).partial"
            try {
                if (Get-Command curl.exe -ErrorAction SilentlyContinue) {
                    & curl.exe --fail --location --silent --show-error --proto '=https' --retry 3 --retry-all-errors --max-time 60 --output $tmp "$base/$name"
                    if ($LASTEXITCODE) { throw "Download failed: $name" }
                } else { Invoke-WebRequest -UseBasicParsing -Uri "$base/$name" -OutFile $tmp -TimeoutSec 60 }
                if ((Get-FileHash -LiteralPath $tmp -Algorithm SHA256).Hash -ne $hashes[$name]) { throw "Invalid upstream file: $name" }
                Move-Item -LiteralPath $tmp -Destination $cached
            }
            finally { if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp } }
        }
    }
    $path = Join-Path $destination $name
    $artifact = Join-Path $from $name
    if ($license) {
        # Git on Windows may check out the upstream license with CRLF.
        $value = [IO.File]::ReadAllText($artifact).Replace([string][char]13 + [char]10, [string][char]10)
        [IO.File]::WriteAllText($path, $value, [Text.UTF8Encoding]::new($false))
    } else { Copy-Item -LiteralPath $artifact -Destination $path -Force }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $hashes[$name]) { throw "Invalid packaged file: $name" }
    if ($name -match '\.(sys|cat)$' -and (Get-AuthenticodeSignature -LiteralPath $path).Status -ne 'Valid') {
        throw "Untrusted signature on $name"
    }
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Mullvad.NOTICE.txt') -Destination $destination -Force
Write-Output 'PASS Mullvad Split Tunnel 1.3.1.0 (x64), 5 SHA-256 digests, driver and catalog signatures'
