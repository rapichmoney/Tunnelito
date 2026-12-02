using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace Tunnelito;

public partial class Workspace
{
    void ConnectionAppClick(object sender, RoutedEventArgs e) => EditConnectionRoute(sender, true);
    void ConnectionHostClick(object sender, RoutedEventArgs e) => EditConnectionRoute(sender, false);
    void EditConnectionRoute(object sender, bool application) => Safe(async () =>
    {
        if (sender is not FrameworkElement element || element.DataContext is not ConnectionRow row) return;
        if (session.Busy || automationBusy || installingUpdate || HasChanges()) throw new InvalidOperationException("Сохрани изменения профиля и дождись завершения текущей операции.");
        var profileId = session.ProxyRunning ? session.ActiveProfile?.Id : selected?.Id;
        var profile = store.Profiles.FirstOrDefault(p => p.Id == profileId && p.Core is "sing-box" or "Xray") ?? throw new InvalidOperationException("Выбери профиль sing-box или Xray.");
        string kind, value;
        if (application)
        {
            if (profile.Core == "Xray") throw new InvalidOperationException("Xray не сообщает приложение. Нажми на адрес соединения.");
            kind = row.ProcessPath.Length > 0 ? "process_path" : "process_name";
            value = row.ProcessPath.Length > 0 ? row.ProcessPath : row.Application;
        }
        else
        {
            value = row.Host.Length > 0 ? row.Host : row.Address;
            if (IPAddress.TryParse(value, out var address)) { kind = "ip_cidr"; value = address + (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? "/32" : "/128"); }
            else kind = "domain";
        }
        QuickRouting.Validate(new(kind, value, "@direct", true));
        var outbounds = JsonTools.Object(profile.Config)["outbounds"] as JsonArray ?? new JsonArray();
        var tags = outbounds.Where(o => JsonTools.Text(o?[profile.Core == "Xray" ? "protocol" : "type"]) is not ("direct" or "block" or "freedom" or "blackhole" or "dns") && JsonTools.Text(o?["tag"]).Length > 0).Select(o => JsonTools.Text(o?["tag"])).Distinct().ToArray();
        var dialogProfile=SharedRouting.Copy(profile);dialogProfile.QuickRoutes=SharedRouting.ForProfile(profile,store.Settings).ToList();
        var dialog = new ConnectionRouteWindow(dialogProfile, kind, value, tags, session.ProxyRunning && session.ActiveProfile?.Id == profile.Id) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;
        var routes=SharedRouting.Rules(profile,store.Settings).ToList();
        routes.RemoveAll(r=>r.Value==value&&(r.Kind==kind||kind=="domain"&&r.Kind=="domain_suffix"));
        if(!dialog.Remove&&dialog.Rule!=null)routes.Insert(0,dialog.Rule);
        if(selected?.Id!=profile.Id&&!ModernSelect(profile))return;
        ModernSaveRoutes(routes);
        var copy=store.Profiles.Single(p=>p.Id==profile.Id);
        ConnectionActionStatus.Text = dialog.Remove ? "Быстрое правило удалено. Применится при следующем подключении." : "Быстрое правило сохранено. Применится при следующем подключении.";
        if (dialog.Rule?.Zapret == true && !session.ZapretRunning) ConnectionActionStatus.Text = "Правило zapret сохранено. Включи VPN и zapret; до этого действует исходный маршрут.";
        if (dialog.ApplyNow) { await session.Reconfigure(copy); ConnectionActionStatus.Text = dialog.Rule?.Zapret == true && !session.ZapretRunning ? "Правило сохранено. Для его применения включи zapret; пока действует исходный маршрут VPN." : "Правило применено. Уже открытые соединения были закрыты при переподключении."; }
    });
}
