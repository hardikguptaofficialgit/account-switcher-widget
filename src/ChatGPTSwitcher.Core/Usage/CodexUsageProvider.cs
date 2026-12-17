using System.Text;
using System.Text.Json;
using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.Usage;

/// <summary>
/// Reads latest token_count rate_limits from the newest Codex session JSONL files
/// by scanning from the tail so huge (150MB+) files remain fast and low-memory.
/// </summary>
public sealed class CodexUsageProvider : IUsageProvider
{
    private const int MaxFilesToScan = 10;
    private const int TailChunkBytes = 64 * 1024;

    private readonly string _codexHomeDir;
    private readonly Func<DateTimeOffset> _utcNow;

    public CodexUsageProvider(
        string? codexHomeDir = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _codexHomeDir = !string.IsNullOrWhiteSpace(codexHomeDir)
            ? codexHomeDir
            : AppDefinitions.CreateDefault()[AppKind.CodexApp].LiveDirs
                .First(d => d.SlotKey == AppDefinitions.CodexHomeSlotKey).Path;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public AppKind App => AppKind.CodexApp;

    public Task<UsageSnapshot> GetUsageAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = _utcNow().ToUniversalTime();
        var sessionsDir = Path.Combine(_codexHomeDir, "sessions");
        if (!Directory.Exists(sessionsDir))
        {
            return Task.FromResult(Unavailable(now));
        }

        try
        {
            var newestFiles = new DirectoryInfo(sessionsDir)
                .EnumerateFiles("*.jsonl", SearchOption.AllDirectories)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(MaxFilesToScan);

            foreach (var file in newestFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var parsed = TryReadLatestRateLimitsFromTail(file.FullName, now);
                if (parsed is not null)
                {
                    return Task.FromResult(parsed);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Strictly best-effort.
        }

        return Task.FromResult(Unavailable(now));
    }

    internal static UsageSnapshot? TryReadLatestRateLimitsFromTail(string filePath, DateTimeOffset capturedAtUtc)
    {
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            foreach (var line in ReadLinesFromTail(stream))
            {
                if (string.IsNullOrWhiteSpace(line) ||
                    !line.Contains("\"token_count\"", StringComparison.Ordinal) ||
                    !line.Contains("\"rate_limits\"", StringComparison.Ordinal))
                {
                    continue;
                }

                var snapshot = TryParseRateLimitsLine(line, capturedAtUtc);
                if (snapshot is not null)
                {
                    return snapshot;
                }
            }
        }
        catch
        {
            // Ignore locked/corrupt session files.
        }

        return null;
    }

    internal static UsageSnapshot? TryParseRateLimitsLine(string jsonLine, DateTimeOffset capturedAtUtc)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!root.TryGetProperty("type", out var typeProp) ||
                !string.Equals(typeProp.GetString(), "event_msg", StringComparison.Ordinal))
            {
                return null;
            }

            if (!root.TryGetProperty("payload", out var payload) ||
                payload.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!payload.TryGetProperty("type", out var payloadType) ||
                !string.Equals(payloadType.GetString(), "token_count", StringComparison.Ordinal))
            {
                return null;
            }

