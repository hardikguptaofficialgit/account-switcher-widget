using ChatGPTSwitcher.Core.Credentials;
using ChatGPTSwitcher.Core.IO;
using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.Profiles;

/// <summary>
/// Result of saving a live profile snapshot.
/// </summary>
public sealed record SnapshotResult(
    string SnapshotDirectory,
    IReadOnlyList<string> SkippedFiles);

/// <summary>
/// Result of creating a timestamped pre-switch backup.
/// </summary>
public sealed record BackupResult(
    string BackupDirectory,
    IReadOnlyList<string> SkippedFiles);

/// <summary>
/// Manages account profile snapshots, archived removed accounts, and rolling backups on disk.
/// </summary>
public sealed class ProfileStore
{
    public const string BackupsFolderName = "_backups";
    public const string RemovedFolderName = "_removed";
    public const string CredentialFileName = "cred.bin";

    private readonly IFileCopier _fileCopier;
    private readonly ICredentialStore _credentialStore;
    private readonly Func<DateTime> _utcNow;

    public string ProfilesRootDirectory { get; }
    public IReadOnlyDictionary<AppKind, AppDefinition> AppDefinitionsMap { get; }

    public ProfileStore(
        string? profilesRootDirectory = null,
        IReadOnlyDictionary<AppKind, AppDefinition>? appDefinitions = null,
        IFileCopier? fileCopier = null,
        Func<DateTime>? utcNow = null,
        ICredentialStore? credentialStore = null)
    {
        ProfilesRootDirectory = string.IsNullOrWhiteSpace(profilesRootDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ChatGPTSwitcher",
                "profiles")
            : profilesRootDirectory;

        AppDefinitionsMap = appDefinitions ?? Models.AppDefinitions.CreateDefault();
        _fileCopier = fileCopier ?? new DefaultFileCopier();
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _credentialStore = credentialStore ?? new WindowsCredentialStore();
    }

    public AppDefinition GetAppDefinition(AppKind app)
    {
        if (!AppDefinitionsMap.TryGetValue(app, out var definition))
        {
            throw new ArgumentOutOfRangeException(nameof(app), app, $"No AppDefinition registered for {app}.");
        }

        return definition;
    }

    public string GetAccountDirectory(AppKind app, string accountId)
    {
        ValidateAccountId(accountId);
        return Path.Combine(ProfilesRootDirectory, app.ToString(), accountId);
    }

