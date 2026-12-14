using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Collections.ObjectModel;
using System.Windows.Data;

namespace Tunnelito;

public partial class Workspace
{
    readonly ConnectionMonitor connectionMonitor = new();
    readonly DispatcherTimer connectionTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly CancellationTokenSource connectionCancel = new();
    bool readingConnections;
    System.Diagnostics.Process? snapshotProcess;
    string? snapshotProfile;
    bool SnapshotCurrent => ReferenceEquals(snapshotProcess,session.Proxy)
        && (snapshotProfile == null || snapshotProfile == (session.ProxyRunning ? session.ActiveProfile : selected)?.Id)
        && (snapshotProcess == null || session.ProxyRunning);

    void ConnectionSessionChanged()
    {
        if (closing || session.Busy) return;
        if (!SnapshotCurrent)
        {
            connectionRows = new();
            FilterConnections();
            if (session.ProxyRunning) _ = ReadConnections();
        }
    }
    List<ConnectionRow> connectionRows = new();
    readonly ConnectionCollection displayedConnections = new();
    bool reconnectingSelected;
    void ReconnectSelectionChanged(object sender,System.Windows.Controls.SelectionChangedEventArgs e)=>ReconnectConnectionsButton.IsEnabled=ConnectionsTable.SelectedItems.Count>0&&ModernCanReconnectConnections&&!reconnectingSelected;
    async void ReconnectSelectedClick(object sender,RoutedEventArgs e)
    {
        if(reconnectingSelected)return;
        var ids=ConnectionsTable.SelectedItems.OfType<ConnectionRow>().Select(r=>r.Id).ToArray();if(ids.Length==0)return;
        reconnectingSelected=true;ReconnectConnectionsButton.IsEnabled=false;
        try{int count=await ModernReconnectConnections(ids);ConnectionsStatus.Text=$"Закрыто соединений: {count}. VPN продолжает работать; приложения могут подключиться заново по действующим правилам.";}
        catch(Exception ex){ConnectionsStatus.Text="Не удалось закрыть выбранные соединения: "+ProgramJournal.Clean(ex.Message);}
        finally{reconnectingSelected=false;ReconnectSelectionChanged(sender,null!);}
    }
    public bool ModernCanReconnectConnections=>session.ProxyRunning&&session.ActiveProfile?.Core is "sing-box" or "mihomo"&&!session.Busy;
    public async Task<int> ModernReconnectConnections(IEnumerable<string> selectedIds)
    {
        if(!ModernCanReconnectConnections)throw new InvalidOperationException("Закрытие выбранных соединений доступно для работающего sing-box или mihomo. Xray сообщает только историю маршрутов.");
        string profileId=session.ActiveProfile!.Id,core=session.ActiveProfile.Core;
        string config=File.ReadAllText(Path.Combine(store.Folder,profileId+(core=="mihomo"?".runtime.yaml":".runtime.json")));
        if(core=="mihomo")config=MihomoConnections.MonitorConfig(config);
        var ids=selectedIds.Distinct(StringComparer.Ordinal).Where(id=>connectionRows.Any(r=>r.Id==id)).ToArray();int closed=0;
        foreach(string id in ids)
        {
            if(!ModernCanReconnectConnections||session.ActiveProfile?.Id!=profileId)throw new InvalidOperationException("Подключение изменилось. Повтори выбор соединений.");
            if(await connectionMonitor.Close(config,id,connectionCancel.Token))closed++;
        }
        await ReadConnections();return closed;
    }
    void InitializeConnections()
    {
        ConnectionsTable.ItemsSource = displayedConnections;
        connectionTimer.Tick += async (_, _) => await ReadConnections();
        session.Changed += () => Dispatcher.BeginInvoke(ConnectionSessionChanged);
        connectionTimer.Start();
        ConnectionSessionChanged();
    }
    async Task ReadConnections()
    {
        if (readingConnections || closing || PauseConnections.IsChecked == true) return;
        var process=session.Proxy;
        bool own = session.ProxyRunning && session.ActiveProfile?.Core is "sing-box" or "Xray" or "mihomo";
        if (!own && !ConnectionTab.IsSelected && !ModernConnectionsVisible) return;
        var profileId=(own ? session.ActiveProfile : selected)?.Id;
        bool StillCurrent() => !closing && ReferenceEquals(process,session.Proxy)
            && own == session.ProxyRunning && profileId == (own ? session.ActiveProfile : selected)?.Id;
        readingConnections = true;
        try
        {
            string config;
            var core=own ? session.ActiveProfile!.Core : selected?.Core ?? "";
            ConnectionsHeading.Text=core=="Xray" ? "Последние маршруты Xray" : "Текущие соединения";
            if (own) config = await File.ReadAllTextAsync(Path.Combine(store.Folder, profileId + (core=="mihomo" ? ".runtime.yaml" : ".runtime.json")),connectionCancel.Token);
            else
            {
                if (selected?.Core is not ("sing-box" or "mihomo")) throw new InvalidOperationException("Для маршрутов Xray запусти профиль в Tunnelito. Для sing-box / mihomo нужен доступный локальный API.");
                config = selected.Managed ? JsonTools.Build(selected) : selected.Config;
            }
            if (!StillCurrent()) return;
            var zapret=session.ZapretRunning;
            var arguments=own ? session.ActiveZapretArguments : Array.Empty<string>();
            var rows = await Task.Run(async () => core=="Xray"
                ? session.XrayConnections.Read(config,zapret,arguments)
                : await connectionMonitor.Read(core=="mihomo" ? MihomoConnections.MonitorConfig(config) : config,
                    own ? zapret : null, arguments, connectionCancel.Token), connectionCancel.Token);
            if (!StillCurrent() || PauseConnections.IsChecked == true) return;
            if(core=="mihomo") rows=rows.Select(r=>r with { CanEdit=false }).ToList();
            if(own&&core=="sing-box"&&session.HttpsInspector is {} inspector)rows=inspector.Owners.Project(rows);
            snapshotProcess=process;
            snapshotProfile=profileId;
            connectionRows = rows;
            if (!ConnectionTab.IsSelected) return;
            FilterConnections();
            var direct = rows.Count(r => r.Route == "Напрямую"); var proxy = rows.Count(r => r.Route == "Через VPN / прокси");
            ConnectionsStatus.Text = $"{DateTime.Now:HH:mm:ss} · Показано: {rows.Count}; напрямую: {direct}; VPN / прокси: {proxy}. " + (own ? "Источник: Tunnelito / "+core+". " : "Источник: локальный API выбранного профиля; принадлежность процесса Tunnelito не подтверждена. ") + (core=="Xray" ? "История за 3 минуты: закрытие соединений, процесс и байты ядро не сообщает." : "Текущие соединения ядра.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!StillCurrent()) return; connectionRows=new(); if (!ConnectionTab.IsSelected) return; FilterConnections(); ConnectionsStatus.Text = "Нет текущих данных: " + ProgramJournal.Clean(ex.Message); }
        finally { readingConnections = false; }
    }
    void FilterConnections()
    {
        if (ConnectionsTable == null) return;
        var filter = ConnectionFilter.Text.Trim();
        var selectedIds = ConnectionsTable.SelectedItems.OfType<ConnectionRow>().Select(r=>r.Id).ToHashSet(StringComparer.Ordinal);
        displayedConnections.Replace(connectionRows.Where(r => filter.Length == 0 || (r.Application + " " + r.Destination + " " + r.Route + " " + r.Rule).Contains(filter, StringComparison.OrdinalIgnoreCase)));
        foreach(var row in displayedConnections.Where(r=>selectedIds.Contains(r.Id)))ConnectionsTable.SelectedItems.Add(row);
    }
    void ConnectionFilterChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => FilterConnections();
}
