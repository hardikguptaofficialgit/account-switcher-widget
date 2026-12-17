namespace ChatGPTSwitcher.Core.LockScreen;

/// <summary>
/// Platform abstraction for backing up, applying, and restoring the Windows lock-screen wallpaper.
/// </summary>
public interface ILockScreenWallpaperApplier
{
    Task<string?> BackupCurrentLockScreenAsync(string backupOutputPath, CancellationToken ct = default);

    Task<bool> ApplyImageAsync(string imagePath, CancellationToken ct = default);

    Task<bool> RestorePreviousAsync(string? previousImagePath, CancellationToken ct = default);
}
