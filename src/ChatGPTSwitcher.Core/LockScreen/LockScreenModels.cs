using System.Text.RegularExpressions;
using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.LockScreen;

/// <summary>
/// Privacy sanitizer ensuring no email addresses or '@' domains ever appear on the lock screen.
/// </summary>
public static partial class LockScreenPrivacy
{
    public const string DefaultFallbackLabel = "Active Account";

    public static string SanitizeDisplayLabel(string? name, string? fallback = null)
    {
        var candidate = SanitizeCandidate(name);
        if (!string.IsNullOrWhiteSpace(candidate))
        {
            return candidate;
        }

        var safeFallback = SanitizeCandidate(fallback);
        if (!string.IsNullOrWhiteSpace(safeFallback))
        {
            return safeFallback;
        }

        return DefaultFallbackLabel;
    }

    private static string? SanitizeCandidate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (!trimmed.Contains('@'))
        {
            return trimmed;
        }

        // Remove any embedded email token (e.g. "Work (user@example.com)") first.
        var withoutEmbeddedEmails = EmbeddedEmailRegex().Replace(trimmed, " ");
        var cleaned = withoutEmbeddedEmails
            .Replace("()", string.Empty, StringComparison.Ordinal)
            .Replace("<>", string.Empty, StringComparison.Ordinal)
            .Replace("[]", string.Empty, StringComparison.Ordinal)
            .Trim(' ', '\t', '(', ')', '<', '>', '[', ']', ',', ';', '-', ':');

        cleaned = MultiSpaceRegex().Replace(cleaned, " ").Trim();
        if (!string.IsNullOrWhiteSpace(cleaned) && !cleaned.Contains('@'))
        {
            return cleaned;
        }

        // Otherwise strip from '@' onward (e.g. "alice@example.com" -> "alice").
        var atIndex = trimmed.IndexOf('@');
        if (atIndex > 0)
        {
            var localPart = trimmed[..atIndex].Trim(' ', '\t', '(', '<', '[', '"', '\'');
            if (!string.IsNullOrWhiteSpace(localPart) && !localPart.Contains('@'))
            {
                return localPart;
            }
        }

        return null;
    }

    [GeneratedRegex(@"\S*@\S*", RegexOptions.Compiled)]
    private static partial Regex EmbeddedEmailRegex();

    [GeneratedRegex(@"\s{2,}", RegexOptions.Compiled)]
    private static partial Regex MultiSpaceRegex();
}

/// <summary>
/// Sanitized per-app status rendered onto the lock-screen wallpaper.
/// </summary>
public sealed record LockScreenAppStatus
{
    public LockScreenAppStatus(
        AppKind appKind,
        string appDisplayName,
        string? displayLabel,
        int? usage5hRemainingPercent = null,
        int? usage7dRemainingPercent = null,
        string? cooldownSummary = null,
        string? resetTimeLabel = null,
        bool isActive = false)
    {
        AppKind = appKind;
        AppDisplayName = string.IsNullOrWhiteSpace(appDisplayName) ? appKind.ToString() : appDisplayName.Trim();
        DisplayLabel = LockScreenPrivacy.SanitizeDisplayLabel(displayLabel);
        Usage5hRemainingPercent = usage5hRemainingPercent is { } fh ? Math.Clamp(fh, 0, 100) : null;
        Usage7dRemainingPercent = usage7dRemainingPercent is { } wk ? Math.Clamp(wk, 0, 100) : null;
        CooldownSummary = string.IsNullOrWhiteSpace(cooldownSummary) ? null : cooldownSummary.Trim();
        ResetTimeLabel = string.IsNullOrWhiteSpace(resetTimeLabel) ? null : resetTimeLabel.Trim();
        IsActive = isActive;
    }

    public AppKind AppKind { get; init; }
    public string AppDisplayName { get; init; }
    public string DisplayLabel { get; init; }
    public int? Usage5hRemainingPercent { get; init; }
    public int? Usage7dRemainingPercent { get; init; }
    public string? CooldownSummary { get; init; }
    public string? ResetTimeLabel { get; init; }
    public bool IsActive { get; init; }
}

/// <summary>
/// Full snapshot of all tracked apps rendered to the lock-screen wallpaper.
/// </summary>
public sealed record LockScreenStatusSnapshot(
    IReadOnlyList<LockScreenAppStatus> Apps,
    DateTimeOffset UpdatedAtLocal);
