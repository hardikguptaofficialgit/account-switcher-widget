using ChatGPTSwitcher.Core.Config;
using ChatGPTSwitcher.Core.Engine;
using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.Profiles;
using ChatGPTSwitcher.Core.Tests.TestDoubles;

namespace ChatGPTSwitcher.Core.Tests;

public sealed class SwitchEngineTests : IDisposable
{
    private readonly TempTestSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public void Switch_WhenTargetHasNoSnapshot_ReturnsSaveCurrentFirstError()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        configStore.Load();
        var profileStore = new ProfileStore(_sandbox.ProfilesRootDir, _sandbox.AppDefinitions);
        var processController = new FakeProcessController { Running = true };
        var engine = new SwitchEngine(configStore, profileStore, processController);

        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "session.txt", "current");

        var result = engine.Switch(AppKind.Classic, "account2");

        Assert.False(result.Ok);
        Assert.Equal("Save Current first", result.Message);
        Assert.Empty(processController.RequestCloseCalls);
        Assert.Empty(processController.LaunchCalls);
        Assert.Equal("current", TempTestSandbox.ReadFile(_sandbox.ClassicUserDataDir, "session.txt"));
    }

    [Fact]
    public void Switch_Classic_BacksUpCurrentSwapsContentAndPersistsActiveAccount()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var config = configStore.Load();
        config.ActiveAccount[AppKind.Classic] = "account1";
        configStore.Save(config);

        var profileStore = new ProfileStore(_sandbox.ProfilesRootDir, _sandbox.AppDefinitions);
        var processController = new FakeProcessController { Running = true, ExitOnRequestClose = true };
        var engine = new SwitchEngine(configStore, profileStore, processController);

        // Seed target snapshot for account2.
        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "account.txt", "account2-data");
        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "only-main.txt", "m");
        profileStore.SaveSnapshot(AppKind.Classic, "account2");

        // Replace live dir with updated account1 content before switching.
        Directory.Delete(_sandbox.ClassicUserDataDir, recursive: true);
        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "account.txt", "account1-latest");
        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "only-account1.txt", "r");

        var result = engine.Switch(AppKind.Classic, "account2");

        Assert.True(result.Ok);
        Assert.NotNull(result.BackupPath);
        Assert.True(Directory.Exists(result.BackupPath));

        // Live dir now has account2 and none of account1's files.
        Assert.Equal("account2-data", TempTestSandbox.ReadFile(_sandbox.ClassicUserDataDir, "account.txt"));
        Assert.Equal("m", TempTestSandbox.ReadFile(_sandbox.ClassicUserDataDir, "only-main.txt"));
        Assert.False(File.Exists(Path.Combine(_sandbox.ClassicUserDataDir, "only-account1.txt")));
        Assert.False(Directory.Exists(_sandbox.ClassicUserDataDir + ".switching-old"));

        // Active account account1 was backed up to its slot and to _backups before swap.
        var account1Slot = profileStore.GetSlotDirectory(AppKind.Classic, "account1", AppDefinitions.UserDataSlotKey);
        Assert.Equal("account1-latest", TempTestSandbox.ReadFile(account1Slot, "account.txt"));
        Assert.Equal(
            "account1-latest",
            TempTestSandbox.ReadFile(Path.Combine(result.BackupPath!, AppDefinitions.UserDataSlotKey), "account.txt"));

        // Active account persisted and process lifecycle ran.
        var reloaded = new ConfigStore(_sandbox.ConfigRootDir).Load();
        Assert.Equal("account2", reloaded.ActiveAccount[AppKind.Classic]);
        Assert.Equal([AppKind.Classic], processController.RequestCloseCalls);
        Assert.Single(processController.WaitForExitCalls);
        Assert.Single(processController.LaunchCalls);
        Assert.Null(processController.LaunchCalls[0].Env);
    }

    [Fact]
    public void Switch_CodexApp_SwapsBothLiveDirectoriesCorrectly()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var config = configStore.Load();
        config.ActiveAccount[AppKind.CodexApp] = "account1";
        config.CodexMode = CodexMode.FolderSwap;
        configStore.Save(config);

        var profileStore = new ProfileStore(_sandbox.ProfilesRootDir, _sandbox.AppDefinitions);
        var processController = new FakeProcessController { Running = true };
        var engine = new SwitchEngine(configStore, profileStore, processController);

        // Seed account3 snapshot across both directories.
        TempTestSandbox.WriteFile(_sandbox.CodexUserDataDir, "cookies.json", "account3-cookies");
        TempTestSandbox.WriteFile(_sandbox.CodexHomeDir, "auth.json", "account3-auth");
        profileStore.SaveSnapshot(AppKind.CodexApp, "account3");

        // Set account1 live state in both directories.
        TempTestSandbox.WriteFile(_sandbox.CodexUserDataDir, "cookies.json", "account1-cookies");
        TempTestSandbox.WriteFile(_sandbox.CodexHomeDir, "auth.json", "account1-auth");

        var result = engine.Switch(AppKind.CodexApp, "account3");

        Assert.True(result.Ok);
        Assert.Equal("account3-cookies", TempTestSandbox.ReadFile(_sandbox.CodexUserDataDir, "cookies.json"));
        Assert.Equal("account3-auth", TempTestSandbox.ReadFile(_sandbox.CodexHomeDir, "auth.json"));

        var account1UserSlot = profileStore.GetSlotDirectory(AppKind.CodexApp, "account1", AppDefinitions.UserDataSlotKey);
        var account1CodexSlot = profileStore.GetSlotDirectory(AppKind.CodexApp, "account1", AppDefinitions.CodexHomeSlotKey);
        Assert.Equal("account1-cookies", TempTestSandbox.ReadFile(account1UserSlot, "cookies.json"));
        Assert.Equal("account1-auth", TempTestSandbox.ReadFile(account1CodexSlot, "auth.json"));

        Assert.Equal("account3", new ConfigStore(_sandbox.ConfigRootDir).Load().ActiveAccount[AppKind.CodexApp]);
    }

    [Fact]
    public void Switch_WhenProcessWillNotExit_AbortsAndLeavesLiveUntouched()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var config = configStore.Load();
        config.ActiveAccount[AppKind.Classic] = "account1";
        configStore.Save(config);

        var profileStore = new ProfileStore(_sandbox.ProfilesRootDir, _sandbox.AppDefinitions);
        var processController = new FakeProcessController
        {
            Running = true,
            ExitOnRequestClose = false
        };
        var engine = new SwitchEngine(configStore, profileStore, processController);

        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "account.txt", "account2");
        profileStore.SaveSnapshot(AppKind.Classic, "account2");

        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "account.txt", "account1-live");

        var result = engine.Switch(AppKind.Classic, "account2");

        Assert.False(result.Ok);
        Assert.Contains("did not exit", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("account1-live", TempTestSandbox.ReadFile(_sandbox.ClassicUserDataDir, "account.txt"));
        Assert.Empty(processController.LaunchCalls);
        Assert.Equal("account1", new ConfigStore(_sandbox.ConfigRootDir).Load().ActiveAccount[AppKind.Classic]);
    }

    [Fact]
    public void Switch_WhenFailureOccursMidCopy_RestoresOriginalAndRethrows()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var config = configStore.Load();
        config.ActiveAccount[AppKind.CodexApp] = "account1";
        configStore.Save(config);

        var failOnSwap = false;
        var copier = new FailingFileCopier((_, destPath, _) =>
            failOnSwap &&
            destPath.StartsWith(_sandbox.CodexHomeDir, StringComparison.OrdinalIgnoreCase));

        var profileStore = new ProfileStore(_sandbox.ProfilesRootDir, _sandbox.AppDefinitions, copier);
        var processController = new FakeProcessController { Running = true };
        var engine = new SwitchEngine(configStore, profileStore, processController);

        // Seed target snapshot for account2 across both slots.
        TempTestSandbox.WriteFile(_sandbox.CodexUserDataDir, "ui.json", "account2-ui");
        TempTestSandbox.WriteFile(_sandbox.CodexHomeDir, "auth.json", "account2-auth");
        profileStore.SaveSnapshot(AppKind.CodexApp, "account2");

        // Restore live state for account1.
        TempTestSandbox.WriteFile(_sandbox.CodexUserDataDir, "ui.json", "account1-ui");
        TempTestSandbox.WriteFile(_sandbox.CodexHomeDir, "auth.json", "account1-auth");

        failOnSwap = true;

        Assert.Throws<IOException>(() => engine.Switch(AppKind.CodexApp, "account2"));

        // Both live directories must be restored to account1 original state, with no .switching-old remnants.
        Assert.Equal("account1-ui", TempTestSandbox.ReadFile(_sandbox.CodexUserDataDir, "ui.json"));
        Assert.Equal("account1-auth", TempTestSandbox.ReadFile(_sandbox.CodexHomeDir, "auth.json"));
        Assert.False(Directory.Exists(_sandbox.CodexUserDataDir + ".switching-old"));
        Assert.False(Directory.Exists(_sandbox.CodexHomeDir + ".switching-old"));

        Assert.Empty(processController.LaunchCalls);
        Assert.Equal("account1", new ConfigStore(_sandbox.ConfigRootDir).Load().ActiveAccount[AppKind.CodexApp]);
    }

    [Fact]
    public void Switch_CodexSideBySide_DoesNotModifyLiveDirsAndPassesSlotEnvVars()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var config = configStore.Load();
        config.CodexMode = CodexMode.SideBySide;
        config.ActiveAccount[AppKind.CodexApp] = "account1";
        configStore.Save(config);

        var profileStore = new ProfileStore(_sandbox.ProfilesRootDir, _sandbox.AppDefinitions);
        var processController = new FakeProcessController { Running = true };
        var engine = new SwitchEngine(configStore, profileStore, processController);

        TempTestSandbox.WriteFile(_sandbox.CodexUserDataDir, "ui.json", "account3-ui");
        TempTestSandbox.WriteFile(_sandbox.CodexHomeDir, "auth.json", "account3-auth");
        profileStore.SaveSnapshot(AppKind.CodexApp, "account3");

        TempTestSandbox.WriteFile(_sandbox.CodexUserDataDir, "ui.json", "live-sentinel-ui");
        TempTestSandbox.WriteFile(_sandbox.CodexHomeDir, "auth.json", "live-sentinel-auth");

        var result = engine.Switch(AppKind.CodexApp, "account3");

        Assert.True(result.Ok);
        Assert.Null(result.BackupPath);
        Assert.Empty(processController.RequestCloseCalls);
        Assert.Equal("live-sentinel-ui", TempTestSandbox.ReadFile(_sandbox.CodexUserDataDir, "ui.json"));
        Assert.Equal("live-sentinel-auth", TempTestSandbox.ReadFile(_sandbox.CodexHomeDir, "auth.json"));

        Assert.Single(processController.LaunchCalls);
        var (launchedApp, env) = processController.LaunchCalls[0];
        Assert.Equal(AppKind.CodexApp, launchedApp);
        Assert.NotNull(env);
        Assert.Equal(
            profileStore.GetSlotDirectory(AppKind.CodexApp, "account3", AppDefinitions.UserDataSlotKey),
            env![SwitchEngine.CodexUserDataEnvVar]);
        Assert.Equal(
            profileStore.GetSlotDirectory(AppKind.CodexApp, "account3", AppDefinitions.CodexHomeSlotKey),
            env[SwitchEngine.CodexHomeEnvVar]);
    }
}
