using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tunnelito;

var sandbox = Directory.CreateTempSubdirectory("Tunnelito-MigrationChecks-");
var previous = Environment.GetEnvironmentVariable("TUNNELITO_DATA_DIR");
int passed = 0;
try
{
    Environment.SetEnvironmentVariable("TUNNELITO_DATA_DIR", sandbox.FullName);
    Run("legacy", CheckLegacy);
    Run("merge", CheckMerge);
    Run("damaged", CheckDamaged);
    Run("mixed-rules", CheckMixedRoutes);
    Run("reverse", CheckReverseMerge);
    Console.WriteLine($"COMPLETE {passed} migration checks");
}
finally
{
    Environment.SetEnvironmentVariable("TUNNELITO_DATA_DIR", previous);
    sandbox.Delete(recursive: true);
}

void Run(string name, Action<string, string, string> test)
{
    var root = sandbox.CreateSubdirectory(name).FullName;
    test(root, Path.Combine(root, LegacyCompatibility.Name), Path.Combine(root, "Tunnelito"));
}

void Check(bool ok, string description)
{
    if (!ok) throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
    passed++;
}

static Store Upgrade(string target)
{
    var store = new Store(target);
    SharedRouting.Migrate(store);
    SharedConnection.Migrate(store);
    store.Save();
    return new Store(target);
}

static string Read(string directory, string file) => File.ReadAllText(Path.Combine(directory, file));

void CheckLegacy(string root, string old, string target)
{
    var source = new SubscriptionSource { Group = "Вторая группа", Url = "https://example.invalid/test", SendDeviceId = false };
    var vpn = new Profile
    {
        Name = "Мой VPN",
        Config = """{"inbounds":[{"type":"tun","auto_route":true},{"type":"mixed","listen_port":37418,"set_system_proxy":true}],"outbounds":[{"type":"vless","tag":"main","server":"example.invalid"}]}""",
        QuickRoutes = [new("domain", "news.invalid", "main"), new("process_name", "demo.exe", "direct", Direct: true)]
    };
    var other = new Profile
    {
        Name = "Другая страна", Core = "Xray", SubscriptionId = source.Id, SubscriptionGroup = source.Group,
        Config = """{"outbounds":[{"protocol":"vless","tag":"secondary"}]}""",
        QuickRoutes = [new("domain", "NEWS.invalid", "direct", Direct: true), new("domain_suffix", "shop.invalid", "@zapret", Zapret: true)]
    };
    var legacy = new Store(old);
    legacy.Profiles.AddRange([other, vpn]);
    var settings = legacy.Settings;
    settings.LastConnectedProfileId = other.Id;
    settings.StartupProfileId = vpn.Id;
    settings.WindowsStartup = settings.KillSwitchEnabled = true;
    settings.Subscriptions.Add(source);
    settings.SubscriptionGroups.Add(source.Group);
    legacy.Save();
    string device = Subscriptions.InstallationId(old);
    string original = Read(old, "profiles.json");
    Check(UserData.Migrate(root) && !Directory.Exists(old), "Legacy directory migrated");
    var store = Upgrade(target);
    var backup = JsonTools.Object(Read(target, "migration-complete.json"))["Backup"]!.GetValue<string>();
    Check(Read(backup, "profiles.json") == original, "Backup preserves original profiles");
    Check(store.Profiles.Select(p => p.Id).SequenceEqual(new[] {other.Id, vpn.Id}) &&
        JsonNode.DeepEquals(JsonNode.Parse(store.Profiles[1].Config), JsonNode.Parse(vpn.Config)) &&
        JsonNode.DeepEquals(JsonNode.Parse(store.Profiles[0].Config), JsonNode.Parse(other.Config)), "Profile IDs, order and configuration retained");
    var migrated = store.Settings;
    Check(migrated.Connection == new ConnectionSettings(true, true, 37418), "Primary profile supplies TUN, system proxy and port");
    Check(migrated.LastConnectedProfileId == other.Id && migrated.WindowsStartup && migrated.StartupProfileId == vpn.Id &&
        migrated.KillSwitchEnabled, "Selected server, startup and kill switch retained");
    var subscription = migrated.Subscriptions.Single();
    Check(subscription.Id == store.Profiles[0].SubscriptionId && subscription.Url == source.Url && !subscription.SendDeviceId &&
        subscription.Group == store.Profiles[0].SubscriptionGroup && migrated.SubscriptionGroups.Single() == source.Group &&
        Subscriptions.InstallationId(target) == device, "Subscription, group, device ID and device preference retained");
    var routes = migrated.SharedQuickRoutes!;
    Check(routes.Count == 3 && routes[0].Outbound == "@proxy" && routes[1].Direct && routes[2].Zapret,
        "Primary route wins case-insensitive conflict and all three destinations survive");
    var xray = SharedRouting.ForProfile(store.Profiles[0], migrated);
    Check(xray.Count == 2 && xray[0].Outbound == "secondary" && xray[1].Zapret &&
        SharedRouting.ForProfile(store.Profiles[1], migrated).Count == 3, "Xray mapping preserves shared app rule for sing-box");
    string profiles = Read(target, "profiles.json"), preferences = Read(target, "settings.json");
    Check(!UserData.Migrate(root), "Repeated migration skipped");
    for (int i = 0; i < 3; i++) Upgrade(target);
    Check(Read(target, "profiles.json") == profiles && Read(target, "settings.json") == preferences &&
        !Directory.EnumerateFiles(target, "*.tmp").Any(), "Three save/reopen cycles preserve serialized data");
}

