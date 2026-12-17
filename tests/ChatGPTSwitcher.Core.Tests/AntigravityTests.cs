using System.Text;
using ChatGPTSwitcher.Core.Config;
using ChatGPTSwitcher.Core.Credentials;
using ChatGPTSwitcher.Core.Engine;
using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.Profiles;
using ChatGPTSwitcher.Core.Tests.TestDoubles;

namespace ChatGPTSwitcher.Core.Tests;

public sealed class AntigravityTests : IDisposable
{
    private readonly TempTestSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public void DpapiCredentialProtector_RoundTripsBlobAndUserName()
    {
        var originalBlob = Encoding.UTF8.GetBytes("{\"refresh_token\":\"secret-123\",\"access_token\":\"abc\"}");
        var original = new CredentialRecord(originalBlob, "alice@example.com");

        var encrypted = DpapiCredentialProtector.Protect(original);
        var decrypted = DpapiCredentialProtector.Unprotect(encrypted);

        Assert.NotEqual(originalBlob, encrypted);
        Assert.DoesNotContain("secret-123", Encoding.UTF8.GetString(encrypted));
        Assert.Equal(original.Blob, decrypted.Blob);
        Assert.Equal(original.UserName, decrypted.UserName);

        var withoutUser = new CredentialRecord([], null);
        var roundTrippedEmpty = DpapiCredentialProtector.Unprotect(DpapiCredentialProtector.Protect(withoutUser));
        Assert.Empty(roundTrippedEmpty.Blob);
        Assert.Null(roundTrippedEmpty.UserName);
    }

    [Fact]
    public void SaveSnapshot_Antigravity_IncludesDirsGeminiFilesAndEncryptedCredAndExcludesCaches()
    {
        var store = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            credentialStore: _sandbox.CredentialStore);

