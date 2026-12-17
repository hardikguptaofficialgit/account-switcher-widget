using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.Usage;

/// <summary>
/// Quota/usage snapshot for an app or cached account.
/// </summary>
public sealed class UsageSnapshot
{
    public double? FiveHourRemainingPercent { get; init; }
    public DateTimeOffset? FiveHourResetUtc { get; init; }
    public double? WeeklyRemainingPercent { get; init; }
    public DateTimeOffset? WeeklyResetUtc { get; init; }
    public string? PlanType { get; init; }
    public DateTimeOffset CapturedAtUtc { get; init; }
    public string Source { get; init; } = string.Empty;
    public bool IsAvailable { get; init; }
}

/// <summary>
/// Reads live usage metrics for a given application.
/// </summary>
public interface IUsageProvider
{
    AppKind App { get; }

    Task<UsageSnapshot> GetUsageAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Abstraction for running `agy usage` so tests can supply mock stdout without launching agy.
/// </summary>
public interface IAgyUsageRunner
{
    Task<string?> RunUsageAsync(CancellationToken cancellationToken = default);
}
