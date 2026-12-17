using System.IO;
using ChatGPTSwitcher.Core.LockScreen;
using Windows.Storage;
using Windows.System.UserProfile;

namespace ChatGPTSwitcher.App.Services;

/// <summary>
/// WinRT-backed lock-screen wallpaper applier (requires no admin privileges).
/// </summary>
public sealed class WindowsLockScreenWallpaperApplier : ILockScreenWallpaperApplier
{
    public async Task<string?> BackupCurrentLockScreenAsync(string backupOutputPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(backupOutputPath))
        {
            return null;
        }

        var fullOutputPath = Path.GetFullPath(backupOutputPath);
        var dir = Path.GetDirectoryName(fullOutputPath);
        if (string.IsNullOrWhiteSpace(dir))
        {
            return null;
        }

        var tempPath = Path.Combine(dir, $"{Path.GetFileName(fullOutputPath)}.tmp.{Guid.NewGuid():N}");

        try
        {
            using var winrtStream = LockScreen.GetImageStream();
            if (winrtStream is null)
            {
                return null;
            }

            Directory.CreateDirectory(dir);
            using var source = winrtStream.AsStreamForRead();

            await using (var target = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await source.CopyToAsync(target, ct).ConfigureAwait(false);
                if (target.Length == 0)
                {
                    return null;
                }
            }

            File.Move(tempPath, fullOutputPath, overwrite: true);
            return fullOutputPath;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort temp cleanup.
                }
            }
        }
    }

    public async Task<bool> ApplyImageAsync(string imagePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return false;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            var fullPath = Path.GetFullPath(imagePath);
            var file = await StorageFile.GetFileFromPathAsync(fullPath).AsTask(ct).ConfigureAwait(false);
            await LockScreen.SetImageFileAsync(file).AsTask(ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> RestorePreviousAsync(string? previousImagePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(previousImagePath) || !File.Exists(previousImagePath))
        {
            return false;
        }

        return await ApplyImageAsync(previousImagePath, ct).ConfigureAwait(false);
    }
}
