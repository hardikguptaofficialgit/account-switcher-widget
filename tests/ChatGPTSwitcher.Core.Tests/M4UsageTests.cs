using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.Tests.TestDoubles;
using ChatGPTSwitcher.Core.Usage;

namespace ChatGPTSwitcher.Core.Tests;

public sealed class M4UsageTests : IDisposable
{
    private readonly TempTestSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public async Task CodexUsageProvider_ReadsLatestTokenCountFromTailAcrossMultiChunkFile()
    {
        var sessionDir = Path.Combine(_sandbox.CodexHomeDir, "sessions", "2026", "12", "18");
        Directory.CreateDirectory(sessionDir);
        var filePath = Path.Combine(sessionDir, "rollout-big.jsonl");

        // Build >150KB file so tail reader crosses multiple 64KB chunks cleanly.
        using (var writer = new StreamWriter(filePath))
        {
            await writer.WriteLineAsync("""{"type":"session_meta","payload":{"id":"sess-1","timestamp":"2026-12-18T00:00:00Z"}}""");
            await writer.WriteLineAsync("""{"type":"event_msg","payload":{"type":"token_count","rate_limits":{"primary":{"used_percent":50.0,"window_minutes":300,"resets_at":1797456684},"secondary":{"used_percent":25.0,"window_minutes":10080,"resets_at":1798025480},"plan_type":"plus"}}}""");

            var filler = new string('x', 2000);
            for (var i = 0; i < 90; i++)
            {
                await writer.WriteLineAsync($"{{\"type\":\"response_item\",\"payload\":{{\"type\":\"reasoning\",\"text\":\"{filler}\"}}}}");
            }

            // Latest token_count near tail with null rate_limits, preceded by valid non-null rate_limits.
            await writer.WriteLineAsync("""{"type":"event_msg","payload":{"type":"token_count","rate_limits":{"primary":{"used_percent":37.0,"window_minutes":300,"resets_at":1797460000},"secondary":{"used_percent":6.0,"window_minutes":10080,"resets_at":1798030000},"plan_type":"team"}}}""");
            await writer.WriteLineAsync("""{"type":"event_msg","payload":{"type":"token_count","rate_limits":null}}""");
        }

        var now = new DateTimeOffset(2026, 12, 18, 4, 0, 0, TimeSpan.Zero);
        var provider = new CodexUsageProvider(_sandbox.CodexHomeDir, () => now);
        var snapshot = await provider.GetUsageAsync();

        Assert.True(snapshot.IsAvailable);
        Assert.Equal(63.0, snapshot.FiveHourRemainingPercent);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797460000), snapshot.FiveHourResetUtc);
        Assert.Equal(94.0, snapshot.WeeklyRemainingPercent);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798030000), snapshot.WeeklyResetUtc);
        Assert.Equal("team", snapshot.PlanType);
    }

    [Fact]
    public async Task CodexUsageProvider_ClampsOutOfRangePercentages()
    {
        var sessionDir = Path.Combine(_sandbox.CodexHomeDir, "sessions");
        Directory.CreateDirectory(sessionDir);
        File.WriteAllText(
            Path.Combine(sessionDir, "rollout-clamp.jsonl"),
            """{"type":"event_msg","payload":{"type":"token_count","rate_limits":{"primary":{"used_percent":120.0,"window_minutes":300,"resets_at":1797460000},"secondary":{"used_percent":-5.0,"window_minutes":10080,"resets_at":1798030000}}}}""" + "\n");

        var provider = new CodexUsageProvider(_sandbox.CodexHomeDir);
        var snapshot = await provider.GetUsageAsync();

        Assert.True(snapshot.IsAvailable);
        Assert.Equal(0.0, snapshot.FiveHourRemainingPercent);
        Assert.Equal(100.0, snapshot.WeeklyRemainingPercent);
    }

    [Fact]
    public async Task AntigravityUsageProvider_ParsesTabOutputAndRespectsThrottle()
    {
        var fakeRunner = new FakeAgyUsageRunner
        {
            Output = "Gemini Models\tWeekly Limit Remaining\t86%\t2026-12-21T17:05:55Z\n" +
                     "Gemini Models\tFive Hour Limit Remaining\t95%\t2026-12-18T03:14:02Z\n"
        };

        var now = new DateTimeOffset(2026, 12, 18, 2, 0, 0, TimeSpan.Zero);
        var provider = new AntigravityUsageProvider(fakeRunner, () => now, TimeSpan.FromSeconds(60));

        var first = await provider.GetUsageAsync();
        Assert.True(first.IsAvailable);
        Assert.Equal(95.0, first.FiveHourRemainingPercent);
        Assert.Equal(DateTimeOffset.Parse("2026-12-18T03:14:02Z"), first.FiveHourResetUtc);
        Assert.Equal(86.0, first.WeeklyRemainingPercent);
        Assert.Equal(DateTimeOffset.Parse("2026-12-21T17:05:55Z"), first.WeeklyResetUtc);
        Assert.Equal(1, fakeRunner.CallCount);

        // Within 60s -> throttled, returns cached without calling runner.
        now = now.AddSeconds(30);
        fakeRunner.Output = "Gemini Models\tFive Hour Limit Remaining\t50%\t2026-12-18T03:14:02Z\n";
        var throttled = await provider.GetUsageAsync();
        Assert.Equal(1, fakeRunner.CallCount);
        Assert.Equal(95.0, throttled.FiveHourRemainingPercent);

        // Force refresh bypasses throttle.
        var forced = await provider.GetUsageAsync(forceRefresh: true);
        Assert.Equal(2, fakeRunner.CallCount);
        Assert.Equal(50.0, forced.FiveHourRemainingPercent);
    }

    [Fact]
    public async Task ClassicUsageProvider_ReturnsUnavailableFallback()
    {
        var provider = new ClassicUsageProvider();
        var snapshot = await provider.GetUsageAsync();
        Assert.False(snapshot.IsAvailable);
        Assert.Null(snapshot.FiveHourRemainingPercent);
        Assert.Null(snapshot.WeeklyRemainingPercent);
    }

    [Fact]
    public void UsageCacheStore_PersistsPerAppAndAccountAtomically()
    {
        var cacheStore = new UsageCacheStore(_sandbox.ConfigRootDir);
        var snapshot = new UsageSnapshot
        {
            FiveHourRemainingPercent = 72,
            FiveHourResetUtc = new DateTimeOffset(2026, 12, 18, 8, 43, 0, TimeSpan.Zero),
            WeeklyRemainingPercent = 91,
            WeeklyResetUtc = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero),
            PlanType = "team",
            CapturedAtUtc = new DateTimeOffset(2026, 12, 18, 4, 0, 0, TimeSpan.Zero),
            Source = "codex/sessions",
            IsAvailable = true
        };

        cacheStore.Set(AppKind.CodexApp, "account2", snapshot);

        var reloaded = new UsageCacheStore(_sandbox.ConfigRootDir).Get(AppKind.CodexApp, "account2");
        Assert.NotNull(reloaded);
        Assert.True(reloaded.IsAvailable);
        Assert.Equal(72, reloaded.FiveHourRemainingPercent);
        Assert.Equal(91, reloaded.WeeklyRemainingPercent);
        Assert.Equal("team", reloaded.PlanType);
    }

    private sealed class FakeAgyUsageRunner : IAgyUsageRunner
    {
        public string? Output { get; set; }
        public int CallCount { get; private set; }

        public Task<string?> RunUsageAsync(CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(Output);
        }
    }
}
