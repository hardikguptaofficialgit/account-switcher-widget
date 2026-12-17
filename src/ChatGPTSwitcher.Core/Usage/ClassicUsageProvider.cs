using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.Usage;

/// <summary>
/// ChatGPT Classic usage is server-side only; reports clean unavailable fallback (no fake numbers).
/// </summary>
public sealed class ClassicUsageProvider : IUsageProvider
{
    private readonly Func<DateTimeOffset> _utcNow;

    public ClassicUsageProvider(Func<DateTimeOffset>? utcNow = null)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public AppKind App => AppKind.Classic;

    public Task<UsageSnapshot> GetUsageAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new UsageSnapshot
        {
            IsAvailable = false,
            CapturedAtUtc = _utcNow().ToUniversalTime(),
            Source = "Manual / no local usage"
        });
}
