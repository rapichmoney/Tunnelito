using System.Windows;
using System.Windows.Threading;

namespace Tunnelito;

public partial class Workspace
{
    static readonly TimeSpan SubscriptionRefreshInterval = TimeSpan.FromDays(1);
    readonly DispatcherTimer subscriptionRefreshTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    readonly Dictionary<string, DateTimeOffset> lastSubscriptionAttempt = new();

    internal bool AutoRefreshSubscriptions => store.Settings.AutoRefreshSubscriptions;

    void InitializeSubscriptionRefresh()
    {
        AutoRefreshSubscriptionToggle.IsChecked = AutoRefreshSubscriptions;
        if (Environment.GetEnvironmentVariable("TUNNELITO_DATA_DIR") != null &&
            Environment.GetEnvironmentVariable("TUNNELITO_TEST_SUBSCRIPTION_REFRESH") != "1") return;
        subscriptionRefreshTimer.Tick += (_, _) => Safe(RefreshDueSubscriptions);
        subscriptionRefreshTimer.Start();
    }

    internal void ToggleSubscriptionRefresh(object sender, RoutedEventArgs e)
    {
        store.Settings.AutoRefreshSubscriptions = !AutoRefreshSubscriptions;
        AutoRefreshSubscriptionToggle.IsChecked = AutoRefreshSubscriptions;
        store.Save();
        if (AutoRefreshSubscriptions && subscriptionRefreshTimer.IsEnabled) Safe(RefreshDueSubscriptions);
    }

    async Task RefreshDueSubscriptions()
    {
        if (!AutoRefreshSubscriptions || subscriptionBusy || ModernBusy || HasChanges()) return;
        subscriptionBusy = true;
        try
        {
            foreach (var source in store.Settings.Subscriptions.ToArray())
            {
                if (!AutoRefreshSubscriptions || ModernBusy || HasChanges()) break;
                var now = DateTimeOffset.UtcNow;
                if (now - source.UpdatedAt < SubscriptionRefreshInterval ||
                    now - lastSubscriptionAttempt.GetValueOrDefault(source.Id) < TimeSpan.FromHours(1)) continue;
                lastSubscriptionAttempt[source.Id] = now;
                try
                {
                    var download = await Subscriptions.Download(source, Subscriptions.InstallationId(store.Folder), connectionCancel.Token);
                    if (!AutoRefreshSubscriptions || ModernBusy || HasChanges()) break;
                    if (!store.Settings.Subscriptions.Contains(source)) continue;
                    var selectedId = selected?.Id;
                    var result = Subscriptions.Apply(store, source, download.Batch.Profiles);
                    if (result.Added + result.Updated > 0)
                    {
                        loading = true;
                        try
                        {
                            RefreshProfiles();
                            ProfileList.SelectedItem = store.Profiles.FirstOrDefault(p => p.Id == selectedId)
                                ?? store.Profiles.FirstOrDefault(p => p.SubscriptionId == source.Id);
                        }
                        finally { loading = false; }
                        if (ProfileList.SelectedItem is Profile current)
                        {
                            selected = current;
                            DisplayProfile();
                        }
                    }
                    Write($"Подписка «{source.Group}» обновлена автоматически. Серверов в новом списке: {result.Added + result.Updated}.");
                }
                catch (OperationCanceledException) when (connectionCancel.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    Write($"Не удалось обновить подписку «{source.Group}». Ошибка: {ex.GetType().Name}. Следующая попытка через час.");
                }
            }
        }
        finally { subscriptionBusy = false; }
    }
}
