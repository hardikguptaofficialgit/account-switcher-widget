using System.Diagnostics;
using System.Globalization;
using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.Usage;

/// <summary>
/// Runs `agy usage` with a bounded timeout and captures stdout without creating a console window.
/// </summary>
public sealed class ProcessAgyUsageRunner : IAgyUsageRunner
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private readonly string _agyExecutable;
    private readonly TimeSpan _timeout;

    public ProcessAgyUsageRunner(string? agyExecutable = null, TimeSpan? timeout = null)
    {
        _agyExecutable = !string.IsNullOrWhiteSpace(agyExecutable)
            ? agyExecutable
            : ResolveAgyExecutable();
        _timeout = timeout ?? DefaultTimeout;
    }

    public async Task<string?> RunUsageAsync(CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_timeout);

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _agyExecutable,
                Arguments = "usage",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process is null)
            {
                return null;
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(cts.Token);

            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);

            return process.ExitCode == 0 ? stdout : null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static string ResolveAgyExecutable()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var defaultPath = Path.Combine(localAppData, "agy", "bin", "agy.exe");
        return File.Exists(defaultPath) ? defaultPath : "agy";
    }
}

/// <summary>
/// Parses `agy usage` tab-separated output and throttles automatic refreshes to at most once per 60s.
/// </summary>
public sealed class AntigravityUsageProvider : IUsageProvider
{
    public static readonly TimeSpan DefaultMinAutoInterval = TimeSpan.FromSeconds(60);

    private readonly IAgyUsageRunner _runner;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly TimeSpan _minAutoInterval;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset? _lastAttemptUtc;
    private UsageSnapshot? _lastSnapshot;

    public AntigravityUsageProvider(
        IAgyUsageRunner? runner = null,
        Func<DateTimeOffset>? utcNow = null,
        TimeSpan? minAutoInterval = null)
    {
        _runner = runner ?? new ProcessAgyUsageRunner();
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _minAutoInterval = minAutoInterval ?? DefaultMinAutoInterval;
    }

    public AppKind App => AppKind.Antigravity;

    public Task<UsageSnapshot> GetUsageAsync(CancellationToken cancellationToken = default) =>
        GetUsageAsync(forceRefresh: false, cancellationToken);

    public async Task<UsageSnapshot> GetUsageAsync(bool forceRefresh, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _utcNow().ToUniversalTime();
            if (!forceRefresh &&
                _lastAttemptUtc is { } lastAttempt &&
                now - lastAttempt < _minAutoInterval &&
                _lastSnapshot is not null)
            {
                return _lastSnapshot;
            }

            _lastAttemptUtc = now;
            var stdout = await _runner.RunUsageAsync(cancellationToken).ConfigureAwait(false);
            var parsed = ParseAgyUsageOutput(stdout, now);
            if (parsed is not null)
            {
                _lastSnapshot = parsed;
                return parsed;
            }

            if (_lastSnapshot is { IsAvailable: true })
            {
                return _lastSnapshot;
            }

            var unavailable = new UsageSnapshot
            {
                IsAvailable = false,
                CapturedAtUtc = now,
                Source = "agy usage"
            };
            _lastSnapshot = unavailable;
            return unavailable;
        }
        finally
        {
            _gate.Release();
        }
    }

    public static UsageSnapshot? ParseAgyUsageOutput(string? stdout, DateTimeOffset capturedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return null;
        }

        double? fiveHourRemaining = null;
        DateTimeOffset? fiveHourReset = null;
        double? weeklyRemaining = null;
        DateTimeOffset? weeklyReset = null;

        var lines = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var cols = rawLine.Split('\t');
            if (cols.Length < 3)
            {
                continue;
            }

            var label = cols[1].Trim();
            var pctText = cols[2].Trim().TrimEnd('%');
            if (!double.TryParse(pctText, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
            {
                continue;
            }

            pct = Math.Clamp(pct, 0.0, 100.0);

            DateTimeOffset? resetUtc = null;
            if (cols.Length >= 4 &&
                DateTimeOffset.TryParse(
                    cols[3].Trim(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsedReset))
            {
                resetUtc = parsedReset;
            }

            if (label.Contains("Five Hour", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("5 Hour", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("5h", StringComparison.OrdinalIgnoreCase))
            {
                if (fiveHourRemaining is null || pct < fiveHourRemaining.Value)
                {
                    fiveHourRemaining = pct;
                    fiveHourReset = resetUtc;
                }
            }
            else if (label.Contains("Weekly", StringComparison.OrdinalIgnoreCase) ||
                     label.Contains("7d", StringComparison.OrdinalIgnoreCase))
            {
                if (weeklyRemaining is null || pct < weeklyRemaining.Value)
                {
                    weeklyRemaining = pct;
                    weeklyReset = resetUtc;
                }
            }
        }

        if (fiveHourRemaining is null && weeklyRemaining is null)
        {
            return null;
        }

        return new UsageSnapshot
        {
            FiveHourRemainingPercent = fiveHourRemaining,
            FiveHourResetUtc = fiveHourReset,
            WeeklyRemainingPercent = weeklyRemaining,
            WeeklyResetUtc = weeklyReset,
            PlanType = null,
            CapturedAtUtc = capturedAtUtc,
            Source = "agy usage",
            IsAvailable = true
        };
    }
}
