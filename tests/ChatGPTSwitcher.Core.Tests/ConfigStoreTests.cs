using ChatGPTSwitcher.Core.Config;
using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.Tests.TestDoubles;

namespace ChatGPTSwitcher.Core.Tests;

public sealed class ConfigStoreTests : IDisposable
{
    private readonly TempTestSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public void Load_WhenMissing_SeedsPlaceholderAccountsAndPersistsConfig()
    {
        var store = new ConfigStore(_sandbox.ConfigRootDir);

        var config = store.Load();

        Assert.True(File.Exists(store.ConfigPath));
        Assert.False(config.LockScreenWallpaperEnabled);
        Assert.Null(config.PreviousLockScreenImagePath);
        Assert.Equal(3, config.Accounts.Count);
        Assert.Collection(
            config.Accounts,
            a => AssertAccount(a, "account1", "Account 1", string.Empty),
            a => AssertAccount(a, "account2", "Account 2", string.Empty),
            a => AssertAccount(a, "account3", "Account 3", string.Empty));
    }

    [Fact]
    public void Save_ThenLoad_PersistsAllFieldsAtomically()
    {
        var store = new ConfigStore(_sandbox.ConfigRootDir);
        var config = store.Load();

        config.WindowX = 420;
        config.WindowY = 84;
        config.Locked = true;
        config.AutoStart = true;
        config.SelectedApp = AppKind.CodexApp;
        config.CodexMode = CodexMode.SideBySide;
        config.ActiveAccount[AppKind.Classic] = "account1";
        config.ActiveAccount[AppKind.CodexApp] = "account3";

        store.Save(config);

        var reloaded = new ConfigStore(_sandbox.ConfigRootDir).Load();
        Assert.Equal(420, reloaded.WindowX);
        Assert.Equal(84, reloaded.WindowY);
        Assert.True(reloaded.Locked);
        Assert.True(reloaded.AutoStart);
        Assert.Equal(AppKind.CodexApp, reloaded.SelectedApp);
        Assert.Equal(CodexMode.SideBySide, reloaded.CodexMode);
        Assert.Equal("account1", reloaded.ActiveAccount[AppKind.Classic]);
        Assert.Equal("account3", reloaded.ActiveAccount[AppKind.CodexApp]);
        Assert.Empty(Directory.GetFiles(_sandbox.ConfigRootDir, "*.tmp.*"));
    }

    [Fact]
    public void Load_WhenJsonCorrupt_BacksUpToBadAndReseeds()
    {
        var store = new ConfigStore(_sandbox.ConfigRootDir);
        const string corruptJson = "{ not valid json !!!";
        File.WriteAllText(store.ConfigPath, corruptJson);

        var recovered = store.Load();

        var badPath = store.ConfigPath + ".bad";
        Assert.True(File.Exists(badPath));
        Assert.Equal(corruptJson, File.ReadAllText(badPath));
        Assert.Equal(3, recovered.Accounts.Count);

        var reloaded = new ConfigStore(_sandbox.ConfigRootDir).Load();
        Assert.Equal(3, reloaded.Accounts.Count);
    }

    [Fact]
    public void AppDefinitions_DefaultMetadataMatchesExpectedApps()
    {
        var defs = AppDefinitions.CreateDefault();

        var classic = defs[AppKind.Classic];
        Assert.Equal("OpenAI.ChatGPT-Desktop_2p2nqsd0c76g0!ChatGPT", classic.Aumid);
        Assert.Equal(["ChatGPT Classic"], classic.ProcessNames);
        Assert.Single(classic.LiveDirs);
        Assert.Equal("userdata", classic.LiveDirs[0].SlotKey);

        var codex = defs[AppKind.CodexApp];
        Assert.Equal("OpenAI.Codex_2p2nqsd0c76g0!App", codex.Aumid);
        Assert.Equal(["ChatGPT"], codex.ProcessNames);
        Assert.Equal(2, codex.LiveDirs.Count);
        Assert.Equal("userdata", codex.LiveDirs[0].SlotKey);
        Assert.Equal("codexhome", codex.LiveDirs[1].SlotKey);

        var antigravity = defs[AppKind.Antigravity];
        Assert.Equal("Antigravity", antigravity.DisplayName);
        Assert.Equal(["Antigravity", "Antigravity IDE"], antigravity.ProcessNames);
        Assert.Equal(["agy"], antigravity.BusyGuardProcessNames);
        Assert.EndsWith(
            Path.Combine("Programs", "antigravity", "Antigravity.exe"),
            antigravity.LaunchExePath);
        Assert.EndsWith(
            Path.Combine("Microsoft", "Windows", "Start Menu", "Programs", "Antigravity IDE", "Antigravity IDE.lnk"),
            antigravity.OptionalLaunchShortcutPath);
        Assert.Equal(2, antigravity.LiveDirs.Count);
        Assert.Equal("app", antigravity.LiveDirs[0].SlotKey);
        Assert.Equal("ide", antigravity.LiveDirs[1].SlotKey);
        Assert.Equal(12, antigravity.LiveDirs[0].ExcludedDirectoryNames!.Count);
        Assert.Single(antigravity.LiveFileSets);
        Assert.Equal("gemini", antigravity.LiveFileSets[0].SlotKey);
        Assert.Equal(["google_accounts.json", "oauth_creds.json", "state.json"], antigravity.LiveFileSets[0].FileNames);
        Assert.NotNull(antigravity.Credential);
        Assert.Equal("cred", antigravity.Credential!.SlotKey);
        Assert.Equal("gemini:antigravity-unified", antigravity.Credential.TargetName);
    }

