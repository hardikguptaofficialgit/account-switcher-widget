using System.IO;
using ChatGPTSwitcher.App.Interop;
using ChatGPTSwitcher.App.Services;
using ChatGPTSwitcher.App.ViewModels;
using ChatGPTSwitcher.Core.Accounts;
using ChatGPTSwitcher.Core.Config;
using ChatGPTSwitcher.Core.Conversations;
using ChatGPTSwitcher.Core.Credentials;
using ChatGPTSwitcher.Core.Detection;
using ChatGPTSwitcher.Core.Engine;
using ChatGPTSwitcher.Core.LockScreen;
using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.ProcessControl;
using ChatGPTSwitcher.Core.Profiles;
using ChatGPTSwitcher.Core.Usage;

namespace ChatGPTSwitcher.App.Tests;

public sealed class MainViewModelTests
{
    [Fact]
    public async Task RefreshProcessStatus_UpdatesRunningDotsAndAgyChip()
    {
        using var harness = new AppTestHarness();
        harness.Processes.RunningProcessNames.Add("ChatGPT Classic");
        harness.Processes.RunningProcessNames.Add("agy");

        var vm = harness.CreateViewModel();
        await vm.RefreshProcessStatusAsync();

        Assert.True(vm.IsClassicRunning);
        Assert.False(vm.IsCodexRunning);
        Assert.False(vm.IsAntigravityRunning);
        Assert.True(vm.IsAgyRunning);
        Assert.False(vm.ShowAgyChip);

        vm.SelectedApp = AppKind.Antigravity;
        Assert.True(vm.ShowAgyChip);
    }

    [Fact]
    public void SelectedAppAndSideBySideAndLock_PersistToConfig()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateViewModel();

        vm.SelectedApp = AppKind.CodexApp;
        vm.IsSideBySide = true;
        vm.IsLocked = true;
        vm.IsAutoStart = true;
        vm.SaveWindowPosition(220, 340);