            if (!payload.TryGetProperty("rate_limits", out var rateLimits) ||
                rateLimits.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? planType = null;
            if (rateLimits.TryGetProperty("plan_type", out var planProp) &&
                planProp.ValueKind == JsonValueKind.String)
            {
                planType = planProp.GetString();
            }

            double? fiveHourRemaining = null;
            DateTimeOffset? fiveHourReset = null;
            double? weeklyRemaining = null;
            DateTimeOffset? weeklyReset = null;

            if (rateLimits.TryGetProperty("primary", out var primary) &&
                primary.ValueKind == JsonValueKind.Object)
            {
                AssignWindow(primary, defaultIsWeekly: false, ref fiveHourRemaining, ref fiveHourReset, ref weeklyRemaining, ref weeklyReset);
            }

            if (rateLimits.TryGetProperty("secondary", out var secondary) &&
                secondary.ValueKind == JsonValueKind.Object)
            {
                AssignWindow(secondary, defaultIsWeekly: true, ref fiveHourRemaining, ref fiveHourReset, ref weeklyRemaining, ref weeklyReset);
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
                PlanType = string.IsNullOrWhiteSpace(planType) ? null : planType.Trim(),
                CapturedAtUtc = capturedAtUtc,
                Source = "codex/sessions",
                IsAvailable = true
            };
        }
        catch
        {
            return null;
        }
    }

    private static void AssignWindow(
        JsonElement window,
        bool defaultIsWeekly,
        ref double? fiveHourRemaining,
        ref DateTimeOffset? fiveHourReset,
        ref double? weeklyRemaining,
        ref DateTimeOffset? weeklyReset)
    {
        if (!window.TryGetProperty("used_percent", out var usedProp) ||
            !TryGetDouble(usedProp, out var usedPercent))
        {
            return;
        }

        var remaining = Math.Clamp(100.0 - usedPercent, 0.0, 100.0);

        DateTimeOffset? resetsAt = null;
        if (window.TryGetProperty("resets_at", out var resetsProp) &&
            TryGetInt64(resetsProp, out var unixSeconds) &&
            unixSeconds > 0)
        {
            resetsAt = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
        }

        var isWeekly = defaultIsWeekly;
        if (window.TryGetProperty("window_minutes", out var winProp) &&
            TryGetInt64(winProp, out var windowMinutes))
        {
            if (windowMinutes <= 600)
            {
                isWeekly = false;
            }
            else if (windowMinutes >= 1440)
            {
                isWeekly = true;
            }
        }

        if (isWeekly)
        {
            weeklyRemaining = remaining;
            weeklyReset = resetsAt;
        }
        else
        {
            fiveHourRemaining = remaining;
            fiveHourReset = resetsAt;
        }
    }

    private static bool TryGetDouble(JsonElement el, out double value)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryGetInt64(JsonElement el, out long value)
    {
        if (el.ValueKind == JsonValueKind.Number)
        {
            if (el.TryGetInt64(out value))
            {
                return true;
            }

            if (el.TryGetDouble(out var dbl))
            {
                value = (long)dbl;
                return true;
            }
        }

        value = 0;
        return false;
    }

    internal static IEnumerable<string> ReadLinesFromTail(Stream stream)
    {
        var position = stream.Length;
        if (position == 0)
        {
            yield break;
        }

        var buffer = new byte[TailChunkBytes];
        // Accumulated bytes belonging to the prefix of the line continuing into the next chunk toward EOF.
        var carry = new List<byte>();

        while (position > 0)
        {
            var toRead = (int)Math.Min(TailChunkBytes, position);
            position -= toRead;
            stream.Seek(position, SeekOrigin.Begin);

            var readTotal = 0;
            while (readTotal < toRead)
            {
                var n = stream.Read(buffer, readTotal, toRead - readTotal);
                if (n <= 0)
                {
                    break;
                }

                readTotal += n;
            }

            var segmentEnd = readTotal;
            for (var i = readTotal - 1; i >= 0; i--)
            {
                if (buffer[i] == (byte)'\n')
                {
                    var sliceStart = i + 1;
                    var sliceLen = segmentEnd - sliceStart;
                    if (sliceLen > 0 || carry.Count > 0)
                    {
                        yield return DecodeReverseCombinedLine(buffer, sliceStart, sliceLen, carry);
                        carry.Clear();
                    }

                    segmentEnd = i;
                }
            }

            // Remaining bytes [0..segmentEnd) belong to a line spanning across the chunk boundary.
            if (segmentEnd > 0)
            {
                // Store reversed so appending further earlier chunks stays O(n) without front-insert shifting.
                for (var j = segmentEnd - 1; j >= 0; j--)
                {
                    carry.Add(buffer[j]);
                }
            }
        }

        if (carry.Count > 0)
        {
            carry.Reverse();
            var bytes = carry.ToArray();
            yield return Encoding.UTF8.GetString(bytes).TrimEnd('\r');
        }
    }

    private static string DecodeReverseCombinedLine(byte[] chunk, int start, int length, List<byte> reversedCarry)
    {
        if (reversedCarry.Count == 0)
        {
            return Encoding.UTF8.GetString(chunk, start, length).TrimEnd('\r');
        }

        var combined = new byte[length + reversedCarry.Count];
        if (length > 0)
        {
            Buffer.BlockCopy(chunk, start, combined, 0, length);
        }

        // reversedCarry holds bytes from earlier-processed (closer to EOF) chunks in reverse order.
        for (var i = 0; i < reversedCarry.Count; i++)
        {
            combined[length + i] = reversedCarry[reversedCarry.Count - 1 - i];
        }

        return Encoding.UTF8.GetString(combined).TrimEnd('\r');
    }

    private static UsageSnapshot Unavailable(DateTimeOffset now) => new()
    {
        IsAvailable = false,
        CapturedAtUtc = now,
        Source = "codex/sessions"
    };
}
