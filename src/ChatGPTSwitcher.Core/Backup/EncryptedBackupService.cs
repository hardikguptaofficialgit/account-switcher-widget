using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChatGPTSwitcher.Core.Config;
using ChatGPTSwitcher.Core.IO;
using ChatGPTSwitcher.Core.Profiles;

namespace ChatGPTSwitcher.Core.Backup;

public sealed record BackupImportResult(
    string PreImportBackupDirectory,
    int RestoredProfileFilesCount);

/// <summary>
/// Exports and imports encrypted .acsw backup archives containing config.json and profiles\.
/// </summary>
public interface IBackupService
{
    void Export(string destinationFilePath, string? passphrase = null);
    BackupImportResult Import(string sourceFilePath, string? passphrase = null);
}

/// <summary>
/// DPAPI CurrentUser (and optional AES-256-GCM passphrase) encrypted .acsw backup service.
/// </summary>
public sealed class EncryptedBackupService : IBackupService
{
    private static readonly byte[] MagicHeader = "ACSW"u8.ToArray();
    private static readonly byte[] DpapiEntropy = Encoding.ASCII.GetBytes("ChatGPTSwitcher.Backup.v1");
    private const byte FormatVersion = 1;
    private const byte ModeDpapiCurrentUser = 1;
    private const byte ModePassphraseAesGcm = 2;
    private const int Pbkdf2Iterations = 100_000;
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private static readonly JsonSerializerOptions ConfigValidationOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ConfigStore _configStore;
    private readonly ProfileStore _profileStore;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Action? _beforeProfilesSwapHook;

    public EncryptedBackupService(
        ConfigStore configStore,
        ProfileStore profileStore,
        Func<DateTimeOffset>? utcNow = null)
        : this(configStore, profileStore, utcNow, beforeProfilesSwapHook: null)
    {
    }

