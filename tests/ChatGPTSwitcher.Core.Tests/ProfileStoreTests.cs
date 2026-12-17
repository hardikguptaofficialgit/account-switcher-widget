using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.Profiles;
using ChatGPTSwitcher.Core.Tests.TestDoubles;

namespace ChatGPTSwitcher.Core.Tests;

public sealed class ProfileStoreTests : IDisposable
{
    private readonly TempTestSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public void SaveSnapshot_CreatesSlotWithContent_AndSetsHasSnapshot()
    {
        var store = new ProfileStore(_sandbox.ProfilesRootDir, _sandbox.AppDefinitions);
        Assert.False(store.HasSnapshot(AppKind.Classic, "account1"));

        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "Preferences", "{\"acct\":\"account1\"}");
        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, Path.Combine("Local Storage", "db.txt"), "token-account1");

        var result = store.SaveSnapshot(AppKind.Classic, "account1");

        Assert.True(store.HasSnapshot(AppKind.Classic, "account1"));
        Assert.Empty(result.SkippedFiles);

        var slotDir = store.GetSlotDirectory(AppKind.Classic, "account1", AppDefinitions.UserDataSlotKey);
        Assert.Equal("{\"acct\":\"account1\"}", TempTestSandbox.ReadFile(slotDir, "Preferences"));
        Assert.Equal("token-account1", TempTestSandbox.ReadFile(slotDir, Path.Combine("Local Storage", "db.txt")));
        Assert.False(Directory.Exists(result.SnapshotDirectory + ".tmp"));
        Assert.False(Directory.Exists(result.SnapshotDirectory + ".prev"));
    }

    [Fact]
    public void SaveSnapshot_SkipsLockedFilesGracefully_AndReportsThem()
    {
        var store = new ProfileStore(_sandbox.ProfilesRootDir, _sandbox.AppDefinitions);
        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "unlocked.json", "ok");
        var lockedPath = Path.Combine(_sandbox.ClassicUserDataDir, "LOCK");
        File.WriteAllText(lockedPath, "locked-content");

        using var lockStream = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var result = store.SaveSnapshot(AppKind.Classic, "account1");

        Assert.True(store.HasSnapshot(AppKind.Classic, "account1"));
        Assert.Contains(lockedPath, result.SkippedFiles);

        var slotDir = store.GetSlotDirectory(AppKind.Classic, "account1", AppDefinitions.UserDataSlotKey);
        Assert.Equal("ok", TempTestSandbox.ReadFile(slotDir, "unlocked.json"));
        Assert.False(File.Exists(Path.Combine(slotDir, "LOCK")));
    }

    [Fact]
    public void SaveSnapshot_OverwritesExistingSnapshotAtomically()
    {
        var store = new ProfileStore(_sandbox.ProfilesRootDir, _sandbox.AppDefinitions);
        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "state.txt", "v1");
        store.SaveSnapshot(AppKind.Classic, "account1");

        TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "state.txt", "v2");
        store.SaveSnapshot(AppKind.Classic, "account1");

        var slotDir = store.GetSlotDirectory(AppKind.Classic, "account1", AppDefinitions.UserDataSlotKey);
        Assert.Equal("v2", TempTestSandbox.ReadFile(slotDir, "state.txt"));
        Assert.False(Directory.Exists(store.GetAccountDirectory(AppKind.Classic, "account1") + ".prev"));
    }

    [Fact]
    public void CreateBackup_PrunesBackupsToLastFive()
    {
        var tick = new DateTime(2026, 12, 18, 1, 0, 0, DateTimeKind.Utc);
        var store = new ProfileStore(
            _sandbox.ProfilesRootDir,
            _sandbox.AppDefinitions,
            utcNow: () =>
            {
                tick = tick.AddSeconds(1);
                return tick;
            });

        var createdBackups = new List<string>();
        for (var i = 1; i <= 7; i++)
        {
            TempTestSandbox.WriteFile(_sandbox.ClassicUserDataDir, "version.txt", $"v{i}");
            var backup = store.CreateBackup(AppKind.Classic, maxBackupsToKeep: 5);
            createdBackups.Add(backup.BackupDirectory);
        }

        var backupsDir = store.GetAppBackupsDirectory(AppKind.Classic);
        var remaining = Directory.GetDirectories(backupsDir)
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(5, remaining.Count);
        Assert.Equal(createdBackups.Skip(2).ToList(), remaining);
        Assert.Equal("v7", TempTestSandbox.ReadFile(
            Path.Combine(remaining[^1], AppDefinitions.UserDataSlotKey),
            "version.txt"));
    }
}
