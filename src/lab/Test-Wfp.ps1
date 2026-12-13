param([switch]$GuestOnly,[switch]$RemoteProfile,[switch]$CheckOnly)
$ErrorActionPreference='Stop'
if(!$GuestOnly -or $env:USERNAME -ne 'LabUser' -or (Get-CimInstance Win32_ComputerSystem).Model -ne 'VirtualBox'){throw 'Only run in the LabUser VirtualBox guest'}
$root="$env:ProgramFiles\Tunnelito"
if(Get-Process Tunnelito -ErrorAction SilentlyContinue){throw 'Close Tunnelito first'}
$core=(Get-ChildItem "$root\bundled-cores" -Recurse -Filter sing-box.exe | Select-Object -First 1).FullName
if(!$core){throw 'No bundled sing-box'}
Add-Type -TypeDefinition @"
using System.Runtime.InteropServices;
public static class LabWfp {
[DllImport(@"$root\TunnelitoFirewall.dll",CharSet=CharSet.Unicode,ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]public static extern uint TunnelitoKillSwitchArm(string core,string tunnel,string test);
[DllImport(@"$root\TunnelitoFirewall.dll")]public static extern uint TunnelitoKillSwitchRelease();
[DllImport(@"$root\TunnelitoFirewall.dll")]public static extern uint TunnelitoKillSwitchState(out uint count);
}
"@
function CountFilters{
 [uint32]$n=0
 if([LabWfp]::TunnelitoKillSwitchState([ref]$n)){throw 'WFP state failed'}
 return $n
}
function TestPathTcp{
 $c=New-Object Net.Sockets.TcpClient
 try{if(!$c.ConnectAsync('1.1.1.1',443).Wait(4000)){throw 'TCP timeout is not proof of blocking'};return $c.Connected}
 catch {
  $cause=$_.Exception.GetBaseException()
  if($cause -is [System.Net.Sockets.SocketException] -and $cause.SocketErrorCode -eq [System.Net.Sockets.SocketError]::AccessDenied){return $false}
  throw
 }
 finally{$c.Dispose()}
}
function AssertLab($ok,$label){
 if(!$ok){throw "FAIL $label"}
 "PASS $label"
}
function ArmLab($alias){
 $code=[LabWfp]::TunnelitoKillSwitchArm($core,$alias,'')
 AssertLab ($code -eq 0 -and (CountFilters) -gt 0) "global filters $alias ($code)"
}
AssertLab ((CountFilters) -eq 0) 'clean baseline'
AssertLab (TestPathTcp) 'baseline TCP'
$work=New-Item -ItemType Directory "$env:TEMP\wfp-$([guid]::NewGuid())"
'{"inbounds":[{"type":"tun","interface_name":"LabTunnel","address":["172.30.55.1/30"],"auto_route":true,"strict_route":true}],"outbounds":[{"type":"direct","tag":"direct"}],"route":{"auto_detect_interface":true}}' | Set-Content "$work\config.json" -Encoding ASCII
if($RemoteProfile){
 Add-Type -AssemblyName System.Web
 $link=[uri]([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'lab-profile.txt')).Trim())
 $q=[Web.HttpUtility]::ParseQueryString($link.Query)
 AssertLab ($link.Scheme -eq 'vless' -and $link.HostNameType -eq 'IPv4' -and $link.Port -eq 443 -and $q['type'] -eq 'ws' -and $q['security'] -eq 'tls') 'VLESS WS TLS'
 $cfg=Get-Content "$work\config.json" -Raw | ConvertFrom-Json
 $cfg.outbounds=@(@{type='vless';tag='proxy';server=$link.Host;server_port=443;uuid=([guid]$link.UserInfo).ToString()
  tls=@{enabled=$true;server_name=$q['sni'];utls=@{enabled=$true;fingerprint=$q['fp']}}
  transport=@{type='ws';path=$q['path'];headers=@{Host=$q['host']}}})
 $cfg.route | Add-Member -NotePropertyName final -NotePropertyValue proxy
 $cfg | ConvertTo-Json -Depth 10 | Set-Content "$work\config.json" -Encoding ASCII
}
try{
 & $core check -c "$work\config.json"
 AssertLab ($LASTEXITCODE -eq 0) 'sing-box config'
 if($CheckOnly){return}
 AssertLab ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) 'guest admin'
$child=$null
try{
 ArmLab ''
 AssertLab (!(TestPathTcp)) 'direct TCP blocked'
 $child=Start-Process $core -ArgumentList 'run -c config.json' -WorkingDirectory $work.FullName -RedirectStandardError "$work\err.txt" -PassThru
 Start-Sleep 5
 if($child.HasExited){Get-Content "$work\err.txt";throw 'Core exited'}
 AssertLab (@(Get-NetRoute -InterfaceAlias LabTunnel -AddressFamily IPv4 | Where-Object { $_.DestinationPrefix -in '0.0.0.0/1','0.0.0.0/0' }).Count -gt 0) 'TUN route installed'
 ArmLab 'LabTunnel'
 AssertLab (TestPathTcp) 'TCP through sing-box TUN'
 if($RemoteProfile){
  $status=curl.exe -q -sS --noproxy '*' --resolve 'one.one.one.one:443:1.1.1.1' --max-time 15 -o NUL -w '%{http_code}' https://one.one.one.one/cdn-cgi/trace
  AssertLab ($LASTEXITCODE -eq 0 -and $status -eq '200') 'HTTPS through protected TUN'
 }
 $child.Kill()
 AssertLab ($child.WaitForExit(5000)) 'simulated core crash'
 Start-Sleep 3
 AssertLab ((CountFilters) -gt 0 -and !(TestPathTcp)) 'no direct TCP after crash'
 $release=Start-Process "$root\Tunnelito.exe" -ArgumentList '--release-kill-switch' -PassThru
 AssertLab ($release.WaitForExit(20000) -and $release.ExitCode -eq 0 -and (CountFilters) -eq 0) 'emergency release'
 AssertLab (TestPathTcp) 'TCP recovered by emergency command before cleanup'
}finally{
 if($child -and !$child.HasExited){$child.Kill()}
 if([LabWfp]::TunnelitoKillSwitchRelease()){throw 'Cleanup failed'}
}
AssertLab ((CountFilters) -eq 0) 'no leftover filters'
AssertLab (TestPathTcp) 'TCP recovered'
AssertLab (@(Resolve-DnsName example.com -Type A -DnsOnly | Where-Object IPAddress).Count -gt 0) 'DNS resolves after release'
'FINISHED'

}finally{Remove-Item -LiteralPath (Join-Path $work.FullName 'config.json') -ErrorAction SilentlyContinue}
