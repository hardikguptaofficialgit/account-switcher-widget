using ChatGPTSwitcher.Core.Accounts;
using ChatGPTSwitcher.Core.Config;
using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.Profiles;
using ChatGPTSwitcher.Core.Tests.TestDoubles;

namespace ChatGPTSwitcher.Core.Tests;

public sealed class AccountServiceTests : IDisposable
{
    private readonly TempTestSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public void Add_GeneratesUniqueSlugAndPersistsPerApp()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var profileStore = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            credentialStore: _sandbox.CredentialStore);
        var service = new AccountService(configStore, profileStore);

        var id1 = service.Add(AppKind.Antigravity, "Work Gemini!", "work@example.com");
        var id2 = service.Add(AppKind.Antigravity, "Work Gemini!", "work2@example.com");
        var id3 = service.Add(AppKind.Classic, "Work Gemini!", "classic@example.com");

        Assert.Equal("work-gemini", id1);
        Assert.Equal("work-gemini-2", id2);
        Assert.Equal("work-gemini", id3);

        var reloaded = new ConfigStore(_sandbox.ConfigRootDir).Load();
        Assert.Contains(reloaded.AccountsByApp[AppKind.Antigravity],
            a => a.Id == "work-gemini" && a.Name == "Work Gemini!" && a.Email == "work@example.com");
        Assert.Contains(reloaded.AccountsByApp[AppKind.Antigravity],
            a => a.Id == "work-gemini-2" && a.Name == "Work Gemini!" && a.Email == "work2@example.com");
        Assert.Contains(reloaded.AccountsByApp[AppKind.Classic],
            a => a.Id == "work-gemini" && a.Name == "Work Gemini!" && a.Email == "classic@example.com");
        Assert.DoesNotContain(reloaded.AccountsByApp[AppKind.CodexApp],
            a => a.Id == "work-gemini");
    }

    [Fact]
    public void Edit_UpdatesNameAndEmailPreservingIdAndPersists()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var profileStore = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            credentialStore: _sandbox.CredentialStore);
        var service = new AccountService(configStore, profileStore);

        service.Edit(AppKind.Antigravity, "primary", "Primary Updated", "primary@example.com");

        var reloaded = new ConfigStore(_sandbox.ConfigRootDir).Load();
        var updated = Assert.Single(reloaded.AccountsByApp[AppKind.Antigravity], a => a.Id == "primary");
        Assert.Equal("Primary Updated", updated.Name);
        Assert.Equal("primary@example.com", updated.Email);
    }

    [Fact]
    public void Remove_WhenAccountIsActive_ThrowsAndKeepsAccountAndSnapshot()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var config = configStore.Load();
        config.ActiveAccount[AppKind.Antigravity] = "primary";
        configStore.Save(config);

        var profileStore = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            credentialStore: _sandbox.CredentialStore);
        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, "state.json", "main");
        profileStore.SaveSnapshot(AppKind.Antigravity, "primary");

        var service = new AccountService(configStore, profileStore);

        var ex = Assert.Throws<InvalidOperationException>(() => service.Remove(AppKind.Antigravity, "primary"));
        Assert.Contains("active", ex.Message, StringComparison.OrdinalIgnoreCase);

        var reloaded = new ConfigStore(_sandbox.ConfigRootDir).Load();
        Assert.Contains(reloaded.AccountsByApp[AppKind.Antigravity], a => a.Id == "primary");
        Assert.True(profileStore.HasSnapshot(AppKind.Antigravity, "primary"));
    }

    [Fact]
    public void Remove_WhenInactive_RemovesFromConfigAndMovesSnapshotToRemovedFolder()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var config = configStore.Load();
        config.ActiveAccount[AppKind.Antigravity] = "primary";
        configStore.Save(config);

        var profileStore = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            credentialStore: _sandbox.CredentialStore);
        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, "Preferences", "secondary-prefs");
        profileStore.SaveSnapshot(AppKind.Antigravity, "secondary");

        var service = new AccountService(configStore, profileStore);
        service.Remove(AppKind.Antigravity, "secondary");

        var reloaded = new ConfigStore(_sandbox.ConfigRootDir).Load();
        Assert.DoesNotContain(reloaded.AccountsByApp[AppKind.Antigravity], a => a.Id == "secondary");
        Assert.False(Directory.Exists(profileStore.GetAccountDirectory(AppKind.Antigravity, "secondary")));

        var archivedDir = Path.Combine(profileStore.GetRemovedAccountsDirectory(AppKind.Antigravity), "secondary");
        Assert.True(Directory.Exists(archivedDir));
        Assert.Equal("secondary-prefs", TempTestSandbox.ReadFile(Path.Combine(archivedDir, AppDefinitions.AntigravityAppSlotKey), "Preferences"));
    }

    [Fact]
    public void AddAndEdit_PersistsOptionalTagAndNote()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var profileStore = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            credentialStore: _sandbox.CredentialStore);
        var service = new AccountService(configStore, profileStore);

        var id = service.Add(AppKind.Classic, "Team Plus", "team@example.com", tag: "Plus", note: "Primary team seat");
        var added = Assert.Single(configStore.Load().GetAccounts(AppKind.Classic), a => a.Id == id);
        Assert.Equal("Plus", added.Tag);
        Assert.Equal("Primary team seat", added.Note);

        service.Edit(AppKind.Classic, id, "Team Pro", "team@example.com", tag: "   ", note: "Updated note");
        var edited = Assert.Single(configStore.Load().GetAccounts(AppKind.Classic), a => a.Id == id);
        Assert.Null(edited.Tag);
        Assert.Equal("Updated note", edited.Note);
    }

    [Fact]
    public void Cooldowns_SetFormatAutoClearExpiredAndManualClear()
    {
        var now = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var profileStore = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            credentialStore: _sandbox.CredentialStore);
        var service = new AccountService(configStore, profileStore, () => now);

        var until5h = service.SetCooldown(AppKind.Classic, "account1", TimeSpan.FromHours(5));
        var until7d = service.SetCooldown(AppKind.Antigravity, "primary", TimeSpan.FromDays(7));

        Assert.Equal("4h 12m", AccountService.FormatCooldownRemaining(until5h, now.AddMinutes(48)));
        Assert.Equal("2d 3h", AccountService.FormatCooldownRemaining(until7d, now.AddDays(4).AddHours(21)));
        Assert.Equal("<1m", AccountService.FormatCooldownRemaining(now.AddSeconds(30), now));

        Assert.False(service.ClearExpiredCooldowns());

        now = until5h.AddSeconds(1);
        Assert.True(service.ClearExpiredCooldowns());

        var reloaded = configStore.Load();
        Assert.Null(reloaded.GetAccounts(AppKind.Classic).First(a => a.Id == "account1").CooldownUntilUtc);
        Assert.NotNull(reloaded.GetAccounts(AppKind.Antigravity).First(a => a.Id == "primary").CooldownUntilUtc);

        service.ClearCooldown(AppKind.Antigravity, "primary");
        reloaded = configStore.Load();
        Assert.Null(reloaded.GetAccounts(AppKind.Antigravity).First(a => a.Id == "primary").CooldownUntilUtc);
    }
}
