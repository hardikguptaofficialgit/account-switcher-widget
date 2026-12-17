using System.Globalization;
using System.Text;
using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.Conversations;

/// <summary>
/// Renders conversations to clean Markdown files under
/// &lt;exportRoot&gt;\&lt;app&gt;\&lt;accountSlug&gt;\YYYY-MM-DD-&lt;sanitized-title&gt;-&lt;shortId&gt;.md.
/// </summary>
public sealed class MarkdownConversationExporter
{
    public static string GetDefaultExportRoot() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "AccountSwitcherExports");

    public string ExportToFile(
        ConversationDetail detail,
        string exportRoot,
        string? accountSlug,
        string? accountDisplayLabel = null)
    {
        ArgumentNullException.ThrowIfNull(detail);
        ArgumentException.ThrowIfNullOrWhiteSpace(exportRoot);

        var filePath = BuildExportFilePath(exportRoot, detail.Summary.App, accountSlug, detail.Summary);
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var markdown = RenderMarkdown(detail, accountDisplayLabel ?? accountSlug);
        File.WriteAllText(filePath, markdown, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return filePath;
    }

    public string BuildExportFilePath(
        string exportRoot,
        AppKind app,
        string? accountSlug,
        ConversationSummary summary)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportRoot);
        ArgumentNullException.ThrowIfNull(summary);

        var appFolder = GetAppSlug(app);
        var accountFolder = SanitizeSlug(accountSlug, fallback: "default", maxLength: 40);
        var datePrefix = summary.TimestampUtc == default
            ? "unknown-date"
            : summary.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var sanitizedTitle = SanitizeTitleForFilename(summary.Title);
        var shortId = BuildShortId(summary.Id);

        var fileName = $"{datePrefix}-{sanitizedTitle}-{shortId}.md";
        return Path.Combine(exportRoot, appFolder, accountFolder, fileName);
    }

    public static string RenderMarkdown(ConversationDetail detail, string? accountLabel = null)
    {
        ArgumentNullException.ThrowIfNull(detail);

        var summary = detail.Summary;
        var title = string.IsNullOrWhiteSpace(summary.Title) ? "Untitled Conversation" : summary.Title.Trim();
        var account = string.IsNullOrWhiteSpace(accountLabel)
            ? (string.IsNullOrWhiteSpace(summary.AccountHint) ? "default" : summary.AccountHint.Trim())
            : accountLabel.Trim();
        var dateIso = summary.TimestampUtc == default
            ? string.Empty
            : summary.TimestampUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.Append("title: ").AppendLine(YamlEscape(title));
        sb.Append("id: ").AppendLine(YamlEscape(summary.Id));
        sb.Append("app: ").AppendLine(YamlEscape(GetAppDisplayName(summary.App)));
        sb.Append("account: ").AppendLine(YamlEscape(account));
        if (!string.IsNullOrEmpty(dateIso))
        {
            sb.Append("date: ").AppendLine(YamlEscape(dateIso));
        }
        if (!string.IsNullOrWhiteSpace(summary.WorkspaceOrCwd))
        {
            sb.Append("workspace: ").AppendLine(YamlEscape(summary.WorkspaceOrCwd));
        }
        sb.Append("turns: ").AppendLine(detail.Turns.Count.ToString(CultureInfo.InvariantCulture));
        sb.AppendLine("---");
        sb.AppendLine();
        sb.Append("# ").AppendLine(title);
        sb.AppendLine();
        sb.Append("- **App:** ").AppendLine(GetAppDisplayName(summary.App));
        sb.Append("- **Account:** ").AppendLine(account);
        if (!string.IsNullOrEmpty(dateIso))
        {
            sb.Append("- **Date:** ").AppendLine(dateIso);
        }
        if (!string.IsNullOrWhiteSpace(summary.WorkspaceOrCwd))
        {
            sb.Append("- **Workspace / CWD:** `").Append(summary.WorkspaceOrCwd).AppendLine("`");
        }
        sb.Append("- **Session ID:** `").Append(summary.Id).AppendLine("`");
        sb.AppendLine();

        if (detail.Turns.Count == 0 && !string.IsNullOrWhiteSpace(summary.Preview))
        {
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine("## Summary");
            sb.AppendLine();
            sb.AppendLine(summary.Preview.Trim());
            sb.AppendLine();
            return sb.ToString();
        }

        foreach (var turn in detail.Turns)
        {
            if (string.IsNullOrWhiteSpace(turn.Content))
            {
                continue;
            }

            sb.AppendLine("---");
            sb.AppendLine();
            sb.Append("## ").AppendLine(NormalizeRoleHeading(turn.Role));
            sb.AppendLine();
            sb.AppendLine(turn.Content.Trim());
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static string SanitizeTitleForFilename(string? title) =>
        SanitizeSlug(title, fallback: "untitled", maxLength: 60);

    public static string SanitizeSlug(string? value, string fallback = "item", int maxLength = 48)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var invalidChars = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(Math.Min(value.Length, maxLength));
        var pendingDash = false;

        foreach (var ch in value.Trim().ToLowerInvariant())
        {
            if (sb.Length >= maxLength)
            {
                break;
            }

            if (char.IsControl(ch) || invalidChars.Contains(ch))
            {
                pendingDash = true;
                continue;
            }

            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
            {
                if (pendingDash && sb.Length > 0)
                {
                    sb.Append('-');
                    if (sb.Length >= maxLength)
                    {
                        break;
                    }
                }

                sb.Append(ch);
                pendingDash = false;
            }
            else if (char.IsWhiteSpace(ch) || ch == '-' || ch == '_' || ch == '.')
            {
                pendingDash = true;
            }
            else
            {
                pendingDash = true;
            }
        }

        var result = sb.ToString().Trim('-');
        return string.IsNullOrEmpty(result) ? fallback : result;
    }

    private static string BuildShortId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return "session";
        }

        var sb = new StringBuilder(8);
        foreach (var ch in id)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                if (sb.Length == 8)
                {
                    break;
                }
            }
        }

        return sb.Length > 0 ? sb.ToString() : "session";
    }

    private static string GetAppSlug(AppKind app) => app switch
    {
        AppKind.Classic => "chatgpt-classic",
        AppKind.CodexApp => "chatgpt-app",
        AppKind.Antigravity => "antigravity",
        _ => "app"
    };

    private static string GetAppDisplayName(AppKind app) => app switch
    {
        AppKind.Classic => "ChatGPT Classic",
        AppKind.CodexApp => "ChatGPT App",
        AppKind.Antigravity => "Antigravity",
        _ => app.ToString()
    };

    private static string NormalizeRoleHeading(string role)
    {
        if (string.Equals(role, "user", StringComparison.OrdinalIgnoreCase))
        {
            return "User";
        }

        if (string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase))
        {
            return "Assistant";
        }

        return string.IsNullOrWhiteSpace(role) ? "Message" : role.Trim();
    }

    private static string YamlEscape(string value)
    {
        var escaped = value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);
        return $"\"{escaped}\"";
    }
}
