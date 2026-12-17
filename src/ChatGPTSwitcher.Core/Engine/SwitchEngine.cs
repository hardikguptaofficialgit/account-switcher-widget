using ChatGPTSwitcher.Core.Config;
using ChatGPTSwitcher.Core.Credentials;
using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.ProcessControl;
using ChatGPTSwitcher.Core.Profiles;

namespace ChatGPTSwitcher.Core.Engine;

/// <summary>
/// Outcome of an account switch operation.
/// </summary>
public sealed record SwitchResult(
    bool Ok,
    string Message,
    string? BackupPath);

/// <summary>
/// Orchestrates safe, atomic profile switching across supported desktop apps.
/// </summary>
public sealed class SwitchEngine
{
    public const string CodexUserDataEnvVar = "CODEX_ELECTRON_USER_DATA_PATH";
    public const string CodexHomeEnvVar = "CODEX_HOME";

    private static readonly TimeSpan DefaultCloseTimeout = TimeSpan.FromSeconds(15);

    private readonly ConfigStore _configStore;
    private readonly ProfileStore _profileStore;
    private readonly IProcessController _processController;
    private readonly TimeSpan _closeTimeout;

    public SwitchEngine(
        ConfigStore configStore,
        ProfileStore profileStore,
        IProcessController processController,
        TimeSpan? closeTimeout = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
        _processController = processController ?? throw new ArgumentNullException(nameof(processController));
        _closeTimeout = closeTimeout ?? DefaultCloseTimeout;
    }

    /// <summary>
    /// Switches <paramref name="app"/> to <paramref name="targetAccountId"/>.
    /// </summary>
    public SwitchResult Switch(AppKind app, string targetAccountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetAccountId);

        var appDef = _profileStore.GetAppDefinition(app);

        // Busy guard (e.g., do not close or switch Antigravity while an agy CLI job is running).
        if (appDef.BusyGuardProcessNames.Count > 0 &&
            _processController.IsAnyRunning(appDef.BusyGuardProcessNames))
        {
            return new SwitchResult(false, "An Antigravity (agy) job is running - finish it first", null);
        }

        // (a) Target must have a saved snapshot first.
        if (!_profileStore.HasSnapshot(app, targetAccountId))
        {
            return new SwitchResult(false, "Save Current first", null);
        }

        var config = _configStore.Load();

        // Side-by-side mode (CodexApp only): no folder swap, launch with per-account env vars.
        if (app == AppKind.CodexApp && config.CodexMode == CodexMode.SideBySide)
        {
            return LaunchSideBySide(appDef, targetAccountId);
        }

        // (b) Snapshot current live profile into active slot (if known) and always take a rolling backup.
        if (config.ActiveAccount.TryGetValue(app, out var activeAccountId) &&
            !string.IsNullOrWhiteSpace(activeAccountId))
        {
            _profileStore.SaveSnapshot(app, activeAccountId);
        }

        var backup = _profileStore.CreateBackup(app, maxBackupsToKeep: 5);

        // (c) Request graceful close and wait up to 15s; abort with live untouched if still running.
        _processController.RequestClose(appDef);
        if (!_processController.WaitForExit(appDef, _closeTimeout))
        {
            return new SwitchResult(
                false,
                $"{appDef.DisplayName} did not exit within {_closeTimeout.TotalSeconds:0}s. Live profile left untouched.",
                backup.BackupDirectory);
        }

        // (d) Atomic swap across directory slots, file-set slots, and credential slot; restore on failure.
        SwapLiveState(appDef, targetAccountId);

        // (e) Persist active account.
        config.ActiveAccount[app] = targetAccountId;
        _configStore.Save(config);

        // (f) Relaunch app.
        _processController.Launch(appDef);

