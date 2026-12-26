using System.Windows;

namespace Tunnelito;

public partial class Workspace
{
    bool subscriptionBusy;
    void OpenSubscriptions(object sender, RoutedEventArgs e) => Safe(() => ImportSubscription(""));
    async Task ImportSubscription(string value)
    {
        if (subscriptionBusy || automationBusy || session.Busy || HasChanges()) throw new InvalidOperationException("Сохрани изменения профиля и дождись текущей операции.");
        var dialog = new SubscriptionWindow(store.Settings.Subscriptions, value, CurrentSubscriptionGroup) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;
        if(dialog.ProfilePreview is {} profilePreview){AcceptProfilePreview(profilePreview,dialog.InputGroup);return;}
        if(dialog.Source==null)return;
        var source = dialog.Source;
        subscriptionBusy = true;
        try
        {
            store.Save();
            ActionMessage.Text = "Загружаю подписку…";
            var download = await Subscriptions.Download(source, Subscriptions.InstallationId(store.Folder), connectionCancel.Token);
            if (closing) return;
            if (source.Group.Length == 0) source.Group = download.Title.Length > 0 ? download.Title : "Подписка " + Subscriptions.Address(source.Url).IdnHost;
            if (source.Group is "Все профили" or "Без группы") source.Group = "Подписка " + source.Group;
            var preview = new BatchImportWindow(download.Batch) { Owner = Window.GetWindow(this), Title = "Предпросмотр подписки" };
            if (preview.ShowDialog() != true) { ActionMessage.Text = "Импорт подписки отменён."; return; }
            if (HasChanges()) throw new InvalidOperationException("Сохрани изменения профиля перед импортом подписки.");
            var result = Subscriptions.Apply(store, source, preview.Chosen);
            loading = true; RefreshProfiles();
            ProfileList.SelectedItem = store.Profiles.FirstOrDefault(p => p.Id == selected?.Id) ?? store.Profiles.FirstOrDefault(p => p.SubscriptionId == source.Id);
            loading = false;
            if (ProfileList.SelectedItem is Profile current) { selected = current; DisplayProfile(); }
            ActionMessage.Text = $"Подписка обновлена. Добавлено: {result.Added}; обновлено: {result.Updated}; пропущено: {download.Batch.Warnings.Count}. Работающее подключение не менялось.";
            Write($"Подписка обновлена: добавлено {result.Added}, обновлено {result.Updated}.");
            ActionMessage.Text="Подписка сохранена. Проверяю HTTPS через её серверы…";
            await ServerPicker.MeasureProfiles(store,store.Profiles.Where(p=>p.SubscriptionId==source.Id),score=>Dispatcher.Invoke(()=>
            {
                ActionMessage.Text=score.Profile.Name+": "+score.Result;ConnectionSnapshotsChanged?.Invoke();
            }),connectionCancel.Token);
            ActionMessage.Text="Подписка сохранена, проверка серверов завершена.";
        }
        finally { subscriptionBusy = false; }
    }
    void AcceptProfilePreview(ImportResult result,string group)
    {
        var preview=new ImportWindow(result){Owner=Window.GetWindow(this)};
        if(preview.ShowDialog()!=true||!CanSwitch())return;
        result.Profile.SubscriptionGroup=group;AddProfile(result.Profile);Tabs.SelectedIndex=0;Write("Импортирован профиль: "+result.Profile.Name);
    }
}
