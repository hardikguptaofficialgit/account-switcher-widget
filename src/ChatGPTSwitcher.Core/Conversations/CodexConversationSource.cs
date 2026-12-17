using System.Globalization;
using System.Text;
using System.Text.Json;
using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.Conversations;

/// <summary>
/// Streams Codex session JSONL files (%USERPROFILE%\.codex\sessions + archived_sessions)
/// paired with session_index.jsonl titles without loading huge files into memory.
/// </summary>
public sealed class CodexConversationSource : IConversationSource
{
    private const int HeaderScanMaxLines = 64;

    private readonly string _codexHomeDir;

    public CodexConversationSource(string? codexHomeDir = null)
    {
        _codexHomeDir = !string.IsNullOrWhiteSpace(codexHomeDir)
            ? codexHomeDir
            : AppDefinitions.CreateDefault()[AppKind.CodexApp].LiveDirs
                .First(d => d.SlotKey == AppDefinitions.CodexHomeSlotKey).Path;
    }

    public AppKind App => AppKind.CodexApp;

    public Task<IReadOnlyList<ConversationSummary>> ListAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var index = LoadSessionIndex();
        var files = EnumerateSessionFiles();
        var byId = new Dictionary<string, ConversationSummary>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var summary = TryReadSessionSummary(file, index);
            if (summary is null)
            {
                continue;
            }