    public string GetSlotDirectory(AppKind app, string accountId, string slotKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slotKey);
        return Path.Combine(GetAccountDirectory(app, accountId), slotKey);
    }

    public string GetAppBackupsDirectory(AppKind app)
    {
        return Path.Combine(ProfilesRootDirectory, BackupsFolderName, app.ToString());
    }

    public string GetRemovedAccountsDirectory(AppKind app)
    {
        return Path.Combine(ProfilesRootDirectory, RemovedFolderName, app.ToString());
    }

    /// <summary>
    /// Returns true if a saved snapshot exists for the given app and account.
    /// </summary>
    public bool HasSnapshot(AppKind app, string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return false;
        }

        var appDef = GetAppDefinition(app);
        var accountDir = GetAccountDirectory(app, accountId);
        if (!Directory.Exists(accountDir))
        {
            return false;
        }

        if (appDef.LiveDirs.Any(slot => Directory.Exists(GetSlotDirectory(app, accountId, slot.SlotKey))))
        {
            return true;
        }

        if (appDef.LiveFileSets.Any(slot => Directory.Exists(GetSlotDirectory(app, accountId, slot.SlotKey))))
        {
            return true;
        }

        if (appDef.Credential is not null)
        {
            var credFile = Path.Combine(GetSlotDirectory(app, accountId, appDef.Credential.SlotKey), CredentialFileName);
            if (File.Exists(credFile))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Copies live app slots into profiles\&lt;app&gt;\&lt;accountId&gt;\&lt;slotKey&gt; atomically via .tmp/.prev,
    /// skipping locked files gracefully.
    /// </summary>
    public SnapshotResult SaveSnapshot(AppKind app, string accountId)
    {
        ValidateAccountId(accountId);
        var appDef = GetAppDefinition(app);
        var appProfilesDir = Path.Combine(ProfilesRootDirectory, app.ToString());
        Directory.CreateDirectory(appProfilesDir);

        var accountDir = GetAccountDirectory(app, accountId);
        var tmpDir = accountDir + ".tmp";
        var prevDir = accountDir + ".prev";

        DeleteDirectoryIfExists(tmpDir);
        DeleteDirectoryIfExists(prevDir);

        var skippedFiles = new List<string>();

        try
        {
            Directory.CreateDirectory(tmpDir);
            CaptureAppSlots(appDef, tmpDir, skippedFiles);

            if (Directory.Exists(accountDir))
            {
                Directory.Move(accountDir, prevDir);
                try
                {
                    Directory.Move(tmpDir, accountDir);
                }
                catch
                {
                    if (!Directory.Exists(accountDir) && Directory.Exists(prevDir))
                    {
                        Directory.Move(prevDir, accountDir);
                    }

                    throw;
                }

                DeleteDirectoryIfExists(prevDir);
            }
            else
            {
                Directory.Move(tmpDir, accountDir);
            }

            return new SnapshotResult(accountDir, skippedFiles);
        }
        catch
        {
            DeleteDirectoryIfExists(tmpDir);
            throw;
        }
    }

    /// <summary>
    /// Copies live slots into profiles\_backups\&lt;app&gt;\&lt;timestamp&gt; and prunes old backups.
    /// </summary>
    public BackupResult CreateBackup(AppKind app, int maxBackupsToKeep = 5)
    {
        if (maxBackupsToKeep < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBackupsToKeep), "Must keep at least 1 backup.");
        }

        var appDef = GetAppDefinition(app);
        var backupsRoot = GetAppBackupsDirectory(app);
        Directory.CreateDirectory(backupsRoot);

        var backupDir = AllocateTimestampedBackupDirectory(backupsRoot);
        var skippedFiles = new List<string>();

        Directory.CreateDirectory(backupDir);
        CaptureAppSlots(appDef, backupDir, skippedFiles);

        PruneBackups(backupsRoot, maxBackupsToKeep);
        return new BackupResult(backupDir, skippedFiles);
    }

    /// <summary>
    /// Moves an account's snapshot folder (if present) into profiles\_removed\&lt;app&gt;\.
    /// </summary>
    public string? ArchiveRemovedAccountSnapshot(AppKind app, string accountId)
    {
        ValidateAccountId(accountId);
        var accountDir = GetAccountDirectory(app, accountId);
        if (!Directory.Exists(accountDir))
        {
            return null;
        }

        var removedRoot = GetRemovedAccountsDirectory(app);
        Directory.CreateDirectory(removedRoot);

        var destination = Path.Combine(removedRoot, accountId);
        if (Directory.Exists(destination))
        {
            var stamp = _utcNow().ToString("yyyyMMdd-HHmmss-fffffff");
            var seq = 0;
            do
            {
                destination = Path.Combine(removedRoot, $"{accountId}-{stamp}-{seq:D3}");
                seq++;
            }
            while (Directory.Exists(destination));
        }

        Directory.Move(accountDir, destination);
        return destination;
    }

    /// <summary>
    /// Copies a saved snapshot slot strictly (failing on any copy error) to a destination path.
    /// </summary>
    internal void CopySlotStrict(
        AppKind app,
        string accountId,
        string slotKey,
        string destinationDir,
        IReadOnlySet<string>? excludedDirectoryNames = null)
    {
        var slotSource = GetSlotDirectory(app, accountId, slotKey);
        DirectoryCopyHelper.CopyDirectory(slotSource, destinationDir, _fileCopier, skipLockedFiles: false, excludedDirectoryNames);
    }

    internal void CopyFileStrict(string sourceFilePath, string destinationFilePath)
    {
        _fileCopier.CopyFile(sourceFilePath, destinationFilePath);
    }

    internal CredentialRecord? ReadLiveCredential(AppDefinition appDef)
    {
        if (appDef.Credential is null)
        {
            return null;
        }

        return _credentialStore.Read(appDef.Credential.TargetName);
    }

    internal void RestoreLiveCredentialFromSnapshot(AppDefinition appDef, string targetAccountId)
    {
        if (appDef.Credential is null)
        {
            return;
        }

        var credFile = Path.Combine(
            GetSlotDirectory(appDef.Kind, targetAccountId, appDef.Credential.SlotKey),
            CredentialFileName);

        if (!File.Exists(credFile))
        {
            _credentialStore.Delete(appDef.Credential.TargetName);
            return;
        }

        var encrypted = File.ReadAllBytes(credFile);
        var record = DpapiCredentialProtector.Unprotect(encrypted);
        _credentialStore.Write(appDef.Credential.TargetName, record.Blob, record.UserName);
    }

    internal void RestoreLiveCredentialRecord(AppDefinition appDef, CredentialRecord? original)
    {
        if (appDef.Credential is null)
        {
            return;
        }

        if (original is null)
        {
            _credentialStore.Delete(appDef.Credential.TargetName);
            return;
        }

        _credentialStore.Write(appDef.Credential.TargetName, original.Blob, original.UserName);
    }

    private void CaptureAppSlots(AppDefinition appDef, string destinationRoot, List<string> skippedFiles)
    {
        foreach (var slot in appDef.LiveDirs)
        {
            if (!Directory.Exists(slot.Path))
            {
                continue;
            }

            var slotDest = Path.Combine(destinationRoot, slot.SlotKey);
            var skipped = DirectoryCopyHelper.CopyDirectory(
                slot.Path,
                slotDest,
                _fileCopier,
                skipLockedFiles: true,
                slot.ExcludedDirectoryNames);
            skippedFiles.AddRange(skipped);
        }

        foreach (var fileSlot in appDef.LiveFileSets)
        {
            if (!Directory.Exists(fileSlot.DirectoryPath))
            {
                continue;
            }

            var slotDest = Path.Combine(destinationRoot, fileSlot.SlotKey);
            var createdSlotDir = false;

            foreach (var fileName in fileSlot.FileNames)
            {
                var sourceFile = Path.Combine(fileSlot.DirectoryPath, fileName);
                if (!File.Exists(sourceFile))
                {
                    continue;
                }

                if (!createdSlotDir)
                {
                    Directory.CreateDirectory(slotDest);
                    createdSlotDir = true;
                }

                var destFile = Path.Combine(slotDest, fileName);
                DirectoryCopyHelper.TryCopyFile(sourceFile, destFile, _fileCopier, skipLockedFiles: true, skippedFiles);
            }
        }

        if (appDef.Credential is not null)
        {
            var record = _credentialStore.Read(appDef.Credential.TargetName);
            if (record is not null)
            {
                var credSlotDir = Path.Combine(destinationRoot, appDef.Credential.SlotKey);
                Directory.CreateDirectory(credSlotDir);
                var encrypted = DpapiCredentialProtector.Protect(record);
                File.WriteAllBytes(Path.Combine(credSlotDir, CredentialFileName), encrypted);
            }
        }
    }

    private string AllocateTimestampedBackupDirectory(string backupsRoot)
    {
        var stamp = _utcNow().ToString("yyyyMMdd-HHmmss-fffffff");
        var seq = 0;

        while (true)
        {
            var candidateName = $"{stamp}-{seq:D3}";
            var candidatePath = Path.Combine(backupsRoot, candidateName);
            if (!Directory.Exists(candidatePath))
            {
                return candidatePath;
            }

            seq++;
        }
    }

    private static void PruneBackups(string backupsRoot, int maxBackupsToKeep)
    {
        var dirs = Directory.EnumerateDirectories(backupsRoot)
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .Skip(maxBackupsToKeep)
            .ToList();

        foreach (var oldDir in dirs)
        {
            DeleteDirectoryIfExists(oldDir);
        }
    }

    private static void ValidateAccountId(string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        if (accountId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            accountId.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Invalid account ID '{accountId}'.", nameof(accountId));
        }
    }

    private static void DeleteDirectoryIfExists(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