    [Fact]
    public void Load_WhenMissing_SeedsAccountsByAppIncludingAntigravity()
    {
        var store = new ConfigStore(_sandbox.ConfigRootDir);

        var config = store.Load();

        Assert.Equal(3, config.AccountsByApp.Count);
        Assert.Equal(3, config.AccountsByApp[AppKind.Classic].Count);
        Assert.Equal(3, config.AccountsByApp[AppKind.CodexApp].Count);
        Assert.Collection(
            config.AccountsByApp[AppKind.Antigravity],
            a => AssertAccount(a, "primary", "Primary", string.Empty),
            a => AssertAccount(a, "secondary", "Secondary", string.Empty));
    }

    [Fact]
    public void Load_WhenLegacyFlatAccountsPresent_MigratesToClassicAndCodexAppAndSeedsAntigravity()
    {
        var store = new ConfigStore(_sandbox.ConfigRootDir);
        const string legacyJson = """
            {
              "selectedApp": "CodexApp",
              "accounts": [
                { "id": "custom1", "name": "Custom One", "email": "one@example.com" },
                { "id": "custom2", "name": "Custom Two", "email": "two@example.com" }
              ],
              "activeAccount": {
                "Classic": "custom1"
              }
            }
            """;
        File.WriteAllText(store.ConfigPath, legacyJson);

        var migrated = store.Load();

        Assert.Collection(
            migrated.AccountsByApp[AppKind.Classic],
            a => AssertAccount(a, "custom1", "Custom One", "one@example.com"),
            a => AssertAccount(a, "custom2", "Custom Two", "two@example.com"));
        Assert.Collection(
            migrated.AccountsByApp[AppKind.CodexApp],
            a => AssertAccount(a, "custom1", "Custom One", "one@example.com"),
            a => AssertAccount(a, "custom2", "Custom Two", "two@example.com"));
        Assert.NotSame(migrated.AccountsByApp[AppKind.Classic], migrated.AccountsByApp[AppKind.CodexApp]);
        Assert.NotSame(migrated.AccountsByApp[AppKind.Classic][0], migrated.AccountsByApp[AppKind.CodexApp][0]);
        Assert.Equal(2, migrated.AccountsByApp[AppKind.Antigravity].Count);
        Assert.Equal("custom1", migrated.ActiveAccount[AppKind.Classic]);

        // Persisted JSON uses accountsByApp and drops legacy accounts key.
        var savedJson = File.ReadAllText(store.ConfigPath);
        Assert.Contains("\"accountsByApp\"", savedJson);
        Assert.DoesNotContain("\"accounts\":", savedJson);

        var reloaded = new ConfigStore(_sandbox.ConfigRootDir).Load();
        Assert.Equal(2, reloaded.AccountsByApp[AppKind.Classic].Count);
        Assert.Equal(2, reloaded.AccountsByApp[AppKind.CodexApp].Count);
        Assert.Equal(2, reloaded.AccountsByApp[AppKind.Antigravity].Count);
    }

    [Fact]
    public void Load_M2ConfigWithoutM3Fields_PreservesAccountsNamesActiveAndPosition()
    {
        var store = new ConfigStore(_sandbox.ConfigRootDir);
        const string m2Json = """
            {
              "windowX": 912.5,
              "windowY": 144.0,
              "locked": true,
              "autoStart": false,
              "selectedApp": "Antigravity",
              "codexMode": "FolderSwap",
              "accountsByApp": {
                "Classic": [
                  { "id": "acc1", "name": "Alpha", "email": "alice@example.com" }
                ],
                "CodexApp": [
                  { "id": "acc1", "name": "Alpha One", "email": "alice@example.com" }
                ],
                "Antigravity": [
                  { "id": "primary", "name": "Primary", "email": "alice@example.com" }
                ]
              },
              "activeAccount": {
                "Classic": "acc1",
                "Antigravity": "primary"
              }
            }
            """;
        File.WriteAllText(store.ConfigPath, m2Json);

        var loaded = store.Load();

        Assert.Equal(912.5, loaded.WindowX);
        Assert.Equal(144.0, loaded.WindowY);
        Assert.True(loaded.Locked);
        Assert.False(loaded.CompactMode);
        Assert.False(loaded.LockScreenWallpaperEnabled);
        Assert.Null(loaded.PreviousLockScreenImagePath);
        Assert.Equal(AppKind.Antigravity, loaded.SelectedApp);
        Assert.Equal("acc1", loaded.ActiveAccount[AppKind.Classic]);
        Assert.Equal("primary", loaded.ActiveAccount[AppKind.Antigravity]);

        var classicAcc = Assert.Single(loaded.AccountsByApp[AppKind.Classic]);
        Assert.Equal("Alpha", classicAcc.Name);
        Assert.Null(classicAcc.Tag);
        Assert.Null(classicAcc.Note);
        Assert.Null(classicAcc.CooldownUntilUtc);
    }

    private static void AssertAccount(AccountEntry entry, string id, string name, string email)
    {
        Assert.Equal(id, entry.Id);
        Assert.Equal(name, entry.Name);
        Assert.Equal(email, entry.Email);
    }
}
