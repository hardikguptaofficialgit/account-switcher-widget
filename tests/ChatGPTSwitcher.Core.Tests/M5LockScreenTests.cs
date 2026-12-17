using System.Drawing;
using ChatGPTSwitcher.Core.LockScreen;
using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.Tests.TestDoubles;

namespace ChatGPTSwitcher.Core.Tests;

public sealed class M5LockScreenTests : IDisposable
{
    private readonly TempTestSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public void Renderer_OutputsValidPngWithExpectedDimensionsAndMagicBytes()
    {
        var outputPath = Path.Combine(_sandbox.RootDir, "lockscreen-status.png");
        var snapshot = CreateSampleSnapshot();

        var renderer = new LockScreenStatusRenderer();
        renderer.RenderToFile(snapshot, outputPath, width: 1920, height: 1200);

        Assert.True(File.Exists(outputPath));
        Assert.Empty(Directory.GetFiles(_sandbox.RootDir, "*.tmp.*"));

        var bytes = File.ReadAllBytes(outputPath);
        Assert.True(bytes.Length > 1000);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], bytes[..8]);

        using var image = Image.FromFile(outputPath);
        Assert.Equal(1920, image.Width);
        Assert.Equal(1200, image.Height);

        using var bmp = new Bitmap(image);
        // Top-left corner must be pure black #000000.
        var corner = bmp.GetPixel(10, 10);
        Assert.Equal(0, corner.R);
        Assert.Equal(0, corner.G);
        Assert.Equal(0, corner.B);
    }

    [Fact]
    public void PrivacySanitizer_StripsDomainAndNeverExposesEmails()
    {
        Assert.Equal("alice", LockScreenPrivacy.SanitizeDisplayLabel("alice@example.com", null));
        Assert.Equal("Work Team", LockScreenPrivacy.SanitizeDisplayLabel("Work Team (alice@example.com)", null));
        Assert.Equal("Fallback Label", LockScreenPrivacy.SanitizeDisplayLabel("@example.com", "Fallback Label"));
        Assert.Equal("bob", LockScreenPrivacy.SanitizeDisplayLabel("@example.com", "bob@example.com"));
        Assert.Equal("Active Account", LockScreenPrivacy.SanitizeDisplayLabel("@example.com", "@other.com"));
        Assert.Equal("Active Account", LockScreenPrivacy.SanitizeDisplayLabel(null, null));

        var statusWithEmail = new LockScreenAppStatus(
            AppKind.CodexApp,
            "ChatGPT App",
            "alice@example.com",
            usage5hRemainingPercent: 80,
            usage7dRemainingPercent: 90,
            isActive: true);

        Assert.DoesNotContain('@', statusWithEmail.DisplayLabel);
        Assert.DoesNotContain("example.com", statusWithEmail.DisplayLabel, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("alice", statusWithEmail.DisplayLabel);
    }

    [Fact]
    public async Task Coordinator_ToggleOffToOn_BacksUpRendersAndAppliesOnce()
    {
        var statusPath = Path.Combine(_sandbox.RootDir, "lockscreen-status.png");
        var backupPath = Path.Combine(_sandbox.RootDir, "lockscreen-previous.jpg");
        var renderer = new SpyRenderer();
        var applier = new FakeLockScreenApplier();
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

        var coordinator = new LockScreenStatusCoordinator(
            renderer,
            applier,
            statusPath,
            backupPath,
            minRefreshInterval: TimeSpan.FromMinutes(2),
            utcNow: () => now);

        var result = await coordinator.SetEnabledAsync(true, CreateSampleSnapshot(), existingPreviousPath: null);

        Assert.True(result.Success);
        Assert.True(result.IsEnabled);
        Assert.Equal(backupPath, result.PreviousImagePath);
        Assert.Equal(1, applier.BackupCallCount);
        Assert.Equal(1, renderer.RenderCallCount);
        Assert.Equal(1, applier.ApplyCallCount);
        Assert.Equal(0, applier.RestoreCallCount);
        Assert.True(File.Exists(statusPath));
        Assert.True(File.Exists(backupPath));
    }

    [Fact]
    public async Task Coordinator_ToggleOnToOff_StopsUpdatesAndRestoresPreviousImage()
    {
        var statusPath = Path.Combine(_sandbox.RootDir, "lockscreen-status.png");
        var backupPath = Path.Combine(_sandbox.RootDir, "lockscreen-previous.jpg");
        var renderer = new SpyRenderer();
        var applier = new FakeLockScreenApplier();
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

        var coordinator = new LockScreenStatusCoordinator(
            renderer,
            applier,
            statusPath,
            backupPath,
            minRefreshInterval: TimeSpan.FromMinutes(2),
            utcNow: () => now);

        var enabled = await coordinator.SetEnabledAsync(true, CreateSampleSnapshot(), existingPreviousPath: null);
        Assert.True(enabled.IsEnabled);

        var disabled = await coordinator.SetEnabledAsync(false, CreateSampleSnapshot(), enabled.PreviousImagePath);

        Assert.True(disabled.Success);
        Assert.False(disabled.IsEnabled);
        Assert.Equal(1, applier.RestoreCallCount);
        Assert.Equal(backupPath, applier.LastRestoredPath);

        now = now.AddMinutes(10);
        var updatedAfterDisable = await coordinator.NotifyStatusChangedAsync(CreateSampleSnapshot(), isEnabled: false);
        Assert.False(updatedAfterDisable);
        Assert.Equal(1, renderer.RenderCallCount);
        Assert.Equal(1, applier.ApplyCallCount);
    }

    [Fact]
    public async Task Coordinator_ThrottlesRapidNotificationsToTwoMinutes()
    {
        var statusPath = Path.Combine(_sandbox.RootDir, "lockscreen-status.png");
        var backupPath = Path.Combine(_sandbox.RootDir, "lockscreen-previous.jpg");
        var renderer = new SpyRenderer();
        var applier = new FakeLockScreenApplier();
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

        var coordinator = new LockScreenStatusCoordinator(
            renderer,
            applier,
            statusPath,
            backupPath,
            minRefreshInterval: TimeSpan.FromMinutes(2),
            utcNow: () => now);

        // 3 rapid calls within 2 minutes -> only 1 render/apply.
        Assert.True(await coordinator.NotifyStatusChangedAsync(CreateSampleSnapshot(), isEnabled: true));
        now = now.AddSeconds(30);
        Assert.False(await coordinator.NotifyStatusChangedAsync(CreateSampleSnapshot(), isEnabled: true));
        now = now.AddSeconds(60); // total 90s < 120s
        Assert.False(await coordinator.NotifyStatusChangedAsync(CreateSampleSnapshot(), isEnabled: true));

        Assert.Equal(1, renderer.RenderCallCount);
        Assert.Equal(1, applier.ApplyCallCount);

        // Advancing clock to >= 2 minutes triggers another render/apply.
        now = now.AddSeconds(30); // total 120s >= 120s
        Assert.True(await coordinator.NotifyStatusChangedAsync(CreateSampleSnapshot(), isEnabled: true));
        Assert.Equal(2, renderer.RenderCallCount);
        Assert.Equal(2, applier.ApplyCallCount);
    }

    [Fact]
    public async Task Coordinator_WhenDisabled_PerformsZeroRendersAndZeroApplies()
    {
        var statusPath = Path.Combine(_sandbox.RootDir, "lockscreen-status.png");
        var backupPath = Path.Combine(_sandbox.RootDir, "lockscreen-previous.jpg");
        var renderer = new SpyRenderer();
        var applier = new FakeLockScreenApplier();

        var coordinator = new LockScreenStatusCoordinator(
            renderer,
            applier,
            statusPath,
            backupPath);

        var changed = await coordinator.NotifyStatusChangedAsync(CreateSampleSnapshot(), isEnabled: false);

        Assert.False(changed);
        Assert.Equal(0, renderer.RenderCallCount);
        Assert.Equal(0, applier.ApplyCallCount);
        Assert.Equal(0, applier.BackupCallCount);
        Assert.Equal(0, applier.RestoreCallCount);
    }

    private static LockScreenStatusSnapshot CreateSampleSnapshot() =>
        new(
            [
                new LockScreenAppStatus(
                    AppKind.Classic,
                    "ChatGPT Classic",
                    "Account 1",
                    cooldownSummary: "4h 12m",
                    isActive: true),
                new LockScreenAppStatus(
                    AppKind.CodexApp,
                    "ChatGPT App",
                    "Account 2",
                    usage5hRemainingPercent: 72,
                    usage7dRemainingPercent: 91,
                    resetTimeLabel: "Resets 18:30",
                    isActive: true),
                new LockScreenAppStatus(
                    AppKind.Antigravity,
                    "Antigravity",
                    "Primary",
                    usage5hRemainingPercent: 25,
                    usage7dRemainingPercent: 8,
                    resetTimeLabel: "Resets Dec 21 17:00",
                    isActive: false)
            ],
            new DateTimeOffset(2026, 12, 18, 12, 5, 0, TimeSpan.FromHours(5.5)));

    private sealed class SpyRenderer : ILockScreenStatusRenderer
    {
        private readonly LockScreenStatusRenderer _inner = new();
        public int RenderCallCount { get; private set; }

        public void RenderToFile(LockScreenStatusSnapshot snapshot, string outputPath, int width = 1920, int height = 1200)
        {
            RenderCallCount++;
            _inner.RenderToFile(snapshot, outputPath, width, height);
        }
    }

    private sealed class FakeLockScreenApplier : ILockScreenWallpaperApplier
    {
        public int BackupCallCount { get; private set; }
        public int ApplyCallCount { get; private set; }
        public int RestoreCallCount { get; private set; }
        public string? LastRestoredPath { get; private set; }

        public Task<string?> BackupCurrentLockScreenAsync(string backupOutputPath, CancellationToken ct = default)
        {
            BackupCallCount++;
            Directory.CreateDirectory(Path.GetDirectoryName(backupOutputPath)!);
            File.WriteAllBytes(backupOutputPath, [0xFF, 0xD8, 0xFF, 0xE0]);
            return Task.FromResult<string?>(backupOutputPath);
        }

        public Task<bool> ApplyImageAsync(string imagePath, CancellationToken ct = default)
        {
            ApplyCallCount++;
            return Task.FromResult(File.Exists(imagePath));
        }

        public Task<bool> RestorePreviousAsync(string? previousImagePath, CancellationToken ct = default)
        {
            RestoreCallCount++;
            LastRestoredPath = previousImagePath;
            return Task.FromResult(!string.IsNullOrWhiteSpace(previousImagePath) && File.Exists(previousImagePath));
        }
    }
}
