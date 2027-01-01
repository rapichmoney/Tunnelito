using System.Configuration;
using System.Data;
using System.Windows;

namespace Tunnelito;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    public static bool UseOrbitUi {get;set;}=true;
    private Mutex? instance;
    bool overlayHost;
    readonly CancellationTokenSource activationCancel=new();
    public static bool WindowsStartupLaunch { get; private set; }
    public static string UpdateResumeToken {get;private set;}="";
    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args is ["--mullvad-worker"])
        {
            overlayHost = true;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunMullvadWorker();
            return;
        }
#if TUNNELITO_MULLVAD_LAB
        if (e.Args is ["--mullvad-lab"])
        {
            overlayHost = true;
            if (!EngineSession.IsAdmin())
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
                    {
                        UseShellExecute = true, Verb = "runas", Arguments = "--mullvad-lab",
                        WorkingDirectory = AppContext.BaseDirectory
                    })?.Dispose();
                }
                catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Обход TUN"); }
                Shutdown();
                return;
            }
            const string labSuffix = ".MullvadLab";
            if (SingleInstance.Activate(labSuffix)) { Shutdown(); return; }
            instance = new Mutex(true, @"Local\Tunnelito.Desktop" + labSuffix, out var createdLab);
            if (!createdLab) { SingleInstance.Activate(labSuffix, 3000); Shutdown(); return; }
            base.OnStartup(e);
            ButtonHoverOutline.Initialize();
            MainWindow = new MullvadLabWindow();
            MainWindow.Show();
            _ = SingleInstance.Listen(labSuffix, activationCancel.Token);
            return;
        }
