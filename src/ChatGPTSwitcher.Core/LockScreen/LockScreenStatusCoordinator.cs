namespace ChatGPTSwitcher.Core.LockScreen;

/// <summary>
/// Result of toggling the lock-screen status wallpaper feature.
/// </summary>
public sealed record LockScreenToggleResult(
    bool Success,
    bool IsEnabled,
    string? PreviousImagePath,
    string StatusMessage);

/// <summary>
/// Coordinates rendering, backup/restore, and rate-limited updates for the lock-screen status wallpaper.
/// </summary>
public sealed class LockScreenStatusCoordinator
{
    private static readonly TimeSpan DefaultMinRefreshInterval = TimeSpan.FromMinutes(2);

    private readonly ILockScreenStatusRenderer _renderer;
    private readonly ILockScreenWallpaperApplier _applier;
    private readonly string _statusImagePath;
    private readonly string _backupImagePath;
    private readonly TimeSpan _minRefreshInterval;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private DateTimeOffset? _lastAppliedUtc;

    public LockScreenStatusCoordinator(
        ILockScreenStatusRenderer renderer,
        ILockScreenWallpaperApplier applier,
        string statusImagePath,
        string backupImagePath,
        TimeSpan? minRefreshInterval = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _applier = applier ?? throw new ArgumentNullException(nameof(applier));
        ArgumentException.ThrowIfNullOrWhiteSpace(statusImagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupImagePath);

        _statusImagePath = statusImagePath;
        _backupImagePath = backupImagePath;
        _minRefreshInterval = minRefreshInterval ?? DefaultMinRefreshInterval;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<LockScreenToggleResult> SetEnabledAsync(
        bool enabled,
        LockScreenStatusSnapshot snapshot,
        string? existingPreviousPath,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (enabled)
            {
                var previousPath = existingPreviousPath;
                if (string.IsNullOrWhiteSpace(previousPath) || !File.Exists(previousPath))
                {
                    previousPath = await _applier.BackupCurrentLockScreenAsync(_backupImagePath, ct).ConfigureAwait(false);
                }

                _renderer.RenderToFile(snapshot, _statusImagePath);
                var applied = await _applier.ApplyImageAsync(_statusImagePath, ct).ConfigureAwait(false);
                if (!applied)
                {
                    return new LockScreenToggleResult(
                        Success: false,
                        IsEnabled: false,
                        PreviousImagePath: previousPath,
                        StatusMessage: "Could not apply lock-screen wallpaper (blocked by system policy or permissions).");
                }

                _lastAppliedUtc = _utcNow();
                return new LockScreenToggleResult(
                    Success: true,
                    IsEnabled: true,
                    PreviousImagePath: previousPath,
                    StatusMessage: "Lock screen status wallpaper enabled.");
            }

            _lastAppliedUtc = null;
            var restored = false;
            if (!string.IsNullOrWhiteSpace(existingPreviousPath) && File.Exists(existingPreviousPath))
            {
                restored = await _applier.RestorePreviousAsync(existingPreviousPath, ct).ConfigureAwait(false);
            }

            return new LockScreenToggleResult(
                Success: true,
                IsEnabled: false,
                PreviousImagePath: existingPreviousPath,
                StatusMessage: restored
                    ? "Lock screen status wallpaper disabled; previous image restored."
                    : "Lock screen status wallpaper disabled.");
        }
        catch (Exception ex)
        {
            return new LockScreenToggleResult(
                Success: false,
                IsEnabled: false,
                PreviousImagePath: existingPreviousPath,
                StatusMessage: $"Lock screen update failed: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> NotifyStatusChangedAsync(
        LockScreenStatusSnapshot snapshot,
        bool isEnabled,
        CancellationToken ct = default)
    {
        if (!isEnabled)
        {
            return false;
        }

        ArgumentNullException.ThrowIfNull(snapshot);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!isEnabled)
            {
                return false;
            }

            var now = _utcNow();
            if (_lastAppliedUtc is { } last && (now - last) < _minRefreshInterval)
            {
                return false;
            }

            _renderer.RenderToFile(snapshot, _statusImagePath);
            var applied = await _applier.ApplyImageAsync(_statusImagePath, ct).ConfigureAwait(false);
            if (applied)
            {
                _lastAppliedUtc = now;
            }

            return applied;
        }
        catch
        {
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }
}
