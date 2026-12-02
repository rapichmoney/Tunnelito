param([Parameter(Mandatory=$true)][string]$Executable)
$ErrorActionPreference='Stop'
$folder=Join-Path $env:TEMP ('Tunnelito-activation-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $folder|Out-Null
[IO.File]::WriteAllText((Join-Path $folder 'settings.json'),'{"UiMode":"orbit","UiDefaultVersion":1,"TrayEnabled":false,"QuietMode":false,"CheckComponentUpdates":false}')
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ActivationWindow {
 [DllImport("user32.dll")]public static extern bool ShowWindow(IntPtr h,int cmd);
 [DllImport("user32.dll")]public static extern bool IsIconic(IntPtr h);
 [DllImport("user32.dll")]public static extern bool PostMessage(IntPtr h,uint m,IntPtr w,IntPtr l);
}
'@
$first=$null
try {
 $start=New-Object Diagnostics.ProcessStartInfo;$start.FileName=$Executable;$start.UseShellExecute=$false;$start.EnvironmentVariables['TUNNELITO_DATA_DIR']=$folder
 $first=[Diagnostics.Process]::Start($start);$deadline=[DateTime]::UtcNow.AddSeconds(20)
 do{Start-Sleep -Milliseconds 100;$first.Refresh()}while(!$first.MainWindowHandle -and !$first.HasExited -and [DateTime]::UtcNow -lt $deadline)
 if(!$first.MainWindowHandle){throw 'First instance did not open'}
 [ActivationWindow]::ShowWindow($first.MainWindowHandle,6)|Out-Null
 Start-Sleep -Seconds 1
 $second=[Diagnostics.Process]::Start($start)
 if(!$second.WaitForExit(10000)){throw 'Second instance did not exit'}
 Start-Sleep -Seconds 1;$first.Refresh()
 if($first.HasExited -or [ActivationWindow]::IsIconic($first.MainWindowHandle)){throw 'Existing window did not restore'}
 'PASS second launch activates the existing window without a modal dialog'
}finally {
 if($first -and !$first.HasExited){[ActivationWindow]::PostMessage($first.MainWindowHandle,0x10,[IntPtr]::Zero,[IntPtr]::Zero)|Out-Null;if(!$first.WaitForExit(10000)){$first.Kill()}}
}