#endif
        if (e.Args.Contains("--preview-update-notice", StringComparer.Ordinal))
        {
            overlayHost = true;
            base.OnStartup(e);
            ButtonHoverOutline.Initialize();
            MainWindow = DesktopNotice.Update(AppUpdates.CurrentVersion + " (предпросмотр)", () => { }, () => { });
            MainWindow.Show();
            return;
        }
        if(e.Args.FirstOrDefault()=="--release-kill-switch")
        {
            try
            {
                if(!EngineSession.IsAdmin())System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=true,Verb="runas",Arguments="--release-kill-switch"});
                else KillSwitch.Release();
                Shutdown(0);
            }
            catch{Shutdown(1);}return;
        }
        if(e.Args.FirstOrDefault()=="--network-guard"){overlayHost=true;ShutdownMode=ShutdownMode.OnExplicitShutdown;_=GuardAndExit(e.Args);return;}
        if(e.Args.FirstOrDefault() is "--install-https-certificate" or "--remove-https-certificate")
        {
            overlayHost=true;
            try{string folder=UserData.CertificateFolder;if(e.Args[0]=="--install-https-certificate")HttpsCertificate.Install(folder);else HttpsCertificate.Remove(folder);Shutdown(0);}
            catch{Shutdown(1);}return;
        }
        if(e.Args.FirstOrDefault()=="--overlay-host"){overlayHost=true;ShutdownMode=ShutdownMode.OnExplicitShutdown;_=OverlayBridge.Host(e.Args);return;}
        int dataIndex = Array.IndexOf(e.Args, "--test-data-dir");
        if (dataIndex >= 0 && dataIndex + 1 < e.Args.Length)
        {
            Environment.SetEnvironmentVariable("TUNNELITO_DATA_DIR", System.IO.Path.GetFullPath(e.Args[dataIndex + 1]));
            Environment.SetEnvironmentVariable("TUNNELITO_TEST_SUBSCRIPTION_REFRESH", "1");
        }
        int previousIndex = Array.IndexOf(e.Args, "--wait-for-instance");
        if (previousIndex >= 0 && previousIndex + 1 < e.Args.Length &&
            int.TryParse(e.Args[previousIndex + 1], out var previousId) && previousId != Environment.ProcessId)
        {
            try
            {
                using var previous = System.Diagnostics.Process.GetProcessById(previousId);
                if (!previous.WaitForExit(20000)) { Shutdown(); return; }
            }
            catch (ArgumentException) { }
        }
        if(Environment.GetEnvironmentVariable("TUNNELITO_DATA_DIR")==null)UserData.EnsureMigrated();
        WindowsStartupLaunch = e.Args.Contains("--windows-startup", StringComparer.Ordinal);
        int resumeIndex=Array.IndexOf(e.Args,"--resume-update");
        if(resumeIndex>=0&&resumeIndex+1<e.Args.Length)UpdateResumeToken=e.Args[resumeIndex+1];
        var isolatedFolder = Environment.GetEnvironmentVariable("TUNNELITO_DATA_DIR");
        var suffix = string.IsNullOrWhiteSpace(isolatedFolder) ? "" : "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(isolatedFolder).ToUpperInvariant())))[..16];
        if ((string.IsNullOrWhiteSpace(isolatedFolder) || e.Args.Contains("--request-admin")) && !EngineSession.IsAdmin())
        {
            try
            {
                var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas", WorkingDirectory = System.IO.Path.GetDirectoryName(Environment.ProcessPath!)! };
                foreach (var argument in e.Args) start.ArgumentList.Add(argument);
                System.Diagnostics.Process.Start(start);
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { MessageBox.Show("Запуск отменён: Windows не получила разрешение администратора. Открой Tunnelito снова и подтверди запрос, чтобы использовать TUN и zapret.", "Tunnelito"); }
            catch (System.ComponentModel.Win32Exception ex) { MessageBox.Show("Не удалось запросить права администратора: " + ex.Message, "Tunnelito"); }
            Shutdown(); return;
        }
        if(!WindowsStartupLaunch&&SingleInstance.Activate(suffix)){Shutdown();return;}
        instance = new Mutex(true, @"Local\Tunnelito.Desktop" + suffix, out var created);
        if (!created) { if (!WindowsStartupLaunch)SingleInstance.Activate(suffix,3000); Shutdown(); return; }
        ProgramJournal.Write("Приложение запущено.", "lifecycle");
        DispatcherUnhandledException += (_, error) => ProgramJournal.Write(error.Exception.ToString(), "crash");
        AppDomain.CurrentDomain.UnhandledException += (_, error) => ProgramJournal.Write(error.ExceptionObject.ToString() ?? "Unhandled exception", "crash");
        TaskScheduler.UnobservedTaskException += (_, error) => ProgramJournal.Write(error.Exception.ToString(), "task");
        base.OnStartup(e);
        ButtonHoverOutline.Initialize();
        MainWindow=new MainWindow();MainWindow.Show();
        _=SingleInstance.Listen(suffix,activationCancel.Token);
        NetworkRecovery.StartGuard();
        if(string.IsNullOrWhiteSpace(isolatedFolder))
        {
            try{if(BuildEdition.RestoreStartupRegistration)StartupRegistration.Apply(new Store().Settings.WindowsStartup,Environment.ProcessPath!);}catch(Exception ex){ProgramJournal.Write(ex.Message,"startup");}
            if(string.Equals(AppContext.BaseDirectory.TrimEnd(System.IO.Path.DirectorySeparatorChar),System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Tunnelito"),StringComparison.OrdinalIgnoreCase))
            {
                var cleanup=new System.Diagnostics.ProcessStartInfo("powershell.exe"){UseShellExecute=false,CreateNoWindow=true};
                foreach(string arg in new[]{"-NoProfile","-ExecutionPolicy","Bypass","-File",System.IO.Path.Combine(AppContext.BaseDirectory,"Migrate-LegacyInstall.ps1")})cleanup.ArgumentList.Add(arg);
                System.Diagnostics.Process.Start(cleanup)?.Dispose();
            }
        }
    }
    async Task RunMullvadWorker() { Shutdown(await Task.Run(MullvadLabSession.Worker)); }
    async Task GuardAndExit(string[] args){await NetworkRecovery.Guard(args);Shutdown();}
    protected override void OnExit(ExitEventArgs e) { activationCancel.Cancel();if(!overlayHost)ProgramJournal.Write("Приложение закрыто.", "lifecycle"); instance?.Dispose(); base.OnExit(e); }
}

