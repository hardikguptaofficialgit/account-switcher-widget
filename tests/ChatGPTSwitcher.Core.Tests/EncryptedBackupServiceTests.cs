using ChatGPTSwitcher.Core.Backup;
using ChatGPTSwitcher.Core.Config;
using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.Profiles;
using ChatGPTSwitcher.Core.Tests.TestDoubles;

namespace ChatGPTSwitcher.Core.Tests;

public sealed class EncryptedBackupServiceTests : IDisposable
{
    private readonly TempTestSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public void ExportThenImport_RoundTripsConfigAndProfilesAndCreatesPreImportBackup()
    {
        var now = new DateTimeOffset(2026, 12, 18, 12, 30, 0, TimeSpan.Zero);
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var profileStore = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            credentialStore: _sandbox.CredentialStore);
        var service = new EncryptedBackupService(configStore, profileStore, () => now);

        // Seed original state with custom name, tag, note, cooldown, compactMode, and saved snapshot.
        var config = configStore.Load();
        config.CompactMode = true;
        config.WindowX = 555;
        config.ActiveAccount[AppKind.Classic] = "account1";
        var acc1 = config.GetAccounts(AppKind.Classic).First(a => a.Id == "account1");
        acc1.Name = "Alpha";
        acc1.Tag = "Plus";
        acc1.Note = "Primary";
        acc1.CooldownUntilUtc = now.AddHours(5);
        configStore.Save(config);

        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "auth.dat", "original-secret");
        profileStore.SaveSnapshot(AppKind.Classic, "account1");

        var backupPath = Path.Combine(_sandbox.RootDir, "backup.acsw");
        service.Export(backupPath);
        Assert.True(File.Exists(backupPath));

        // Mutate local state before import.
        var mutated = configStore.Load();
        mutated.CompactMode = false;
        mutated.WindowX = 100;
        mutated.GetAccounts(AppKind.Classic).First(a => a.Id == "account1").Name = "Mutated";
        configStore.Save(mutated);
        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "auth.dat", "mutated-secret");
        profileStore.SaveSnapshot(AppKind.Classic, "account1");

        // Import should restore original state and back up mutated state to _preimport-<timestamp>.
        var result = service.Import(backupPath);

        Assert.True(Directory.Exists(result.PreImportBackupDirectory));
        Assert.Contains("_preimport-20261218-123000", result.PreImportBackupDirectory);
        Assert.True(File.Exists(Path.Combine(result.PreImportBackupDirectory, "config.json")));
        var preImportSnapshot = TempTestSandbox.ReadFile(
            Path.Combine(result.PreImportBackupDirectory, "profiles", "Classic", "account1", AppDefinitions.UserDataSlotKey),
            "auth.dat");
        Assert.Equal("mutated-secret", preImportSnapshot);

        var restoredConfig = configStore.Load();
        Assert.True(restoredConfig.CompactMode);
        Assert.Equal(555, restoredConfig.WindowX);
        var restoredAcc1 = restoredConfig.GetAccounts(AppKind.Classic).First(a => a.Id == "account1");
        Assert.Equal("Alpha", restoredAcc1.Name);
        Assert.Equal("Plus", restoredAcc1.Tag);
        Assert.Equal("Primary", restoredAcc1.Note);
        Assert.Equal(now.AddHours(5), restoredAcc1.CooldownUntilUtc);

        var restoredSnapshot = TempTestSandbox.ReadFile(
            profileStore.GetSlotDirectory(AppKind.Classic, "account1", AppDefinitions.UserDataSlotKey),
            "auth.dat");
        Assert.Equal("original-secret", restoredSnapshot);
    }

    [Fact]
    public void ExportThenImport_WithPassphrase_RoundTripsAndRejectsWrongPassphrase()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var profileStore = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            credentialStore: _sandbox.CredentialStore);
        var service = new EncryptedBackupService(configStore, profileStore);

        var config = configStore.Load();
        config.WindowX = 777;
        configStore.Save(config);

        var backupPath = Path.Combine(_sandbox.RootDir, "pass.acsw");
        service.Export(backupPath, "correct-horse-battery");

        Assert.Throws<InvalidDataException>(() => service.Import(backupPath, "wrong-passphrase"));

        config.WindowX = 111;
        configStore.Save(config);

        service.Import(backupPath, "correct-horse-battery");
        Assert.Equal(777, configStore.Load().WindowX);
    }

    [Fact]
    public void Import_TamperedOrForeignFile_RejectsWithClearErrorAndLeavesLocalStateUntouched()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var profileStore = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            credentialStore: _sandbox.CredentialStore);
        var service = new EncryptedBackupService(configStore, profileStore);

        var config = configStore.Load();
        config.WindowX = 321;
        configStore.Save(config);
        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "token.txt", "keep-me");
        profileStore.SaveSnapshot(AppKind.Classic, "account1");

        var backupPath = Path.Combine(_sandbox.RootDir, "tampered.acsw");
        service.Export(backupPath);

        // Tamper with ciphertext byte near the end.
        var bytes = File.ReadAllBytes(backupPath);
        bytes[^5] ^= 0xFF;
        File.WriteAllBytes(backupPath, bytes);

        var ex = Assert.Throws<InvalidDataException>(() => service.Import(backupPath));
        Assert.Contains("decrypted", ex.Message, StringComparison.OrdinalIgnoreCase);

        // Also reject completely foreign file without ACSW header.
        var foreignPath = Path.Combine(_sandbox.RootDir, "foreign.acsw");
        File.WriteAllText(foreignPath, "not-an-acsw-file");
        Assert.Throws<InvalidDataException>(() => service.Import(foreignPath));

        // Local state and no spurious _preimport created on rejected files.
        Assert.Equal(321, configStore.Load().WindowX);
        Assert.Equal("keep-me", TempTestSandbox.ReadFile(
            profileStore.GetSlotDirectory(AppKind.Classic, "account1", AppDefinitions.UserDataSlotKey),
            "token.txt"));
        Assert.Empty(Directory.GetDirectories(_sandbox.ConfigRootDir, "_preimport-*"));
    }

    [Fact]
    public void Import_WhenSwapFails_RollsBackConfigAndProfiles()
    {
        var configStore = new ConfigStore(_sandbox.ConfigRootDir);
        var profileStore = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            credentialStore: _sandbox.CredentialStore);

        // Export initial state A.
        var configA = configStore.Load();
        configA.WindowX = 111;
        configStore.Save(configA);
        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "state.txt", "state-A");
        profileStore.SaveSnapshot(AppKind.Classic, "account1");

        var backupPath = Path.Combine(_sandbox.RootDir, "stateA.acsw");
        new EncryptedBackupService(configStore, profileStore).Export(backupPath);

        // Change live state to B.
        var configB = configStore.Load();
        configB.WindowX = 222;
        configStore.Save(configB);
        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "state.txt", "state-B");
        profileStore.SaveSnapshot(AppKind.Classic, "account1");

        // Import with injected failure right before moving profiles into place -> must roll back to state B.
        var failingService = new EncryptedBackupService(
            configStore,
            profileStore,
            () => DateTimeOffset.UtcNow,
            beforeProfilesSwapHook: () => throw new IOException("Simulated disk error during swap"));

        Assert.Throws<IOException>(() => failingService.Import(backupPath));

        Assert.Equal(222, configStore.Load().WindowX);
        Assert.Equal("state-B", TempTestSandbox.ReadFile(
            profileStore.GetSlotDirectory(AppKind.Classic, "account1", AppDefinitions.UserDataSlotKey),
            "state.txt"));
    }
}