        return new SwitchResult(
            true,
            $"Switched {appDef.DisplayName} to '{targetAccountId}'.",
            backup.BackupDirectory);
    }

    private SwitchResult LaunchSideBySide(AppDefinition appDef, string targetAccountId)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [CodexUserDataEnvVar] = _profileStore.GetSlotDirectory(
                AppKind.CodexApp,
                targetAccountId,
                AppDefinitions.UserDataSlotKey),
            [CodexHomeEnvVar] = _profileStore.GetSlotDirectory(
                AppKind.CodexApp,
                targetAccountId,
                AppDefinitions.CodexHomeSlotKey)
        };

        _processController.Launch(appDef, env);

        return new SwitchResult(
            true,
            $"Launched {appDef.DisplayName} side-by-side for '{targetAccountId}'.",
            null);
    }

    private void SwapLiveState(AppDefinition appDef, string targetAccountId)
    {
        var movedDirs = new List<(string LivePath, string OldPath, bool HadOriginal, IReadOnlySet<string>? ExcludedDirs)>();
        var movedFiles = new List<(string LiveFilePath, string OldFilePath, bool HadOriginal)>();
        CredentialRecord? originalCredential = null;
        var credentialCaptured = false;

        try
        {
            SwapDirectorySlots(appDef, targetAccountId, movedDirs);
            SwapFileSetSlots(appDef, targetAccountId, movedFiles);

            if (appDef.Credential is not null)
            {
                originalCredential = _profileStore.ReadLiveCredential(appDef);
                credentialCaptured = true;
                _profileStore.RestoreLiveCredentialFromSnapshot(appDef, targetAccountId);
            }
        }
        catch
        {
            if (credentialCaptured)
            {
                try
                {
                    _profileStore.RestoreLiveCredentialRecord(appDef, originalCredential);
                }
                catch
                {
                    // Best-effort credential rollback before continuing slot rollback.
                }
            }

            RollbackFileSetSlots(movedFiles);
            RollbackDirectorySlots(movedDirs);
            throw;
        }

        CleanupBackups(movedDirs, movedFiles);
    }

    private void SwapDirectorySlots(
        AppDefinition appDef,
        string targetAccountId,
        List<(string LivePath, string OldPath, bool HadOriginal, IReadOnlySet<string>? ExcludedDirs)> movedDirs)
    {
        foreach (var slot in appDef.LiveDirs)
        {
            var livePath = slot.Path;
            var oldPath = livePath + ".switching-old";
            var snapshotSlotPath = _profileStore.GetSlotDirectory(appDef.Kind, targetAccountId, slot.SlotKey);

            if (Directory.Exists(oldPath))
            {
                Directory.Delete(oldPath, recursive: true);
            }

            var hadOriginal = Directory.Exists(livePath);
            if (slot.ExcludedDirectoryNames is { Count: > 0 })
            {
                if (hadOriginal)
                {
                    MoveNonExcludedEntries(livePath, oldPath, slot.ExcludedDirectoryNames);
                }

                movedDirs.Add((livePath, oldPath, hadOriginal, slot.ExcludedDirectoryNames));

                if (Directory.Exists(snapshotSlotPath))
                {
                    _profileStore.CopySlotStrict(
                        appDef.Kind,
                        targetAccountId,
                        slot.SlotKey,
                        livePath,
                        slot.ExcludedDirectoryNames);
                }
            }
            else
            {
                if (hadOriginal)
                {
                    Directory.Move(livePath, oldPath);
                }

                movedDirs.Add((livePath, oldPath, hadOriginal, null));

                if (Directory.Exists(snapshotSlotPath))
                {
                    _profileStore.CopySlotStrict(appDef.Kind, targetAccountId, slot.SlotKey, livePath);
                }
            }
        }
    }

    private void SwapFileSetSlots(
        AppDefinition appDef,
        string targetAccountId,
        List<(string LiveFilePath, string OldFilePath, bool HadOriginal)> movedFiles)
    {
        foreach (var fileSlot in appDef.LiveFileSets)
        {
            var snapshotSlotDir = _profileStore.GetSlotDirectory(appDef.Kind, targetAccountId, fileSlot.SlotKey);

            foreach (var fileName in fileSlot.FileNames)
            {
                var liveFile = Path.Combine(fileSlot.DirectoryPath, fileName);
                var oldFile = liveFile + ".switching-old";
                var snapshotFile = Path.Combine(snapshotSlotDir, fileName);

                if (File.Exists(oldFile))
                {
                    File.Delete(oldFile);
                }

                var hadOriginal = File.Exists(liveFile);
                if (hadOriginal)
                {
                    File.Move(liveFile, oldFile);
                }

                movedFiles.Add((liveFile, oldFile, hadOriginal));

                if (File.Exists(snapshotFile))
                {
                    Directory.CreateDirectory(fileSlot.DirectoryPath);
                    _profileStore.CopyFileStrict(snapshotFile, liveFile);
                }
            }
        }
    }

    private static void MoveNonExcludedEntries(
        string sourceDir,
        string destDir,
        IReadOnlySet<string> excludedDirNames)
    {
        foreach (var filePath in Directory.EnumerateFiles(sourceDir))
        {
            Directory.CreateDirectory(destDir);
            File.Move(filePath, Path.Combine(destDir, Path.GetFileName(filePath)));
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            var dirName = Path.GetFileName(subDir);
            if (excludedDirNames.Contains(dirName))
            {
                continue;
            }

            Directory.CreateDirectory(destDir);
            Directory.Move(subDir, Path.Combine(destDir, dirName));
        }
    }

    private static void RollbackFileSetSlots(
        List<(string LiveFilePath, string OldFilePath, bool HadOriginal)> movedFiles)
    {
        for (var i = movedFiles.Count - 1; i >= 0; i--)
        {
            var (liveFile, oldFile, hadOriginal) = movedFiles[i];
            try
            {
                if (File.Exists(liveFile))
                {
                    File.Delete(liveFile);
                }

                if (hadOriginal && File.Exists(oldFile))
                {
                    File.Move(oldFile, liveFile);
                }
            }
            catch
            {
                // Best-effort rollback for remaining files.
            }
        }
    }

    private static void RollbackDirectorySlots(
        List<(string LivePath, string OldPath, bool HadOriginal, IReadOnlySet<string>? ExcludedDirs)> movedDirs)
    {
        for (var i = movedDirs.Count - 1; i >= 0; i--)
        {
            var (livePath, oldPath, hadOriginal, excludedDirs) = movedDirs[i];
            try
            {
                if (excludedDirs is { Count: > 0 })
                {
                    if (Directory.Exists(livePath))
                    {
                        DeleteNonExcludedEntries(livePath, excludedDirs);
                    }

                    if (hadOriginal && Directory.Exists(oldPath))
                    {
                        Directory.CreateDirectory(livePath);
                        MoveAllEntries(oldPath, livePath);
                        Directory.Delete(oldPath, recursive: true);
                    }
                    else if (!hadOriginal && Directory.Exists(livePath) && !Directory.EnumerateFileSystemEntries(livePath).Any())
                    {
                        Directory.Delete(livePath, recursive: true);
                    }
                }
                else
                {
                    if (Directory.Exists(livePath))
                    {
                        Directory.Delete(livePath, recursive: true);
                    }

                    if (hadOriginal && Directory.Exists(oldPath))
                    {
                        Directory.Move(oldPath, livePath);
                    }
                }
            }
            catch
            {
                // Best-effort rollback for remaining slots before rethrowing original failure.
            }
        }
    }

    private static void DeleteNonExcludedEntries(string dir, IReadOnlySet<string> excludedDirNames)
    {
        foreach (var filePath in Directory.EnumerateFiles(dir))
        {
            File.Delete(filePath);
        }

        foreach (var subDir in Directory.EnumerateDirectories(dir))
        {
            var dirName = Path.GetFileName(subDir);
            if (excludedDirNames.Contains(dirName))
            {
                continue;
            }

            Directory.Delete(subDir, recursive: true);
        }
    }

    private static void MoveAllEntries(string sourceDir, string destDir)
    {
        foreach (var filePath in Directory.EnumerateFiles(sourceDir))
        {
            File.Move(filePath, Path.Combine(destDir, Path.GetFileName(filePath)));
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            Directory.Move(subDir, Path.Combine(destDir, Path.GetFileName(subDir)));
        }
    }

    private static void CleanupBackups(
        List<(string LivePath, string OldPath, bool HadOriginal, IReadOnlySet<string>? ExcludedDirs)> movedDirs,
        List<(string LiveFilePath, string OldFilePath, bool HadOriginal)> movedFiles)
    {
        foreach (var (_, oldPath, _, _) in movedDirs)
        {
            if (Directory.Exists(oldPath))
            {
                Directory.Delete(oldPath, recursive: true);
            }
        }

        foreach (var (_, oldFile, _) in movedFiles)
        {
            if (File.Exists(oldFile))
            {
                File.Delete(oldFile);
            }
        }
    }
}