        // Live app + ide dirs with non-excluded files and all 12 excluded cache dirs.
        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, Path.Combine("User", "settings.json"), "{\"theme\":\"dark\"}");
        TempTestSandbox.WriteFile(_sandbox.AntigravityIdeDir, Path.Combine("User", "globalStorage", "state.vscdb"), "ide-db");
        foreach (var cacheDir in AppDefinitions.AntigravityExcludedDirectories)
        {
            TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, Path.Combine(cacheDir, "cached.bin"), "skip-me");
            TempTestSandbox.WriteFile(_sandbox.AntigravityIdeDir, Path.Combine(cacheDir, "cached.bin"), "skip-me");
        }

        // .gemini live files (state.json omitted on purpose to verify optional presence, plus unrelated file).
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "google_accounts.json", "{\"active\":\"primary\"}");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "oauth_creds.json", "{\"token\":\"main-tok\"}");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "unrelated.txt", "do-not-touch");

        var secretBlob = Encoding.UTF8.GetBytes("antigravity-secret-blob-main");
        _sandbox.CredentialStore.Write(AppDefinitions.AntigravityCredentialTarget, secretBlob, "main-user");

        var result = store.SaveSnapshot(AppKind.Antigravity, "primary");

        Assert.True(store.HasSnapshot(AppKind.Antigravity, "primary"));
        Assert.Empty(result.SkippedFiles);

        var appSlot = store.GetSlotDirectory(AppKind.Antigravity, "primary", AppDefinitions.AntigravityAppSlotKey);
        var ideSlot = store.GetSlotDirectory(AppKind.Antigravity, "primary", AppDefinitions.AntigravityIdeSlotKey);
        var geminiSlot = store.GetSlotDirectory(AppKind.Antigravity, "primary", AppDefinitions.GeminiSlotKey);
        var credSlot = store.GetSlotDirectory(AppKind.Antigravity, "primary", AppDefinitions.CredentialSlotKey);

        Assert.Equal("{\"theme\":\"dark\"}", TempTestSandbox.ReadFile(appSlot, Path.Combine("User", "settings.json")));
        Assert.Equal("ide-db", TempTestSandbox.ReadFile(ideSlot, Path.Combine("User", "globalStorage", "state.vscdb")));

        foreach (var cacheDir in AppDefinitions.AntigravityExcludedDirectories)
        {
            Assert.False(Directory.Exists(Path.Combine(appSlot, cacheDir)), $"Expected {cacheDir} excluded from app slot.");
            Assert.False(Directory.Exists(Path.Combine(ideSlot, cacheDir)), $"Expected {cacheDir} excluded from ide slot.");
        }

        Assert.Equal("{\"active\":\"primary\"}", TempTestSandbox.ReadFile(geminiSlot, "google_accounts.json"));
        Assert.Equal("{\"token\":\"main-tok\"}", TempTestSandbox.ReadFile(geminiSlot, "oauth_creds.json"));
        Assert.False(File.Exists(Path.Combine(geminiSlot, "state.json")));
        Assert.False(File.Exists(Path.Combine(geminiSlot, "unrelated.txt")));

        var credBinPath = Path.Combine(credSlot, ProfileStore.CredentialFileName);
        Assert.True(File.Exists(credBinPath));
        var encryptedBytes = File.ReadAllBytes(credBinPath);
        Assert.DoesNotContain("antigravity-secret-blob-main", Encoding.UTF8.GetString(encryptedBytes));
        var decrypted = DpapiCredentialProtector.Unprotect(encryptedBytes);
        Assert.Equal(secretBlob, decrypted.Blob);
        Assert.Equal("main-user", decrypted.UserName);
    }

    [Fact]
    public void Switch_Antigravity_BacksUpSwapsDirsFilesCredAndPreservesCaches()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var config = configStore.Load();
        config.ActiveAccount[AppKind.Antigravity] = "primary";
        configStore.Save(config);

        var profileStore = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            credentialStore: _sandbox.CredentialStore);
        var processController = new FakeProcessController { Running = true };
        var engine = new SwitchEngine(configStore, profileStore, processController);

        // Seed target snapshot for secondary (no state.json in secondary).
        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, Path.Combine("User", "prefs.json"), "secondary-app");
        TempTestSandbox.WriteFile(_sandbox.AntigravityIdeDir, "ide.json", "secondary-ide");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "google_accounts.json", "secondary-gacct");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "oauth_creds.json", "secondary-oauth");
        _sandbox.CredentialStore.Write(
            AppDefinitions.AntigravityCredentialTarget,
            Encoding.UTF8.GetBytes("secondary-cred-blob"),
            "secondary-user");
        profileStore.SaveSnapshot(AppKind.Antigravity, "secondary");

        // Populate live state for primary, including caches, extra files, state.json, and unrelated .gemini files.
        Directory.Delete(_sandbox.AntigravityAppDir, recursive: true);
        Directory.Delete(_sandbox.AntigravityIdeDir, recursive: true);
        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, Path.Combine("User", "prefs.json"), "main-app");
        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, "main-only.txt", "stale");
        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, Path.Combine("Cache", "live-cache.bin"), "keep-cache");
        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, Path.Combine("logs", "2026.log"), "keep-logs");
        TempTestSandbox.WriteFile(_sandbox.AntigravityIdeDir, "ide.json", "main-ide");
        TempTestSandbox.WriteFile(_sandbox.AntigravityIdeDir, Path.Combine("GPUCache", "gpu.bin"), "keep-gpu");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "google_accounts.json", "main-gacct");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "oauth_creds.json", "main-oauth");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "state.json", "main-state");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "settings.json", "shared-gemini-settings");
        _sandbox.CredentialStore.Write(
            AppDefinitions.AntigravityCredentialTarget,
            Encoding.UTF8.GetBytes("main-cred-blob"),
            "main-user");

        var result = engine.Switch(AppKind.Antigravity, "secondary");

        Assert.True(result.Ok);
        Assert.NotNull(result.BackupPath);

        // Live dirs swapped non-excluded entries while preserving excluded cache dirs.
        Assert.Equal("secondary-app", TempTestSandbox.ReadFile(_sandbox.AntigravityAppDir, Path.Combine("User", "prefs.json")));
        Assert.False(File.Exists(Path.Combine(_sandbox.AntigravityAppDir, "main-only.txt")));
        Assert.Equal("keep-cache", TempTestSandbox.ReadFile(_sandbox.AntigravityAppDir, Path.Combine("Cache", "live-cache.bin")));
        Assert.Equal("keep-logs", TempTestSandbox.ReadFile(_sandbox.AntigravityAppDir, Path.Combine("logs", "2026.log")));
        Assert.Equal("secondary-ide", TempTestSandbox.ReadFile(_sandbox.AntigravityIdeDir, "ide.json"));
        Assert.Equal("keep-gpu", TempTestSandbox.ReadFile(_sandbox.AntigravityIdeDir, Path.Combine("GPUCache", "gpu.bin")));

        // Live .gemini files swapped, absent state.json cleared, unrelated settings.json preserved.
        Assert.Equal("secondary-gacct", TempTestSandbox.ReadFile(_sandbox.GeminiDir, "google_accounts.json"));
        Assert.Equal("secondary-oauth", TempTestSandbox.ReadFile(_sandbox.GeminiDir, "oauth_creds.json"));
        Assert.False(File.Exists(Path.Combine(_sandbox.GeminiDir, "state.json")));
        Assert.Equal("shared-gemini-settings", TempTestSandbox.ReadFile(_sandbox.GeminiDir, "settings.json"));

        // Credential swapped in store.
        var liveCred = _sandbox.CredentialStore.Read(AppDefinitions.AntigravityCredentialTarget);
        Assert.NotNull(liveCred);
        Assert.Equal(Encoding.UTF8.GetBytes("secondary-cred-blob"), liveCred!.Blob);
        Assert.Equal("secondary-user", liveCred.UserName);

        // Primary backed up into slot and _backups before swap.
        var mainGeminiSlot = profileStore.GetSlotDirectory(AppKind.Antigravity, "primary", AppDefinitions.GeminiSlotKey);
        Assert.Equal("main-state", TempTestSandbox.ReadFile(mainGeminiSlot, "state.json"));
        Assert.True(File.Exists(Path.Combine(result.BackupPath!, AppDefinitions.CredentialSlotKey, ProfileStore.CredentialFileName)));
        Assert.False(Directory.Exists(_sandbox.AntigravityAppDir + ".switching-old"));
        Assert.False(File.Exists(Path.Combine(_sandbox.GeminiDir, "google_accounts.json.switching-old")));

        var reloaded = new ConfigStore(_sandbox.ConfigRootDir).Load();
        Assert.Equal("secondary", reloaded.ActiveAccount[AppKind.Antigravity]);
        Assert.Equal([AppKind.Antigravity], processController.RequestCloseCalls);
        Assert.Equal([AppKind.Antigravity], processController.LaunchCalls.Select(c => c.App));
    }

    [Fact]
    public void Switch_Antigravity_WhenMidCopyFails_RestoresDirsFilesAndCredential()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var config = configStore.Load();
        config.ActiveAccount[AppKind.Antigravity] = "primary";
        configStore.Save(config);

        var failOnSwap = false;
        var copier = new FailingFileCopier((_, destPath, _) =>
            failOnSwap &&
            destPath.EndsWith("oauth_creds.json", StringComparison.OrdinalIgnoreCase));

        var profileStore = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            copier,
            credentialStore: _sandbox.CredentialStore);
        var processController = new FakeProcessController { Running = true };
        var engine = new SwitchEngine(configStore, profileStore, processController);

        // Seed target snapshot for family1.
        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, "app.json", "fam1-app");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "google_accounts.json", "fam1-gacct");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "oauth_creds.json", "fam1-oauth");
        _sandbox.CredentialStore.Write(
            AppDefinitions.AntigravityCredentialTarget,
            Encoding.UTF8.GetBytes("fam1-cred"),
            "fam1-user");
        profileStore.SaveSnapshot(AppKind.Antigravity, "family1");

        // Live state for primary.
        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, "app.json", "main-app");
        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, Path.Combine("Cache", "keep.bin"), "cache-intact");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "google_accounts.json", "main-gacct");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "oauth_creds.json", "main-oauth");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "state.json", "main-state");
        _sandbox.CredentialStore.Write(
            AppDefinitions.AntigravityCredentialTarget,
            Encoding.UTF8.GetBytes("main-cred"),
            "main-user");

        failOnSwap = true;

        Assert.Throws<IOException>(() => engine.Switch(AppKind.Antigravity, "family1"));

        Assert.Equal("main-app", TempTestSandbox.ReadFile(_sandbox.AntigravityAppDir, "app.json"));
        Assert.Equal("cache-intact", TempTestSandbox.ReadFile(_sandbox.AntigravityAppDir, Path.Combine("Cache", "keep.bin")));
        Assert.Equal("main-gacct", TempTestSandbox.ReadFile(_sandbox.GeminiDir, "google_accounts.json"));
        Assert.Equal("main-oauth", TempTestSandbox.ReadFile(_sandbox.GeminiDir, "oauth_creds.json"));
        Assert.Equal("main-state", TempTestSandbox.ReadFile(_sandbox.GeminiDir, "state.json"));
        Assert.False(Directory.Exists(_sandbox.AntigravityAppDir + ".switching-old"));
        Assert.False(File.Exists(Path.Combine(_sandbox.GeminiDir, "google_accounts.json.switching-old")));

        var restoredCred = _sandbox.CredentialStore.Read(AppDefinitions.AntigravityCredentialTarget);
        Assert.NotNull(restoredCred);
        Assert.Equal(Encoding.UTF8.GetBytes("main-cred"), restoredCred!.Blob);
        Assert.Equal("main-user", restoredCred.UserName);
        Assert.Empty(processController.LaunchCalls);
    }

    [Fact]
    public void Switch_Antigravity_WhenCredentialWriteFails_RestoresDirsFilesAndCredential()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var config = configStore.Load();
        config.ActiveAccount[AppKind.Antigravity] = "primary";
        configStore.Save(config);

        var profileStore = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            credentialStore: _sandbox.CredentialStore);
        var processController = new FakeProcessController { Running = true };
        var engine = new SwitchEngine(configStore, profileStore, processController);

        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, "app.json", "fam2-app");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "google_accounts.json", "fam2-gacct");
        _sandbox.CredentialStore.Write(
            AppDefinitions.AntigravityCredentialTarget,
            Encoding.UTF8.GetBytes("fam2-cred"),
            "fam2-user");
        profileStore.SaveSnapshot(AppKind.Antigravity, "family2");

        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, "app.json", "main-app");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "google_accounts.json", "main-gacct");
        _sandbox.CredentialStore.Write(
            AppDefinitions.AntigravityCredentialTarget,
            Encoding.UTF8.GetBytes("main-cred"),
            "main-user");

        _sandbox.CredentialStore.ThrowOnWrite = true;

        Assert.Throws<InvalidOperationException>(() => engine.Switch(AppKind.Antigravity, "family2"));

        _sandbox.CredentialStore.ThrowOnWrite = false;
        Assert.Equal("main-app", TempTestSandbox.ReadFile(_sandbox.AntigravityAppDir, "app.json"));
        Assert.Equal("main-gacct", TempTestSandbox.ReadFile(_sandbox.GeminiDir, "google_accounts.json"));
        var restoredCred = _sandbox.CredentialStore.Read(AppDefinitions.AntigravityCredentialTarget);
        Assert.NotNull(restoredCred);
        Assert.Equal(Encoding.UTF8.GetBytes("main-cred"), restoredCred!.Blob);
        Assert.Empty(processController.LaunchCalls);
    }

    [Fact]
    public void Switch_Antigravity_WhenAgyRunning_AbortsWithBusyMessageAndLeavesLiveUntouched()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var config = configStore.Load();
        config.ActiveAccount[AppKind.Antigravity] = "primary";
        configStore.Save(config);

        var profileStore = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            credentialStore: _sandbox.CredentialStore);
        var processController = new FakeProcessController { Running = true };
        processController.RunningProcessNames.Add("agy");
        var engine = new SwitchEngine(configStore, profileStore, processController);

        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, "app.json", "secondary-app");
        profileStore.SaveSnapshot(AppKind.Antigravity, "secondary");

        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, "app.json", "main-live");
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "google_accounts.json", "main-live-gacct");
        _sandbox.CredentialStore.Write(
            AppDefinitions.AntigravityCredentialTarget,
            Encoding.UTF8.GetBytes("main-live-cred"),
            "main-user");

        var result = engine.Switch(AppKind.Antigravity, "secondary");

        Assert.False(result.Ok);
        Assert.Equal("An Antigravity (agy) job is running - finish it first", result.Message);
        Assert.Null(result.BackupPath);
        Assert.Empty(processController.RequestCloseCalls);
        Assert.Empty(processController.LaunchCalls);
        Assert.Contains("agy", processController.RunningProcessNames);
        Assert.Equal("main-live", TempTestSandbox.ReadFile(_sandbox.AntigravityAppDir, "app.json"));
        Assert.Equal("main-live-gacct", TempTestSandbox.ReadFile(_sandbox.GeminiDir, "google_accounts.json"));
        Assert.Equal(
            Encoding.UTF8.GetBytes("main-live-cred"),
            _sandbox.CredentialStore.Read(AppDefinitions.AntigravityCredentialTarget)!.Blob);
        Assert.Equal("primary", new ConfigStore(_sandbox.ConfigRootDir).Load().ActiveAccount[AppKind.Antigravity]);
    }

    [Fact]
    public void SnapshotAndSwitch_WhenAntigravityIdeDirMissing_ToleratesGracefully()
    {
        Directory.Delete(_sandbox.AntigravityIdeDir, recursive: true);

        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var config = configStore.Load();
        config.ActiveAccount[AppKind.Antigravity] = "primary";
        configStore.Save(config);

        var profileStore = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            credentialStore: _sandbox.CredentialStore);
        var processController = new FakeProcessController { Running = false };
        var engine = new SwitchEngine(configStore, profileStore, processController);

        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, "app.json", "secondary-app");
        profileStore.SaveSnapshot(AppKind.Antigravity, "secondary");
        Assert.False(Directory.Exists(profileStore.GetSlotDirectory(
            AppKind.Antigravity,
            "secondary",
            AppDefinitions.AntigravityIdeSlotKey)));

        TempTestSandbox.WriteFile(_sandbox.AntigravityAppDir, "app.json", "main-app");
        var result = engine.Switch(AppKind.Antigravity, "secondary");

        Assert.True(result.Ok);
        Assert.Equal("secondary-app", TempTestSandbox.ReadFile(_sandbox.AntigravityAppDir, "app.json"));
        Assert.False(Directory.Exists(_sandbox.AntigravityIdeDir));
    }
}