    internal EncryptedBackupService(
        ConfigStore configStore,
        ProfileStore profileStore,
        Func<DateTimeOffset>? utcNow,
        Action? beforeProfilesSwapHook)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _beforeProfilesSwapHook = beforeProfilesSwapHook;
    }

    public void Export(string destinationFilePath, string? passphrase = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationFilePath);

        if (!File.Exists(_configStore.ConfigPath))
        {
            _configStore.Load();
        }

        byte[] zipBytes;
        using (var ms = new MemoryStream())
        {
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                if (File.Exists(_configStore.ConfigPath))
                {
                    archive.CreateEntryFromFile(_configStore.ConfigPath, "config.json", CompressionLevel.Optimal);
                }

                var profilesRoot = _profileStore.ProfilesRootDirectory;
                if (Directory.Exists(profilesRoot))
                {
                    AddDirectoryToArchive(archive, profilesRoot, "profiles");
                }
            }

            zipBytes = ms.ToArray();
        }

        byte[] payload;
        try
        {
            payload = EncryptPayload(zipBytes, passphrase);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(zipBytes);
        }

        var fullDestPath = Path.GetFullPath(destinationFilePath);
        var destDir = Path.GetDirectoryName(fullDestPath)
            ?? throw new ArgumentException("Destination path must include a directory.", nameof(destinationFilePath));
        Directory.CreateDirectory(destDir);

        var tempDest = Path.Combine(destDir, $".{Path.GetFileName(fullDestPath)}.tmp.{Guid.NewGuid():N}");
        try
        {
            File.WriteAllBytes(tempDest, payload);
            File.Move(tempDest, fullDestPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempDest))
            {
                try
                {
                    File.Delete(tempDest);
                }
                catch
                {
                    // Best-effort cleanup.
                }
            }
        }
    }

    public BackupImportResult Import(string sourceFilePath, string? passphrase = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);
        if (!File.Exists(sourceFilePath))
        {
            throw new FileNotFoundException("Backup file not found.", sourceFilePath);
        }

        var encrypted = File.ReadAllBytes(sourceFilePath);
        var zipBytes = DecryptPayload(encrypted, passphrase);

        var rootDir = _configStore.RootDirectory;
        Directory.CreateDirectory(rootDir);

        var stagingDir = Path.Combine(rootDir, $"_import_staging_{Guid.NewGuid():N}");
        var rollbackDir = Path.Combine(rootDir, $"_import_rollback_{Guid.NewGuid():N}");
        var preImportDir = AllocatePreImportBackupDirectory(rootDir);

        try
        {
            int restoredFileCount;
            using (var ms = new MemoryStream(zipBytes, writable: false))
            {
                restoredFileCount = ValidateAndStageArchive(ms, stagingDir);
            }

            CreatePreImportBackup(preImportDir);

            var stagedConfig = Path.Combine(stagingDir, "config.json");
            var stagedProfiles = Path.Combine(stagingDir, "profiles");
            if (!Directory.Exists(stagedProfiles))
            {
                Directory.CreateDirectory(stagedProfiles);
            }

            SwapStateAtomically(stagedConfig, stagedProfiles, rollbackDir);

            return new BackupImportResult(preImportDir, restoredFileCount);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(zipBytes);
            DeleteDirectoryIfExists(stagingDir);
            DeleteDirectoryIfExists(rollbackDir);
        }
    }

    private static void AddDirectoryToArchive(ZipArchive archive, string rootDir, string entryPrefix)
    {
        foreach (var filePath in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories))
        {
            var relPath = Path.GetRelativePath(rootDir, filePath);
            if (IsTransientSnapshotPath(relPath))
            {
                continue;
            }

            var entryName = $"{entryPrefix}/{relPath.Replace('\\', '/')}";
            archive.CreateEntryFromFile(filePath, entryName, CompressionLevel.Optimal);
        }
    }

    private static bool IsTransientSnapshotPath(string relativePath)
    {
        var segments = relativePath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(seg =>
            seg.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
            seg.EndsWith(".prev", StringComparison.OrdinalIgnoreCase));
    }

    private static byte[] EncryptPayload(byte[] zipBytes, string? passphrase)
    {
        if (string.IsNullOrEmpty(passphrase))
        {
            var protectedBytes = ProtectedData.Protect(zipBytes, DpapiEntropy, DataProtectionScope.CurrentUser);
            var output = new byte[MagicHeader.Length + 2 + protectedBytes.Length];
            MagicHeader.CopyTo(output, 0);
            output[MagicHeader.Length] = FormatVersion;
            output[MagicHeader.Length + 1] = ModeDpapiCurrentUser;
            Buffer.BlockCopy(protectedBytes, 0, output, MagicHeader.Length + 2, protectedBytes.Length);
            return output;
        }

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var key = Rfc2898DeriveBytes.Pbkdf2(
            passphrase,
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            32);

        try
        {
            var ciphertext = new byte[zipBytes.Length];
            var tag = new byte[TagSize];
            using (var aes = new AesGcm(key, TagSize))
            {
                aes.Encrypt(nonce, zipBytes, ciphertext, tag, MagicHeader);
            }

            var headerLen = MagicHeader.Length + 2;
            var output = new byte[headerLen + SaltSize + NonceSize + TagSize + ciphertext.Length];
            var offset = 0;
            MagicHeader.CopyTo(output, offset);
            offset += MagicHeader.Length;
            output[offset++] = FormatVersion;
            output[offset++] = ModePassphraseAesGcm;
            salt.CopyTo(output, offset);
            offset += SaltSize;
            nonce.CopyTo(output, offset);
            offset += NonceSize;
            tag.CopyTo(output, offset);
            offset += TagSize;
            ciphertext.CopyTo(output, offset);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] DecryptPayload(byte[] encrypted, string? passphrase)
    {
        if (encrypted.Length < MagicHeader.Length + 3 ||
            !encrypted.AsSpan(0, MagicHeader.Length).SequenceEqual(MagicHeader))
        {
            throw new InvalidDataException("Invalid backup file format (missing ACSW header).");
        }

        var version = encrypted[MagicHeader.Length];
        if (version != FormatVersion)
        {
            throw new InvalidDataException($"Unsupported backup format version {version}.");
        }

        var mode = encrypted[MagicHeader.Length + 1];
        var bodyOffset = MagicHeader.Length + 2;

        if (mode == ModeDpapiCurrentUser)
        {
            try
            {
                return ProtectedData.Unprotect(
                    encrypted.AsSpan(bodyOffset).ToArray(),
                    DpapiEntropy,
                    DataProtectionScope.CurrentUser);
            }
            catch (CryptographicException ex)
            {
                throw new InvalidDataException(
                    "Backup file could not be decrypted. It may be corrupted or created by a different Windows user.",
                    ex);
            }
        }

        if (mode == ModePassphraseAesGcm)
        {
            if (string.IsNullOrEmpty(passphrase))
            {
                throw new InvalidOperationException("This backup requires a passphrase.");
            }

            var minLen = bodyOffset + SaltSize + NonceSize + TagSize;
            if (encrypted.Length < minLen)
            {
                throw new InvalidDataException("Corrupted passphrase-encrypted backup file.");
            }

            var salt = encrypted.AsSpan(bodyOffset, SaltSize);
            var nonce = encrypted.AsSpan(bodyOffset + SaltSize, NonceSize);
            var tag = encrypted.AsSpan(bodyOffset + SaltSize + NonceSize, TagSize);
            var ciphertext = encrypted.AsSpan(minLen);

            var key = Rfc2898DeriveBytes.Pbkdf2(
                passphrase,
                salt,
                Pbkdf2Iterations,
                HashAlgorithmName.SHA256,
                32);

            try
            {
                var plaintext = new byte[ciphertext.Length];
                using var aes = new AesGcm(key, TagSize);
                aes.Decrypt(nonce, ciphertext, tag, plaintext, MagicHeader);
                return plaintext;
            }
            catch (CryptographicException ex)
            {
                throw new InvalidDataException(
                    "Backup file could not be decrypted. Incorrect passphrase or tampered file.",
                    ex);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }

        throw new InvalidDataException($"Unsupported backup encryption mode {mode}.");
    }

    private static int ValidateAndStageArchive(Stream zipStream, string stagingDir)
    {
        Directory.CreateDirectory(stagingDir);
        var stagingFullRoot = Path.GetFullPath(stagingDir);
        if (!stagingFullRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            stagingFullRoot += Path.DirectorySeparatorChar;
        }

        try
        {
            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
            var hasConfig = false;
            var profileFilesCount = 0;

            foreach (var entry in archive.Entries)
            {
                var normalizedName = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                if (string.IsNullOrWhiteSpace(normalizedName))
                {
                    continue;
                }

                var targetPath = Path.GetFullPath(Path.Combine(stagingDir, normalizedName));
                if (!targetPath.StartsWith(stagingFullRoot, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Unsafe archive entry path: '{entry.FullName}'.");
                }

                if (entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                    entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(targetPath);
                    continue;
                }

                var isConfig = string.Equals(entry.FullName, "config.json", StringComparison.OrdinalIgnoreCase);
                var isProfileFile = entry.FullName.StartsWith("profiles/", StringComparison.OrdinalIgnoreCase) ||
                                    entry.FullName.StartsWith("profiles\\", StringComparison.OrdinalIgnoreCase);

                if (!isConfig && !isProfileFile)
                {
                    throw new InvalidDataException($"Unexpected entry in backup archive: '{entry.FullName}'.");
                }

                var parentDir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrWhiteSpace(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }

                entry.ExtractToFile(targetPath, overwrite: true);

                if (isConfig)
                {
                    hasConfig = true;
                }
                else
                {
                    profileFilesCount++;
                }
            }

            if (!hasConfig)
            {
                throw new InvalidDataException("Backup archive does not contain config.json.");
            }

            var stagedConfigPath = Path.Combine(stagingDir, "config.json");
            var configJson = File.ReadAllText(stagedConfigPath);
            var parsed = JsonSerializer.Deserialize<AppConfig>(configJson, ConfigValidationOptions)
                ?? throw new InvalidDataException("Backup config.json is empty or invalid.");

            return profileFilesCount;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Backup contains invalid config.json.", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw;
        }
    }

    private void CreatePreImportBackup(string preImportDir)
    {
        Directory.CreateDirectory(preImportDir);

        if (File.Exists(_configStore.ConfigPath))
        {
            File.Copy(_configStore.ConfigPath, Path.Combine(preImportDir, "config.json"), overwrite: true);
        }

        var profilesRoot = _profileStore.ProfilesRootDirectory;
        if (Directory.Exists(profilesRoot))
        {
            DirectoryCopyHelper.CopyDirectory(
                profilesRoot,
                Path.Combine(preImportDir, "profiles"),
                new DefaultFileCopier(),
                skipLockedFiles: false);
        }
    }

    private void SwapStateAtomically(string stagedConfig, string stagedProfiles, string rollbackDir)
    {
        Directory.CreateDirectory(rollbackDir);

        var liveConfig = _configStore.ConfigPath;
        var liveProfiles = _profileStore.ProfilesRootDirectory;
        var rollbackConfig = Path.Combine(rollbackDir, "config.json");
        var rollbackProfiles = Path.Combine(rollbackDir, "profiles");

        var movedConfigToRollback = false;
        var movedProfilesToRollback = false;

        try
        {
            if (File.Exists(liveConfig))
            {
                File.Move(liveConfig, rollbackConfig);
                movedConfigToRollback = true;
            }

            if (Directory.Exists(liveProfiles))
            {
                Directory.Move(liveProfiles, rollbackProfiles);
                movedProfilesToRollback = true;
            }

            File.Move(stagedConfig, liveConfig);

            _beforeProfilesSwapHook?.Invoke();

            Directory.Move(stagedProfiles, liveProfiles);
        }
        catch
        {
            // Roll back to pre-swap live state on any error.
            try
            {
                if (File.Exists(liveConfig))
                {
                    File.Delete(liveConfig);
                }

                if (movedConfigToRollback && File.Exists(rollbackConfig))
                {
                    File.Move(rollbackConfig, liveConfig);
                }

                DeleteDirectoryIfExists(liveProfiles);

                if (movedProfilesToRollback && Directory.Exists(rollbackProfiles))
                {
                    Directory.Move(rollbackProfiles, liveProfiles);
                }
            }
            catch
            {
                // Preserve original failure exception.
            }

            throw;
        }
    }

    private string AllocatePreImportBackupDirectory(string rootDir)
    {
        var stamp = _utcNow().ToString("yyyyMMdd-HHmmss");
        var candidate = Path.Combine(rootDir, $"_preimport-{stamp}");
        if (!Directory.Exists(candidate))
        {
            return candidate;
        }

        var seq = 1;
        while (true)
        {
            candidate = Path.Combine(rootDir, $"_preimport-{stamp}-{seq:D2}");
            if (!Directory.Exists(candidate))
            {
                return candidate;
            }

            seq++;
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