void CheckMerge(string root, string old, string target)
{
    var a = new Store(old);
    var b = new Store(target);
    var first = new Profile { Config = "{}" };
    var second = new Profile { Config = "{}" };
    a.Profiles.Add(first);
    b.Profiles.AddRange([first, second]);
    a.Settings.LastConnectedProfileId = first.Id;
    var source = new SubscriptionSource { Group = "A", Url = "https://example.invalid/a" };
    a.Settings.Subscriptions.Add(source);
    b.Settings.Subscriptions.AddRange([source, new() { Group = "B", Url = "https://example.invalid/b" }]);
    a.Settings.SubscriptionGroups = ["A"];
    b.Settings.SubscriptionGroups = ["A", "B"];
    a.Settings.SharedQuickRoutes = [new("domain", "first.invalid", "@proxy")];
    b.Settings.SharedQuickRoutes = [new("domain", "first.invalid", "@direct", Direct:true), new("domain", "second.invalid", "@proxy")];
    a.Save();
    b.Save();
    File.WriteAllText(Path.Combine(target, "update-resume.json"), JsonSerializer.Serialize(new { ProfileId = second.Id, Draft = new { Tun = true } }));
    UserData.Migrate(root);
    var store = Upgrade(target);
    Check(store.Profiles.Count == 2 && store.Settings.Subscriptions.Count == 2 &&
        store.Settings.SubscriptionGroups.SequenceEqual(new[]{"A","B"}), "Existing destination merged without duplicating profiles or subscriptions");
    Check(store.Settings.SharedQuickRoutes is [{ Outbound: "@proxy" }, { Value: "second.invalid" }], "Existing shared rules merge with legacy priority");
    var resume = JsonTools.Object(Read(target, "update-resume.json"));
    Check(resume["ProfileId"]!.GetValue<string>() == first.Id && resume["SelectedProfileId"]!.GetValue<string>() == first.Id &&
        resume["Draft"]!.AsObject().Count == 0, "Resume uses selected profile without another server's draft");
}

void CheckDamaged(string root, string old, string target)
{
    new Store(old).Save();
    new Store(target).Save();
    File.WriteAllText(Path.Combine(old, "profiles.json"), "[broken");
    var current = Read(target, "profiles.json");
    bool failed = false;
    try { UserData.Migrate(root); } catch (JsonException) { failed = true; }
    Check(failed && Read(old, "profiles.json") == "[broken" && Read(target, "profiles.json") == current &&
        !File.Exists(Path.Combine(target, "migration-complete.json")), "Malformed source leaves both stores untouched");
}

void CheckMixedRoutes(string root, string old, string target)
{
    var a = new Store(old);
    var b = new Store(target);
    a.Profiles.Add(new Profile { Config = "{}", QuickRoutes = [new("domain", "legacy.invalid", "direct", Direct: true)] });
    b.Settings.SharedQuickRoutes = [new("domain", "LEGACY.invalid", "@proxy"), new("domain", "new.invalid", "@proxy")];
    a.Save();
    b.Save();
    UserData.Migrate(root);
    var store = Upgrade(target);
    Check(store.Settings.SharedQuickRoutes is [{ Value: "legacy.invalid", Direct: true }, { Value: "new.invalid" }],
        "Legacy per-profile routes remain active alongside destination shared routes");
}
void CheckReverseMerge(string root, string old, string target)
{
    var a = new Store(old);
    var b = new Store(target);
    a.Profiles.Add(new Profile { Config = "{}", QuickRoutes = [new("domain", "stale.invalid", "direct", Direct: true)] });
    a.Settings.SharedQuickRoutes = [];
    b.Profiles.Add(new Profile { Config = "{}", QuickRoutes = [new("domain", "new.invalid", "custom")] });
    a.Save();
    b.Save();
    File.Delete(Path.Combine(target, "settings.json"));
    UserData.Migrate(root);
    var store = Upgrade(target);
    Check(store.Settings.SharedQuickRoutes is [{ Value: "new.invalid", Outbound: "@proxy" }],
        "Destination profile routes survive without restoring deleted source rules");
}