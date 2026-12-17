using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.Conversations;

public sealed record ChatGptImportResult(
    int ConversationsParsed,
    int FilesExported,
    IReadOnlyList<string> OutputFiles);

/// <summary>
/// Parses OpenAI's official ChatGPT export (.zip containing conversations.json, or conversations.json directly)
/// by walking the mapping tree from current_node back to root, then exports Markdown files.
/// </summary>
public sealed class ChatGptExportImporter
{
    public const string ChatGptDataControlsUrl = "https://chatgpt.com/#settings/DataControls";

    private readonly MarkdownConversationExporter _exporter;

    public ChatGptExportImporter(MarkdownConversationExporter? exporter = null)
    {
        _exporter = exporter ?? new MarkdownConversationExporter();
    }

    public ChatGptImportResult ImportFromFile(
        string sourcePath,
        string exportRoot,
        AppKind app = AppKind.Classic,
        string? accountSlug = null,
        string? accountDisplayLabel = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(exportRoot);

        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("Export file not found.", sourcePath);
        }

        IReadOnlyList<ConversationDetail> parsed;
        if (sourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.OpenRead(sourcePath);
            var entry = archive.Entries.FirstOrDefault(e =>
                            string.Equals(e.Name, "conversations.json", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException("ZIP archive does not contain conversations.json.");
            using var stream = entry.Open();
            parsed = ParseConversationsJson(stream, app);
        }
        else
        {
            using var stream = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            parsed = ParseConversationsJson(stream, app);
        }

        var outputFiles = new List<string>(parsed.Count);
        foreach (var detail in parsed)
        {
            var exportedPath = _exporter.ExportToFile(
                detail,
                exportRoot,
                accountSlug ?? "imported",
                accountDisplayLabel);
            outputFiles.Add(exportedPath);
        }

        return new ChatGptImportResult(parsed.Count, outputFiles.Count, outputFiles);
    }

    public static IReadOnlyList<ConversationDetail> ParseConversationsJson(
        Stream jsonStream,
        AppKind app = AppKind.Classic)
    {
        ArgumentNullException.ThrowIfNull(jsonStream);

        using var doc = JsonDocument.Parse(jsonStream);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("conversations.json root must be a JSON array.");
        }

        var results = new List<ConversationDetail>();
        var index = 0;
        foreach (var conv in doc.RootElement.EnumerateArray())
        {
            index++;
            if (conv.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var detail = ParseConversationObject(conv, app, index);
            if (detail is not null)
            {
                results.Add(detail);
            }
        }

        return results;
    }

    private static ConversationDetail? ParseConversationObject(JsonElement conv, AppKind app, int fallbackIndex)
    {
        var id = GetOptionalString(conv, "id")
                 ?? GetOptionalString(conv, "conversation_id")
                 ?? $"conv-{fallbackIndex}";
        var title = GetOptionalString(conv, "title") ?? "Untitled Conversation";
        var createTime = GetOptionalUnixTimestamp(conv, "create_time");
        var updateTime = GetOptionalUnixTimestamp(conv, "update_time") ?? createTime ?? DateTimeOffset.MinValue;

        if (!conv.TryGetProperty("mapping", out var mapping) || mapping.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var nodes = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var prop in mapping.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Object)
            {
                nodes[prop.Name] = prop.Value;
            }
        }

        if (nodes.Count == 0)
        {
            return null;
        }

        var startNodeId = GetOptionalString(conv, "current_node");
        if (string.IsNullOrEmpty(startNodeId) || !nodes.ContainsKey(startNodeId))
        {
            startNodeId = FindFallbackLeafNodeId(nodes);
        }

        if (string.IsNullOrEmpty(startNodeId))
        {
            return null;
        }

        // Walk current_node -> parent chain to root, then reverse.
        var chain = new List<JsonElement>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var cursor = startNodeId;
        while (!string.IsNullOrEmpty(cursor) &&
               visited.Add(cursor) &&
               nodes.TryGetValue(cursor, out var node))
        {
            chain.Add(node);
            cursor = GetOptionalString(node, "parent");
        }

        chain.Reverse();

        var turns = new List<ConversationTurn>();
        foreach (var node in chain)
        {
            if (!node.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (IsVisuallyHidden(msg))
            {
                continue;
            }

            string? role = null;
            if (msg.TryGetProperty("author", out var author) && author.ValueKind == JsonValueKind.Object)
            {
                role = GetOptionalString(author, "role");
            }

            if (!string.Equals(role, "user", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = ExtractMessageContent(msg);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            var msgTs = GetOptionalUnixTimestamp(msg, "create_time");
            var normalizedRole = string.Equals(role, "user", StringComparison.OrdinalIgnoreCase)
                ? "User"
                : "Assistant";
            turns.Add(new ConversationTurn(normalizedRole, text.Trim(), msgTs));
        }

        var previewSource = turns.FirstOrDefault(t => t.Role == "User")?.Content ?? string.Empty;
        var preview = previewSource.Length <= 180
            ? previewSource.Replace("\r", " ").Replace("\n", " ").Trim()
            : previewSource[..179].Replace("\r", " ").Replace("\n", " ").TrimEnd() + "…";

        var summary = new ConversationSummary(
            Id: id,
            App: app,
            Title: title,
            Preview: preview,
            TimestampUtc: updateTime,
            MessageCount: turns.Count);

        return new ConversationDetail(summary, turns);
    }

    private static string? FindFallbackLeafNodeId(Dictionary<string, JsonElement> nodes)
    {
        var hasChildren = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in nodes.Values)
        {
            if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                if (children.GetArrayLength() > 0 && node.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String)
                {
                    hasChildren.Add(idProp.GetString()!);
                }
            }
        }

        string? bestId = null;
        var bestTs = double.MinValue;
        foreach (var (id, node) in nodes)
        {
            if (hasChildren.Contains(id))
            {
                continue;
            }

            var ts = 0.0;
            if (node.TryGetProperty("message", out var msg) &&
                msg.ValueKind == JsonValueKind.Object &&
                msg.TryGetProperty("create_time", out var ct) &&
                ct.ValueKind == JsonValueKind.Number &&
                ct.TryGetDouble(out var parsed))
            {
                ts = parsed;
            }

            if (bestId is null || ts >= bestTs)
            {
                bestId = id;
                bestTs = ts;
            }
        }

        return bestId ?? nodes.Keys.FirstOrDefault();
    }

    private static bool IsVisuallyHidden(JsonElement msg)
    {
        if (msg.TryGetProperty("metadata", out var meta) &&
            meta.ValueKind == JsonValueKind.Object &&
            meta.TryGetProperty("is_visually_hidden_from_conversation", out var hidden) &&
            hidden.ValueKind == JsonValueKind.True)
        {
            return true;
        }

        return false;
    }

    private static string? ExtractMessageContent(JsonElement msg)
    {
        if (!msg.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (content.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var part in parts.EnumerateArray())
            {
                string? piece = null;
                if (part.ValueKind == JsonValueKind.String)
                {
                    piece = part.GetString();
                }
                else if (part.ValueKind == JsonValueKind.Object &&
                         part.TryGetProperty("text", out var textProp) &&
                         textProp.ValueKind == JsonValueKind.String)
                {
                    piece = textProp.GetString();
                }

                if (!string.IsNullOrWhiteSpace(piece))
                {
                    if (sb.Length > 0)
                    {
                        sb.AppendLine();
                    }

                    sb.Append(piece.Trim());
                }
            }

            return sb.Length > 0 ? sb.ToString() : null;
        }

        if (content.TryGetProperty("text", out var directText) && directText.ValueKind == JsonValueKind.String)
        {
            return directText.GetString();
        }

        return null;
    }

    private static string? GetOptionalString(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            var val = prop.GetString();
            return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
        }

        return null;
    }

    private static DateTimeOffset? GetOptionalUnixTimestamp(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var prop) &&
            prop.ValueKind == JsonValueKind.Number &&
            prop.TryGetDouble(out var seconds) &&
            seconds > 0 &&
            seconds < 253402300799)
        {
            var wholeMs = (long)Math.Round(seconds * 1000.0);
            return DateTimeOffset.FromUnixTimeMilliseconds(wholeMs);
        }

        return null;
    }
}