            if (!byId.TryGetValue(summary.Id, out var existing) ||
                summary.TimestampUtc > existing.TimestampUtc)
            {
                byId[summary.Id] = summary;
            }
        }

        IReadOnlyList<ConversationSummary> ordered = byId.Values
            .OrderByDescending(s => s.TimestampUtc)
            .ToList();

        return Task.FromResult(ordered);
    }

    public Task<ConversationDetail?> LoadDetailAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        cancellationToken.ThrowIfCancellationRequested();

        var index = LoadSessionIndex();
        var files = EnumerateSessionFiles();

        FileInfo? matchedFile = null;
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var header = TryReadSessionHeader(file.FullName);
            var candidateId = header?.SessionId ?? Path.GetFileNameWithoutExtension(file.Name);
            if (string.Equals(candidateId, conversationId, StringComparison.OrdinalIgnoreCase) ||
                file.Name.Contains(conversationId, StringComparison.OrdinalIgnoreCase))
            {
                matchedFile = file;
                break;
            }
        }

        if (matchedFile is null)
        {
            return Task.FromResult<ConversationDetail?>(null);
        }

        var detail = StreamParseDetail(matchedFile, index, cancellationToken);
        return Task.FromResult<ConversationDetail?>(detail);
    }

    public ConversationDetail StreamParseFile(string filePath, CancellationToken cancellationToken = default)
    {
        var index = LoadSessionIndex();
        return StreamParseDetail(new FileInfo(filePath), index, cancellationToken);
    }

    private ConversationDetail StreamParseDetail(
        FileInfo file,
        Dictionary<string, IndexEntry> index,
        CancellationToken cancellationToken)
    {
        string? sessionId = null;
        string? cwd = null;
        DateTimeOffset? metaTimestamp = null;
        var turns = new List<ConversationTurn>();

        using var stream = new FileStream(
            file.FullName,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 65536);

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (sessionId is null && line.Contains("\"session_meta\"", StringComparison.Ordinal))
            {
                if (TryParseSessionMeta(line, out var meta))
                {
                    sessionId = meta.SessionId;
                    cwd = meta.Cwd;
                    metaTimestamp = meta.TimestampUtc;
                }

                continue;
            }

            if (!line.Contains("\"response_item\"", StringComparison.Ordinal) ||
                !line.Contains("\"message\"", StringComparison.Ordinal))
            {
                continue;
            }

            if (TryParseMessageTurn(line, out var turn))
            {
                turns.Add(turn);
            }
        }

        var resolvedId = sessionId ?? Path.GetFileNameWithoutExtension(file.Name);
        index.TryGetValue(resolvedId, out var indexEntry);

        var firstUserPreview = turns
            .FirstOrDefault(t => string.Equals(t.Role, "User", StringComparison.OrdinalIgnoreCase))
            ?.Content ?? string.Empty;

        var title = !string.IsNullOrWhiteSpace(indexEntry?.ThreadName)
            ? indexEntry.ThreadName!
            : DeriveTitleFromText(firstUserPreview, Path.GetFileNameWithoutExtension(file.Name));

        var timestamp = indexEntry?.UpdatedAtUtc
            ?? metaTimestamp
            ?? new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);

        var preview = TruncateSnippet(firstUserPreview, 180);
        var summary = new ConversationSummary(
            Id: resolvedId,
            App: AppKind.CodexApp,
            Title: title,
            Preview: preview,
            TimestampUtc: timestamp,
            MessageCount: turns.Count,
            WorkspaceOrCwd: cwd,
            AccountHint: null,
            SourceLocation: file.FullName);

        return new ConversationDetail(summary, turns);
    }

    private ConversationSummary? TryReadSessionSummary(FileInfo file, Dictionary<string, IndexEntry> index)
    {
        try
        {
            using var stream = new FileStream(
                file.FullName,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 16384);

            string? sessionId = null;
            string? cwd = null;
            DateTimeOffset? metaTimestamp = null;
            string? firstUserText = null;
            var approxMessageCount = 0;

            for (var i = 0; i < HeaderScanMaxLines; i++)
            {
                var line = reader.ReadLine();
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                if (sessionId is null && line.Contains("\"session_meta\"", StringComparison.Ordinal))
                {
                    if (TryParseSessionMeta(line, out var meta))
                    {
                        sessionId = meta.SessionId;
                        cwd = meta.Cwd;
                        metaTimestamp = meta.TimestampUtc;
                    }

                    continue;
                }

                if (line.Contains("\"response_item\"", StringComparison.Ordinal) &&
                    line.Contains("\"message\"", StringComparison.Ordinal) &&
                    TryParseMessageTurn(line, out var turn))
                {
                    approxMessageCount++;
                    if (firstUserText is null &&
                        string.Equals(turn.Role, "User", StringComparison.OrdinalIgnoreCase))
                    {
                        firstUserText = turn.Content;
                    }
                }
            }

            var resolvedId = sessionId ?? Path.GetFileNameWithoutExtension(file.Name);
            index.TryGetValue(resolvedId, out var indexEntry);

            var title = !string.IsNullOrWhiteSpace(indexEntry?.ThreadName)
                ? indexEntry.ThreadName!
                : DeriveTitleFromText(firstUserText, Path.GetFileNameWithoutExtension(file.Name));

            var timestamp = indexEntry?.UpdatedAtUtc
                ?? metaTimestamp
                ?? new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);

            return new ConversationSummary(
                Id: resolvedId,
                App: AppKind.CodexApp,
                Title: title,
                Preview: TruncateSnippet(firstUserText ?? string.Empty, 180),
                TimestampUtc: timestamp,
                MessageCount: approxMessageCount,
                WorkspaceOrCwd: cwd,
                AccountHint: null,
                SourceLocation: file.FullName);
        }
        catch
        {
            return null;
        }
    }

    private SessionMetaInfo? TryReadSessionHeader(string filePath)
    {
        try
        {
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 8192);

            for (var i = 0; i < 8; i++)
            {
                var line = reader.ReadLine();
                if (line is null)
                {
                    break;
                }

                if (line.Contains("\"session_meta\"", StringComparison.Ordinal) &&
                    TryParseSessionMeta(line, out var meta))
                {
                    return meta;
                }
            }
        }
        catch
        {
            // Ignore unreadable session file.
        }

        return null;
    }

    private List<FileInfo> EnumerateSessionFiles()
    {
        var files = new List<FileInfo>();
        foreach (var subFolder in new[] { "sessions", "archived_sessions" })
        {
            var dir = Path.Combine(_codexHomeDir, subFolder);
            if (!Directory.Exists(dir))
            {
                continue;
            }

            try
            {
                files.AddRange(new DirectoryInfo(dir)
                    .EnumerateFiles("*.jsonl", SearchOption.AllDirectories));
            }
            catch
            {
                // Best-effort enumeration.
            }
        }

        return files
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();
    }

    private Dictionary<string, IndexEntry> LoadSessionIndex()
    {
        var map = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);
        var indexPath = Path.Combine(_codexHomeDir, "session_index.jsonl");
        if (!File.Exists(indexPath))
        {
            return map;
        }

        try
        {
            using var stream = new FileStream(
                indexPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (!root.TryGetProperty("id", out var idProp) ||
                        idProp.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var id = idProp.GetString();
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        continue;
                    }

                    string? threadName = null;
                    if (root.TryGetProperty("thread_name", out var nameProp) &&
                        nameProp.ValueKind == JsonValueKind.String)
                    {
                        threadName = nameProp.GetString()?.Trim();
                    }

                    DateTimeOffset? updatedAt = null;
                    if (root.TryGetProperty("updated_at", out var tsProp) &&
                        tsProp.ValueKind == JsonValueKind.String &&
                        DateTimeOffset.TryParse(
                            tsProp.GetString(),
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                            out var parsedTs))
                    {
                        updatedAt = parsedTs;
                    }

                    map[id.Trim()] = new IndexEntry(threadName, updatedAt);
                }
                catch
                {
                    // Skip malformed index line.
                }
            }
        }
        catch
        {
            // Ignore unreadable index.
        }

        return map;
    }

    internal static bool TryParseSessionMeta(string jsonLine, out SessionMetaInfo meta)
    {
        meta = default!;
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var typeProp) ||
                !string.Equals(typeProp.GetString(), "session_meta", StringComparison.Ordinal))
            {
                return false;
            }

            if (!root.TryGetProperty("payload", out var payload) ||
                payload.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            string? id = null;
            if (payload.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String)
            {
                id = idProp.GetString()?.Trim();
            }
            else if (payload.TryGetProperty("session_id", out var sidProp) && sidProp.ValueKind == JsonValueKind.String)
            {
                id = sidProp.GetString()?.Trim();
            }

            string? cwd = null;
            if (payload.TryGetProperty("cwd", out var cwdProp) && cwdProp.ValueKind == JsonValueKind.String)
            {
                cwd = cwdProp.GetString()?.Trim();
            }

            DateTimeOffset? ts = null;
            if (payload.TryGetProperty("timestamp", out var tsProp) &&
                tsProp.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(
                    tsProp.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsedTs))
            {
                ts = parsedTs;
            }

            meta = new SessionMetaInfo(id, cwd, ts);
            return !string.IsNullOrWhiteSpace(id);
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryParseMessageTurn(string jsonLine, out ConversationTurn turn)
    {
        turn = default!;
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var typeProp) ||
                !string.Equals(typeProp.GetString(), "response_item", StringComparison.Ordinal))
            {
                return false;
            }

            if (!root.TryGetProperty("payload", out var payload) ||
                payload.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!payload.TryGetProperty("type", out var payloadType) ||
                !string.Equals(payloadType.GetString(), "message", StringComparison.Ordinal))
            {
                return false;
            }

            if (!payload.TryGetProperty("role", out var roleProp) ||
                roleProp.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var role = roleProp.GetString()?.Trim();
            if (!string.Equals(role, "user", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!payload.TryGetProperty("content", out var contentProp) ||
                contentProp.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var parts = new List<string>();
            foreach (var item in contentProp.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var itemType = item.TryGetProperty("type", out var itProp) && itProp.ValueKind == JsonValueKind.String
                    ? itProp.GetString()
                    : null;

                if (!string.Equals(itemType, "input_text", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(itemType, "output_text", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(itemType, "text", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (item.TryGetProperty("text", out var textProp) &&
                    textProp.ValueKind == JsonValueKind.String)
                {
                    var text = textProp.GetString();
                    if (!string.IsNullOrWhiteSpace(text) && !IsPureBoilerplate(text))
                    {
                        parts.Add(text.Trim());
                    }
                }
            }

            if (parts.Count == 0)
            {
                return false;
            }

            DateTimeOffset? turnTs = null;
            if (root.TryGetProperty("timestamp", out var tsProp) &&
                tsProp.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(
                    tsProp.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsedTs))
            {
                turnTs = parsedTs;
            }

            var normalizedRole = string.Equals(role, "user", StringComparison.OrdinalIgnoreCase)
                ? "User"
                : "Assistant";

            turn = new ConversationTurn(normalizedRole, string.Join("\n\n", parts), turnTs);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsPureBoilerplate(string text)
    {
        var trimmed = text.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return true;
        }

        if (trimmed.StartsWith("<environment_context>", StringComparison.OrdinalIgnoreCase) &&
            trimmed.EndsWith("</environment_context>", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (trimmed.StartsWith("<permissions instructions>", StringComparison.OrdinalIgnoreCase) &&
            trimmed.EndsWith("</permissions instructions>", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static string DeriveTitleFromText(string? text, string fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        var firstLine = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        return string.IsNullOrWhiteSpace(firstLine)
            ? fallback
            : TruncateSnippet(firstLine, 80);
    }

    private static string TruncateSnippet(string text, int maxLength)
    {
        var compact = text.Replace("\r", " ", StringComparison.Ordinal)
                          .Replace("\n", " ", StringComparison.Ordinal)
                          .Trim();
        if (compact.Length <= maxLength)
        {
            return compact;
        }

        return compact[..(maxLength - 1)].TrimEnd() + "…";
    }

    internal sealed record IndexEntry(string? ThreadName, DateTimeOffset? UpdatedAtUtc);
    internal sealed record SessionMetaInfo(string? SessionId, string? Cwd, DateTimeOffset? TimestampUtc);
}
