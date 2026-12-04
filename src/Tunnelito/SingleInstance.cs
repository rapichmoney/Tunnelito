using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Windows;

namespace Tunnelito;
public static class SingleInstance
{
    static string Name(string suffix)=>"Tunnelito.Activate."+WindowsIdentity.GetCurrent().User!.Value+suffix;
    public static bool Activate(string suffix,int timeout=200)
    {
        try{using var pipe=new NamedPipeClientStream(".",Name(suffix),PipeDirection.Out);pipe.Connect(timeout);using var writer=new StreamWriter(pipe);writer.WriteLine("SHOW");return true;}
        catch(Exception ex)when(ex is IOException or TimeoutException or UnauthorizedAccessException){return false;}
    }
    public static async Task Listen(string suffix,CancellationToken cancel)
    {
        try
        {
            while(!cancel.IsCancellationRequested)
            {
                await using var pipe=new NamedPipeServerStream(Name(suffix),PipeDirection.In,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(cancel);
                using var reader=new StreamReader(pipe);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);timeout.CancelAfter(2000);
                if(await reader.ReadLineAsync(timeout.Token)=="SHOW")await Application.Current.Dispatcher.InvokeAsync(()=>
                {
                    if(Application.Current.MainWindow is MainWindow modern)modern.ActivateExisting();
                    else if(Application.Current.MainWindow is Window window){window.Show();window.WindowState=WindowState.Normal;window.Activate();}
                });
            }
        }
        catch(OperationCanceledException){}
        catch(IOException ex){ProgramJournal.Write(ex.Message,"activation");}
    }
}