        var reloaded = harness.ConfigStore.Load();
        Assert.Equal(AppKind.CodexApp, reloaded.SelectedApp);
        Assert.Equal(CodexMode.SideBySide, reloaded.CodexMode);
        Assert.True(reloaded.Locked);
        Assert.True(reloaded.AutoStart);
        Assert.Equal(220, reloaded.WindowX);
        Assert.Equal(340, reloaded.WindowY);
        Assert.True(harness.AutoStart.Enabled);
    }

    [Fact]
    public async Task SwitchAndSaveCurrent_FollowConfirmFlowAndUpdateCards()
    {
        using var harness = new AppTestHarness();
        harness.WriteLiveClassicFile("state.txt", "live-acc1");

        var vm = harness.CreateViewModel();
        var acc1 = vm.Accounts.First(a => a.Id == "account1");
        var acc2 = vm.Accounts.First(a => a.Id == "account2");

        Assert.False(acc1.IsSaved);
        Assert.False(acc1.CanSwitch);

        // Save snapshot when none exists -> runs immediately without overwrite prompt.
        vm.RequestSaveCurrent(acc1);
        Assert.False(vm.IsConfirmOpen);
        await WaitUntilNotBusyAsync(vm);

        acc1 = vm.Accounts.First(a => a.Id == "account1");
        Assert.True(acc1.IsSaved);
        Assert.True(acc1.CanSwitch);

        // Second save -> prompts to overwrite snapshot.
        vm.RequestSaveCurrent(acc1);
        Assert.True(vm.IsConfirmOpen);
        Assert.Contains("Overwrite", vm.ConfirmActionLabel);
        vm.CancelConfirm();
        Assert.False(vm.IsConfirmOpen);

        // Save account2 snapshot cleanly so we can switch to it.
        harness.WriteLiveClassicFile("state.txt", "live-acc2");
        await vm.ExecuteSaveSnapshotAsync(AppKind.Classic, acc2);

        acc2 = vm.Accounts.First(a => a.Id == "account2");
        vm.RequestSwitch(acc2);

        Assert.True(vm.IsConfirmOpen);
        Assert.Equal("This will close ChatGPT Classic and switch to Account 2. Continue?", vm.ConfirmMessage);

        await vm.ConfirmAcceptAsync();
        Assert.False(vm.IsConfirmOpen);
        Assert.False(vm.IsBusy);
        Assert.True(vm.HasToast);
        Assert.False(vm.ToastIsError);

        acc2 = vm.Accounts.First(a => a.Id == "account2");
        Assert.True(acc2.IsActive);
        Assert.False(acc2.CanSwitch);
        Assert.False(acc2.CanRemove);
    }

    [Fact]
    public async Task AddEditRemoveAccount_UpdatesConfigAndArchivesSnapshot()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateViewModel();

        vm.OpenAddForm();
        Assert.True(vm.IsAddFormOpen);
        vm.NewAccountName = "Sandbox User";
        vm.NewAccountEmail = "sandbox@example.com";
        vm.SubmitAddAccount();

        Assert.False(vm.IsAddFormOpen);
        var added = vm.Accounts.First(a => a.Name == "Sandbox User");
        Assert.Equal("sandbox@example.com", added.Email);

        vm.OpenEditDialog(added);
        Assert.True(vm.IsEditOpen);
        vm.EditName = "Renamed User";
        vm.EditEmail = "renamed@example.com";
        vm.SaveEdit();

        Assert.False(vm.IsEditOpen);
        var edited = vm.Accounts.First(a => a.Id == added.Id);
        Assert.Equal("Renamed User", edited.Name);

        vm.RequestRemove(edited);
        Assert.True(vm.IsConfirmOpen);
        Assert.True(vm.ConfirmIsDestructive);
        await vm.ConfirmAcceptAsync();

        Assert.DoesNotContain(vm.Accounts, a => a.Id == added.Id);
    }

    [Fact]
    public void OpenProfilesFolder_CallsFolderOpenerWithTempProfilesRoot()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateViewModel();

        vm.OpenProfilesFolder();

        Assert.Equal(harness.ProfilesRootDir, harness.FolderOpener.LastOpenedPath);
    }

    [Fact]
    public void ClampToNearestWorkArea_KeepsWidgetInsideVisibleMonitor()
    {
        var areas = new List<ScreenWorkArea>
        {
            new(0, 0, 1920, 1040),
            new(1920, 0, 3840, 1040)
        };

        var offRight = WindowPositionHelper.ClampToNearestWorkArea(4200, 1200, 360, 420, areas);
        Assert.Equal((3480, 620), offRight);

        var offLeft = WindowPositionHelper.ClampToNearestWorkArea(-300, -50, 360, 420, areas);
        Assert.Equal((0, 0), offLeft);
    }

    [Fact]
    public void PhysicalRectToDip_AndTopRightReset_Convert150PercentDpiAccurately()
    {
        var dipArea = WindowPositionHelper.PhysicalRectToDip(0, 0, 1920, 1200, 1.5, 1.5, isPrimary: true);
        Assert.Equal(new ScreenWorkArea(0, 0, 1280, 800, IsPrimary: true), dipArea);

        var topRight = WindowPositionHelper.GetTopRightPosition(380, 560, [dipArea], margin: 16);
        Assert.Equal((884, 16), topRight);

        var clamped = WindowPositionHelper.ClampToNearestWorkArea(1100, 500, 380, 560, [dipArea]);
        Assert.Equal((900, 240), clamped);
    }

    [Fact]
    public void ReloadAccounts_ReusesCardInstancesInPlaceOnSameTab()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateViewModel();
        var firstCardBefore = vm.Accounts.First(a => a.Id == "account1");

        vm.OpenEditDialog(firstCardBefore);
        vm.EditName = "Account 1 Updated";
        vm.EditEmail = "updated@example.com";
        vm.SaveEdit();

        var firstCardAfter = vm.Accounts.First(a => a.Id == "account1");
        Assert.Same(firstCardBefore, firstCardAfter);
        Assert.Equal("Account 1 Updated", firstCardAfter.Name);
        Assert.Equal("updated@example.com", firstCardAfter.Email);
    }

    [Fact]
    public async Task Cooldown_MarkClearAndAutoExpire_AllowSwitchWhileCoolingDown()
    {
        using var harness = new AppTestHarness();
        harness.WriteLiveClassicFile("state.txt", "live-acc1");
        var vm = harness.CreateViewModel();

        var acc1 = vm.Accounts.First(a => a.Id == "account1");
        await vm.ExecuteSaveSnapshotAsync(AppKind.Classic, acc1);

        acc1 = vm.Accounts.First(a => a.Id == "account1");
        acc1.MarkExhausted5hCommand.Execute(null);

        acc1 = vm.Accounts.First(a => a.Id == "account1");
        Assert.True(acc1.IsCoolingDown);
        Assert.Equal("5h 0m", acc1.CooldownRemainingText);
        Assert.True(acc1.CanSwitch);

        // Advance clock by 48 minutes -> 4h 12m.
        harness.NowUtc = harness.NowUtc.AddMinutes(48);
        await vm.RefreshProcessStatusAsync();
        Assert.Equal("4h 12m", acc1.CooldownRemainingText);

        // Advance past 5h -> auto-clears on refresh.
        harness.NowUtc = harness.NowUtc.AddHours(5);
        await vm.RefreshProcessStatusAsync();
        acc1 = vm.Accounts.First(a => a.Id == "account1");
        Assert.False(acc1.IsCoolingDown);
        Assert.Null(acc1.CooldownRemainingText);

        // Mark 24h then manually clear.
        acc1.MarkExhausted24hCommand.Execute(null);
        Assert.True(acc1.IsCoolingDown);
        acc1.ClearCooldownCommand.Execute(null);
        Assert.False(acc1.IsCoolingDown);
    }

    [Fact]
    public void CompactModeAndTagsAndNotes_PersistAcrossReload()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateViewModel();
        var traySyncCount = 0;
        vm.StateChangedForTray += () => traySyncCount++;

        vm.ToggleCompactModeCommand.Execute(null);
        Assert.True(vm.IsCompactMode);
        Assert.True(traySyncCount > 0);
        Assert.True(harness.ConfigStore.Load().CompactMode);

        vm.IsCompactMode = false;
        vm.OpenAddForm();
        vm.NewAccountName = "Work Account";
        vm.NewAccountEmail = "work@example.com";
        vm.NewAccountTag = "Team";
        vm.NewAccountNote = "Use for code reviews";
        vm.SubmitAddAccount();

        var added = vm.Accounts.First(a => a.Name == "Work Account");
        Assert.True(added.HasTag);
        Assert.Equal("Team", added.Tag);
        Assert.True(added.HasNote);
        Assert.Equal("Use for code reviews", added.CardToolTip);

        vm.OpenEditDialog(added);
        vm.EditTag = "Pro";
        vm.EditNote = "Updated tooltip";
        vm.SaveEdit();

        var edited = vm.Accounts.First(a => a.Id == added.Id);
        Assert.Equal("Pro", edited.Tag);
        Assert.Equal("Updated tooltip", edited.CardToolTip);
    }

    [Fact]
    public async Task AutoDetect_AntigravityUpdatesActiveBadgeDisplayOnlyWithoutMutatingConfig()
    {
        using var harness = new AppTestHarness();
        harness.SeedAntigravityEmails("alice@example.com", "bob@example.com");
        harness.WriteGeminiAccountsJson("""{"active":"bob@example.com"}""");

        var vm = harness.CreateViewModel();
        vm.SelectedApp = AppKind.Antigravity;

        var secondaryCard = vm.Accounts.First(a => a.Id == "secondary");
        Assert.True(secondaryCard.IsActive);
        Assert.Contains("Secondary", vm.StatusText);
        Assert.False(harness.ConfigStore.Load().ActiveAccount.ContainsKey(AppKind.Antigravity));

        // Simulate user signing into primary externally in Antigravity IDE.
        harness.WriteGeminiAccountsJson("""{"active":"alice@example.com"}""");
        await vm.RefreshProcessStatusAsync();

        var primaryCard = vm.Accounts.First(a => a.Id == "primary");
        secondaryCard = vm.Accounts.First(a => a.Id == "secondary");
        Assert.True(primaryCard.IsActive);
        Assert.False(secondaryCard.IsActive);
        Assert.Contains("Primary", vm.StatusText);
        Assert.False(harness.ConfigStore.Load().ActiveAccount.ContainsKey(AppKind.Antigravity));
    }

    [Fact]
    public async Task ExportAndImportBackup_RoundTripsAndRejectsTamperedFile()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateViewModel();

        vm.IsCompactMode = true;
        var backupFile = Path.Combine(harness.RootDir, "test-export.acsw");
        harness.FileDialogs.ExportPath = backupFile;

        await vm.ExportBackupAsync();
        Assert.True(File.Exists(backupFile));
        Assert.False(vm.ToastIsError);

        // Mutate state.
        vm.IsCompactMode = false;
        Assert.False(harness.ConfigStore.Load().CompactMode);

        // Import via confirm flow.
        harness.FileDialogs.ImportPath = backupFile;
        vm.RequestImportBackup();
        Assert.True(vm.IsConfirmOpen);
        await vm.ConfirmAcceptAsync();

        Assert.True(vm.IsCompactMode);
        Assert.True(harness.ConfigStore.Load().CompactMode);
        Assert.False(vm.ToastIsError);

        // Reject tampered file with error toast.
        var tamperedFile = Path.Combine(harness.RootDir, "bad.acsw");
        File.WriteAllText(tamperedFile, "bad-backup");
        harness.FileDialogs.ImportPath = tamperedFile;
        vm.RequestImportBackup();
        await vm.ConfirmAcceptAsync();

        Assert.True(vm.ToastIsError);
        Assert.Contains("Import failed", vm.ToastMessage);
    }

    [Fact]
    public async Task UnknownAccountBanner_AndOneClickAdd_UpdatesConfigAndClearsBanner()
    {
        using var harness = new AppTestHarness();
        harness.WriteGeminiAccountsJson("""{"active":"brandnew@gmail.com"}""");

        var vm = harness.CreateViewModel();
        vm.SelectedApp = AppKind.Antigravity;

        Assert.True(vm.HasUnknownAccount);
        Assert.Equal("brandnew@gmail.com", vm.UnknownAccountEmail);
        Assert.Contains("brandnew@gmail.com", vm.UnknownAccountBannerText);

        vm.AddUnknownAccountCommand.Execute(null);

        Assert.False(vm.HasUnknownAccount);
        var added = vm.Accounts.First(a => a.Email == "brandnew@gmail.com");
        Assert.True(added.IsActive);
        Assert.Equal("B", added.Initial);
    }

    [Fact]
    public async Task UsageRefresh_CachesPerAccountAndDisplaysOnInactiveCards()
    {
        using var harness = new AppTestHarness();
        harness.SeedAntigravityEmails("alice@example.com", "bob@example.com");
        harness.WriteGeminiAccountsJson("""{"active":"alice@example.com"}""");

        var agyRunner = new FakeAgyUsageRunner
        {
            Output = "Gemini Models\tFive Hour Limit Remaining\t80%\t2026-12-18T14:30:00Z\n" +
                     "Gemini Models\tWeekly Limit Remaining\t92%\t2026-12-21T17:00:00Z\n"
        };

        var vm = harness.CreateViewModel(agUsageRunner: agyRunner);
        vm.SelectedApp = AppKind.Antigravity;
        await vm.RefreshUsageAndDetectionAsync(forceUsageRefresh: true);

        var primaryCard = vm.Accounts.First(a => a.Id == "primary");
        Assert.True(primaryCard.HasUsage);
        Assert.Equal(80, primaryCard.FiveHourPercent);
        Assert.Equal(92, primaryCard.WeeklyPercent);
        Assert.Equal("80%", primaryCard.CompactUsageText);

        // Switch external active account to secondary with different usage -> primary keeps cached usage.
        harness.WriteGeminiAccountsJson("""{"active":"bob@example.com"}""");
        agyRunner.Output = "Gemini Models\tFive Hour Limit Remaining\t45%\t2026-12-18T15:00:00Z\n" +
                           "Gemini Models\tWeekly Limit Remaining\t70%\t2026-12-21T17:00:00Z\n";
        await vm.RefreshUsageAndDetectionAsync(forceUsageRefresh: true);

        primaryCard = vm.Accounts.First(a => a.Id == "primary");
        var secondaryCard = vm.Accounts.First(a => a.Id == "secondary");
        Assert.Equal(80, primaryCard.FiveHourPercent);
        Assert.Equal(45, secondaryCard.FiveHourPercent);
    }

    [Fact]
    public async Task ConversationsDrawer_FiltersExportsCopiesAndImportsChatGptJson()
    {
        using var harness = new AppTestHarness();
        var exportDir = Path.Combine(harness.RootDir, "md-exports");
        var cfg = harness.ConfigStore.Load();
        cfg.ExportRootDirectory = exportDir;
        harness.ConfigStore.Save(cfg);

        var sessionDir = Path.Combine(harness.CodexHomeDir, "sessions", "2026", "12", "18");
        Directory.CreateDirectory(sessionDir);
        File.WriteAllText(
            Path.Combine(harness.CodexHomeDir, "session_index.jsonl"),
            """{"id":"sess-alpha","thread_name":"Alpha Debug","updated_at":"2026-12-18T08:00:00Z"}""" + "\n" +
            """{"id":"sess-beta","thread_name":"Beta Refactor","updated_at":"2026-12-18T09:00:00Z"}""" + "\n");
        File.WriteAllLines(Path.Combine(sessionDir, "rollout-alpha.jsonl"),
        [
            """{"type":"session_meta","payload":{"id":"sess-alpha","cwd":"C:\\Work","timestamp":"2026-12-18T08:00:00Z"}}""",
            """{"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"Debug alpha"}]}}""",
            """{"type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"Fixed alpha."}]}}"""
        ]);
        File.WriteAllLines(Path.Combine(sessionDir, "rollout-beta.jsonl"),
        [
            """{"type":"session_meta","payload":{"id":"sess-beta","cwd":"C:\\Work","timestamp":"2026-12-18T09:00:00Z"}}""",
            """{"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"Refactor beta"}]}}"""
        ]);

        var vm = harness.CreateViewModel();
        vm.SelectedApp = AppKind.CodexApp;
        await vm.OpenConversationsAsync();

        Assert.True(vm.IsConversationsOpen);
        Assert.Equal(2, vm.FilteredConversations.Count);

        vm.ConversationSearchText = "Alpha";
        Assert.Single(vm.FilteredConversations);

        var alphaItem = vm.FilteredConversations[0];
        await vm.CopyConversationAsync(alphaItem);
        Assert.Contains("Debug alpha", harness.Clipboard.LastText);
        Assert.Contains("Fixed alpha.", harness.Clipboard.LastText);

        await vm.ExportConversationAsync(alphaItem);
        var exportedFiles = Directory.GetFiles(exportDir, "*.md", SearchOption.AllDirectories);
        Assert.Single(exportedFiles);

        // Test ChatGPT JSON import on Classic tab.
        vm.SelectedApp = AppKind.Classic;
        var jsonPath = Path.Combine(harness.RootDir, "conversations.json");
        File.WriteAllText(jsonPath, """
            [
              {
                "id": "classic-1234",
                "title": "Classic Thread",
                "create_time": 1797500000,
                "update_time": 1797500100,
                "current_node": "n2",
                "mapping": {
                  "n1": { "id": "n1", "parent": null, "children": ["n2"], "message": { "author": { "role": "user" }, "content": { "parts": ["Hi Classic"] } } },
                  "n2": { "id": "n2", "parent": "n1", "children": [], "message": { "author": { "role": "assistant" }, "content": { "parts": ["Hello!"] } } }
                }
              }
            ]
            """);
        harness.FileDialogs.ChatGptExportPath = jsonPath;
        await vm.ImportChatGptExportAsync();
        Assert.Contains("Imported 1 conversation(s)", vm.ToastMessage);
        Assert.Equal(2, Directory.GetFiles(exportDir, "*.md", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task ToggleLockScreenWallpaperCommand_PersistsEnabledStateAndRestoresOnDisable()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateViewModel();

        Assert.False(vm.LockScreenWallpaperEnabled);
        Assert.False(harness.ConfigStore.Load().LockScreenWallpaperEnabled);
        Assert.Empty(harness.LockScreenApplier.ApplyCalls);

        await vm.ToggleLockScreenWallpaperAsync();

        Assert.True(vm.LockScreenWallpaperEnabled);
        var enabledConfig = harness.ConfigStore.Load();
        Assert.True(enabledConfig.LockScreenWallpaperEnabled);
        Assert.NotNull(enabledConfig.PreviousLockScreenImagePath);
        Assert.Single(harness.LockScreenApplier.BackupCalls);
        Assert.Single(harness.LockScreenApplier.ApplyCalls);
        Assert.True(File.Exists(harness.LockScreenApplier.ApplyCalls[0]));

        await vm.ToggleLockScreenWallpaperAsync();

        Assert.False(vm.LockScreenWallpaperEnabled);
        var disabledConfig = harness.ConfigStore.Load();
        Assert.False(disabledConfig.LockScreenWallpaperEnabled);
        Assert.Null(disabledConfig.PreviousLockScreenImagePath);
        Assert.Single(harness.LockScreenApplier.RestoreCalls);
    }

    private static async Task WaitUntilNotBusyAsync(MainViewModel vm)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while ((vm.IsBusy || !vm.HasToast) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }
    }

    private sealed class AppTestHarness : IDisposable
    {
        private readonly string _classicDir;
        private readonly string _geminiDir;

        public string RootDir { get; }
        public string ProfilesRootDir { get; }
        public string CodexHomeDir { get; }
        public ConfigStore ConfigStore { get; }
        public ProfileStore ProfileStore { get; }
        public AccountService AccountService { get; }
        public SwitchEngine SwitchEngine { get; }
        public FakeProcessController Processes { get; } = new();
        public FakeAutoStartService AutoStart { get; } = new();
        public FakeFolderOpener FolderOpener { get; } = new();
        public FakeFileDialogService FileDialogs { get; } = new();
        public FakeUrlOpener UrlOpener { get; } = new();
        public FakeClipboardService Clipboard { get; } = new();
        public FakeLockScreenWallpaperApplier LockScreenApplier { get; } = new();
        public DateTimeOffset NowUtc { get; set; } = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

        public AppTestHarness()
        {
            RootDir = Path.Combine(Path.GetTempPath(), "ChatGPTSwitcher.AppTests", Guid.NewGuid().ToString("N"));
            var configDir = Path.Combine(RootDir, "config");
            ProfilesRootDir = Path.Combine(RootDir, "profiles");
            _classicDir = Path.Combine(RootDir, "live", "classic");
            var codexDir = Path.Combine(RootDir, "live", "codex");
            CodexHomeDir = Path.Combine(RootDir, "live", "codex-home");
            var agApp = Path.Combine(RootDir, "live", "ag-app");
            var agIde = Path.Combine(RootDir, "live", "ag-ide");
            _geminiDir = Path.Combine(RootDir, "live", "gemini");

            Directory.CreateDirectory(configDir);
            Directory.CreateDirectory(ProfilesRootDir);
            Directory.CreateDirectory(_classicDir);
            Directory.CreateDirectory(CodexHomeDir);
            Directory.CreateDirectory(_geminiDir);

            var defs = AppDefinitions.Create(_classicDir, codexDir, CodexHomeDir, agApp, agIde, _geminiDir);
            ConfigStore = new ConfigStore(configDir);
            ProfileStore = new ProfileStore(ProfilesRootDir, defs, credentialStore: new FakeCredentialStore());
            AccountService = new AccountService(ConfigStore, ProfileStore, () => NowUtc);
            SwitchEngine = new SwitchEngine(ConfigStore, ProfileStore, Processes, TimeSpan.FromMilliseconds(200));
        }

        public MainViewModel CreateViewModel(IAgyUsageRunner? agUsageRunner = null)
        {
            var usageProviders = new Dictionary<AppKind, IUsageProvider>
            {
                [AppKind.Classic] = new ClassicUsageProvider(() => NowUtc),
                [AppKind.CodexApp] = new CodexUsageProvider(CodexHomeDir, () => NowUtc),
                [AppKind.Antigravity] = new AntigravityUsageProvider(agUsageRunner ?? new FakeAgyUsageRunner(), () => NowUtc)
            };

            var conversationSources = new Dictionary<AppKind, IConversationSource>
            {
                [AppKind.CodexApp] = new CodexConversationSource(CodexHomeDir),
                [AppKind.Antigravity] = new AntigravityConversationSource([])
            };

            var lockScreenCoordinator = new LockScreenStatusCoordinator(
                new LockScreenStatusRenderer(),
                LockScreenApplier,
                Path.Combine(RootDir, "lockscreen-status.png"),
                Path.Combine(RootDir, "lockscreen-previous.jpg"),
                utcNow: () => NowUtc);

            return new MainViewModel(
                ConfigStore,
                ProfileStore,
                AccountService,
                SwitchEngine,
                Processes,
                AutoStart,
                FolderOpener,
                fileDialogService: FileDialogs,
                utcNow: () => NowUtc,
                usageProviders: usageProviders,
                conversationSources: conversationSources,
                urlOpener: UrlOpener,
                clipboardService: Clipboard,
                lockScreenCoordinator: lockScreenCoordinator);
        }

        public void SeedAntigravityEmails(string primaryEmail, string secondaryEmail)
        {
            var cfg = ConfigStore.Load();
            var list = cfg.GetAccounts(AppKind.Antigravity);
            var primary = list.FirstOrDefault(a => a.Id == "primary");
            if (primary is not null) primary.Email = primaryEmail;
            var secondary = list.FirstOrDefault(a => a.Id == "secondary");
            if (secondary is not null) secondary.Email = secondaryEmail;
            ConfigStore.Save(cfg);
        }

        public void WriteLiveClassicFile(string name, string content) =>
            File.WriteAllText(Path.Combine(_classicDir, name), content);

        public void WriteGeminiAccountsJson(string json) =>
            File.WriteAllText(Path.Combine(_geminiDir, "google_accounts.json"), json);

        public void Dispose()
        {
            if (Directory.Exists(RootDir))
            {
                try
                {
                    Directory.Delete(RootDir, recursive: true);
                }
                catch
                {
                    // Best-effort temp cleanup.
                }
            }
        }
    }

    private sealed class FakeProcessController : IProcessController
    {
        public HashSet<string> RunningProcessNames { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool IsRunning(AppDefinition app) => IsAnyRunning(app.ProcessNames);

        public bool IsAnyRunning(IEnumerable<string> processNames) =>
            processNames.Any(RunningProcessNames.Contains);

        public void RequestClose(AppDefinition app)
        {
            foreach (var name in app.ProcessNames)
            {
                RunningProcessNames.Remove(name);
            }
        }

        public bool WaitForExit(AppDefinition app, TimeSpan timeout) => !IsRunning(app);

        public void Launch(AppDefinition app, IReadOnlyDictionary<string, string>? environmentVariables = null)
        {
            if (app.ProcessNames.Count > 0)
            {
                RunningProcessNames.Add(app.ProcessNames[0]);
            }
        }
    }

    private sealed class FakeCredentialStore : ICredentialStore
    {
        private readonly Dictionary<string, CredentialRecord> _records = new(StringComparer.OrdinalIgnoreCase);

        public CredentialRecord? Read(string target) =>
            _records.TryGetValue(target, out var r) ? new CredentialRecord([.. r.Blob], r.UserName) : null;

        public void Write(string target, byte[] blob, string? userName = null) =>
            _records[target] = new CredentialRecord([.. blob], userName);

        public void Delete(string target) => _records.Remove(target);
    }

    private sealed class FakeAutoStartService : IAutoStartService
    {
        public bool Enabled { get; set; }
        public bool IsEnabled() => Enabled;
        public void SetEnabled(bool enabled) => Enabled = enabled;
    }

    private sealed class FakeFolderOpener : IFolderOpener
    {
        public string? LastOpenedPath { get; private set; }
        public void OpenFolder(string path) => LastOpenedPath = path;
    }

    private sealed class FakeFileDialogService : IFileDialogService
    {
        public string? ExportPath { get; set; }
        public string? ImportPath { get; set; }
        public string? ChatGptExportPath { get; set; }

        public string? PickExportBackupPath(string suggestedFileName) => ExportPath;
        public string? PickImportBackupPath() => ImportPath;
        public string? PickChatGptExportFilePath() => ChatGptExportPath;
    }

    private sealed class FakeUrlOpener : IUrlOpener
    {
        public string? LastUrl { get; private set; }
        public void OpenUrl(string url) => LastUrl = url;
    }

    private sealed class FakeClipboardService : IClipboardService
    {
        public string? LastText { get; private set; }
        public void SetText(string text) => LastText = text;
    }

    private sealed class FakeAgyUsageRunner : IAgyUsageRunner
    {
        public string? Output { get; set; }
        public Task<string?> RunUsageAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Output);
    }

    private sealed class FakeLockScreenWallpaperApplier : ILockScreenWallpaperApplier
    {
        public List<string> BackupCalls { get; } = [];
        public List<string> ApplyCalls { get; } = [];
        public List<string?> RestoreCalls { get; } = [];

        public Task<string?> BackupCurrentLockScreenAsync(string backupOutputPath, CancellationToken ct = default)
        {
            BackupCalls.Add(backupOutputPath);
            Directory.CreateDirectory(Path.GetDirectoryName(backupOutputPath)!);
            File.WriteAllBytes(backupOutputPath, [1, 2, 3, 4]);
            return Task.FromResult<string?>(backupOutputPath);
        }

        public Task<bool> ApplyImageAsync(string imagePath, CancellationToken ct = default)
        {
            ApplyCalls.Add(imagePath);
            return Task.FromResult(true);
        }

        public Task<bool> RestorePreviousAsync(string? previousImagePath, CancellationToken ct = default)
        {
            RestoreCalls.Add(previousImagePath);
            return Task.FromResult(true);
        }
    }
}
