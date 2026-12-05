using System.Collections.ObjectModel;
using System.Windows;

namespace Tunnelito;

public partial class Workspace
{
    bool pingBusy;
    CancellationTokenSource? pingCancellation;
    readonly ObservableCollection<ServerLatency> serverLatencies=new();
    void CancelServerPing(object sender,RoutedEventArgs e) => pingCancellation?.Cancel();
    void CheckServerLatency(object sender,RoutedEventArgs e) => Safe(async ()=>
    {
        if(pingBusy) return;
        var profiles=store.Profiles.Where(p=>p.Core!="zapret" && (SubscriptionGroupFilter.SelectedIndex==0 || p.SubscriptionGroup==CurrentSubscriptionGroup)).ToArray();
        pingBusy=true; StartServerPing.IsEnabled=false; StopServerPing.IsEnabled=true;
        pingCancellation=CancellationTokenSource.CreateLinkedTokenSource(connectionCancel.Token);
        serverLatencies.Clear(); ServerPingsTable.ItemsSource=serverLatencies;
        ServerPingsStatus.Text="Проверка HTTPS через каждый сервер…";
        try
        {
            await ServerPicker.MeasureProfiles(store,profiles,score=>Dispatcher.Invoke(()=>{var row=new ServerLatency(score.Profile.Name,score.Profile.Core,"HTTPS",score.Result,score.Milliseconds){ProfileId=score.Profile.Id};int index=0;while(index<serverLatencies.Count&&(serverLatencies[index].Milliseconds??long.MaxValue)<=(row.Milliseconds??long.MaxValue))index++;serverLatencies.Insert(index,row);ServerPingsStatus.Text="Получено результатов: "+serverLatencies.Count;}),pingCancellation.Token);
            ServerPingsStatus.Text="Проверено адресов: "+serverLatencies.Count+". HTTPS проверен через отдельные процессы ядер.";
        }
        catch(OperationCanceledException) { ServerPingsStatus.Text="Проверка отменена. Получено результатов: "+serverLatencies.Count; }
        finally { pingCancellation.Dispose(); pingCancellation=null; pingBusy=false; StartServerPing.IsEnabled=true; StopServerPing.IsEnabled=false; }
    });
}
