using System.Globalization;
using System.Text.Json;
using ChatGPTSwitcher.Core.Models;
using Microsoft.Data.Sqlite;

namespace ChatGPTSwitcher.Core.Conversations;

/// <summary>
/// Reads Antigravity conversation summaries and FTS chunks from conversation_summaries.db
/// strictly read-only via SQLite URI `mode=ro&amp;immutable=1` so WAL/SHM files are never touched or locked.
/// </summary>
public sealed class AntigravityConversationSource : IConversationSource
{
    private readonly IReadOnlyList<string> _dbPaths;

    public AntigravityConversationSource(IEnumerable<string>? dbPaths = null)
    {
        if (dbPaths is not null)
        {
            _dbPaths = dbPaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        }
        else
        {
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            _dbPaths =
            [
                Path.Combine(userProfile, ".gemini", "antigravity", "conversation_summaries.db"),
                Path.Combine(userProfile, ".gemini", "antigravity-cli", "conversation_summaries.db")
            ];
        }
    }

    public AppKind App => AppKind.Antigravity;

    public Task<IReadOnlyList<ConversationSummary>> ListAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var merged = new Dictionary<string, ConversationSummary>(StringComparer.OrdinalIgnoreCase);

        foreach (var dbPath in _dbPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(dbPath))
            {
                continue;
            }

            try
            {
                foreach (var summary in ReadSummariesFromDb(dbPath, cancellationToken))
                {
                    if (!merged.TryGetValue(summary.Id, out var existing) ||
                        ShouldPrefer(summary, existing))
                    {
                        merged[summary.Id] = summary;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Best-effort read-only query.
            }
        }

        IReadOnlyList<ConversationSummary> ordered = merged.Values
            .OrderByDescending(s => s.TimestampUtc)
            .ToList();

        return Task.FromResult(ordered);
    }

    public Task<ConversationDetail?> LoadDetailAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        cancellationToken.ThrowIfCancellationRequested();

        ConversationDetail? best = null;

        foreach (var dbPath in _dbPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(dbPath))
            {
                continue;
            }

            try
            {
                var detail = ReadDetailFromDb(dbPath, conversationId, cancellationToken);
                if (detail is null)
                {
                    continue;
                }

                if (best is null ||
                    detail.Turns.Count > best.Turns.Count ||
                    (detail.Turns.Count == best.Turns.Count && detail.Summary.TimestampUtc > best.Summary.TimestampUtc))
                {
                    best = detail;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Ignore unreadable DB.
            }
        }

        return Task.FromResult(best);
    }

    internal static string BuildReadOnlyImmutableConnectionString(string dbPath)
    {
        var fullPath = Path.GetFullPath(dbPath);
        var uri = new Uri(fullPath).AbsoluteUri;
        return $"Data Source={uri}?mode=ro&immutable=1;Pooling=False";
    }

    private static List<ConversationSummary> ReadSummariesFromDb(string dbPath, CancellationToken cancellationToken)
    {
        var results = new List<ConversationSummary>();
        using var conn = new SqliteConnection(BuildReadOnlyImmutableConnectionString(dbPath));
        conn.Open();

        const string sql = """
            SELECT
                s.conversation_id,
                s.title,
                s.preview,
                s.step_count,
                s.last_modified_time,
                s.workspace_uris,
                s.app_data_dir,
                COALESCE(
                    (SELECT f.c10 FROM conversations_fts_content f
                     WHERE f.c0 = s.conversation_id AND f.c10 IS NOT NULL AND f.c10 != ''
                     ORDER BY CAST(f.c1 AS INTEGER) ASC LIMIT 1),
                    '') AS fts_title,
                COALESCE(
                    (SELECT f.c11 FROM conversations_fts_content f
                     WHERE f.c0 = s.conversation_id AND f.c11 IS NOT NULL AND f.c11 != ''
                     ORDER BY CAST(f.c1 AS INTEGER) ASC LIMIT 1),
                    '') AS fts_workspace
            FROM conversation_summaries s;
            """;

        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = reader.IsDBNull(0) ? string.Empty : reader.GetString(0).Trim();
            if (string.IsNullOrEmpty(id))
            {
                continue;
            }

            var title = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
            var preview = reader.IsDBNull(2) ? string.Empty : reader.GetString(2).Trim();
            var stepCount = reader.IsDBNull(3) ? 0 : reader.GetInt32(3);
            var modifiedRaw = reader.IsDBNull(4) ? string.Empty : reader.GetString(4);
            var workspaceUrisRaw = reader.IsDBNull(5) ? string.Empty : reader.GetString(5);
            var appDataDir = reader.IsDBNull(6) ? string.Empty : reader.GetString(6).Trim();
            var ftsTitle = reader.IsDBNull(7) ? string.Empty : reader.GetString(7).Trim();
            var ftsWorkspace = reader.IsDBNull(8) ? string.Empty : reader.GetString(8).Trim();

            var resolvedTitle = !string.IsNullOrWhiteSpace(title)
                ? title
                : !string.IsNullOrWhiteSpace(ftsTitle)
                    ? TruncateOneLine(ftsTitle, 80)
                    : !string.IsNullOrWhiteSpace(preview)
                        ? TruncateOneLine(preview, 80)
                        : id;

            var workspace = ParseWorkspace(workspaceUrisRaw, ftsWorkspace);
            var timestamp = ParseTimestamp(modifiedRaw);

            results.Add(new ConversationSummary(
                Id: id,
                App: AppKind.Antigravity,
                Title: resolvedTitle,
                Preview: TruncateOneLine(string.IsNullOrWhiteSpace(preview) ? ftsTitle : preview, 180),
                TimestampUtc: timestamp,
                MessageCount: stepCount,
                WorkspaceOrCwd: workspace,
                AccountHint: string.IsNullOrWhiteSpace(appDataDir) ? null : appDataDir,
                SourceLocation: dbPath));
        }

        return results;
    }

    private static ConversationDetail? ReadDetailFromDb(string dbPath, string conversationId, CancellationToken cancellationToken)
    {
        using var conn = new SqliteConnection(BuildReadOnlyImmutableConnectionString(dbPath));
        conn.Open();

        ConversationSummary? summary = null;
        using (var sumCmd = conn.CreateCommand())
        {
            sumCmd.CommandText = """
                SELECT conversation_id, title, preview, step_count, last_modified_time, workspace_uris, app_data_dir
                FROM conversation_summaries
                WHERE conversation_id = $id
                LIMIT 1;
                """;
            sumCmd.Parameters.AddWithValue("$id", conversationId);

            using var reader = sumCmd.ExecuteReader();
            if (reader.Read())
            {
                var title = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
                var preview = reader.IsDBNull(2) ? string.Empty : reader.GetString(2).Trim();
                var stepCount = reader.IsDBNull(3) ? 0 : reader.GetInt32(3);
                var modifiedRaw = reader.IsDBNull(4) ? string.Empty : reader.GetString(4);
                var workspaceUrisRaw = reader.IsDBNull(5) ? string.Empty : reader.GetString(5);
                var appDataDir = reader.IsDBNull(6) ? string.Empty : reader.GetString(6).Trim();

                summary = new ConversationSummary(
                    Id: conversationId,
                    App: AppKind.Antigravity,
                    Title: string.IsNullOrWhiteSpace(title) ? conversationId : title,
                    Preview: preview,
                    TimestampUtc: ParseTimestamp(modifiedRaw),
                    MessageCount: stepCount,
                    WorkspaceOrCwd: ParseWorkspace(workspaceUrisRaw, null),
                    AccountHint: string.IsNullOrWhiteSpace(appDataDir) ? null : appDataDir,
                    SourceLocation: dbPath);
            }
        }

        var turns = new List<ConversationTurn>();
        string? ftsTitle = null;
        string? ftsWorkspace = null;

        using (var ftsCmd = conn.CreateCommand())
        {
            ftsCmd.CommandText = """
                SELECT c1, c10, c11, c13, c14
                FROM conversations_fts_content
                WHERE c0 = $id
                ORDER BY CAST(c1 AS INTEGER) ASC;
                """;
            ftsCmd.Parameters.AddWithValue("$id", conversationId);

            using var reader = ftsCmd.ExecuteReader();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var chunkTitle = reader.IsDBNull(1) ? null : reader.GetString(1);
                var chunkWorkspace = reader.IsDBNull(2) ? null : reader.GetString(2);
                var userBody = reader.IsDBNull(3) ? null : reader.GetString(3);
                var agentBody = reader.IsDBNull(4) ? null : reader.GetString(4);

                if (string.IsNullOrWhiteSpace(ftsTitle) && !string.IsNullOrWhiteSpace(chunkTitle))
                {
                    ftsTitle = chunkTitle.Trim();
                }

                if (string.IsNullOrWhiteSpace(ftsWorkspace) && !string.IsNullOrWhiteSpace(chunkWorkspace))
                {
                    ftsWorkspace = chunkWorkspace.Trim();
                }

                if (!string.IsNullOrWhiteSpace(userBody))
                {
                    turns.Add(new ConversationTurn("User", userBody.Trim()));
                }

                if (!string.IsNullOrWhiteSpace(agentBody))
                {
                    turns.Add(new ConversationTurn("Assistant", agentBody.Trim()));
                }
            }
        }

        if (summary is null && turns.Count == 0)
        {
            return null;
        }

        if (summary is null)
        {
            summary = new ConversationSummary(
                Id: conversationId,
                App: AppKind.Antigravity,
                Title: !string.IsNullOrWhiteSpace(ftsTitle) ? TruncateOneLine(ftsTitle, 80) : conversationId,
                Preview: string.Empty,
                TimestampUtc: DateTimeOffset.MinValue,
                MessageCount: turns.Count,
                WorkspaceOrCwd: ftsWorkspace,
                SourceLocation: dbPath);
        }
        else if (string.Equals(summary.Title, conversationId, StringComparison.OrdinalIgnoreCase) &&
                 !string.IsNullOrWhiteSpace(ftsTitle))
        {
            summary = summary with
            {
                Title = TruncateOneLine(ftsTitle, 80),
                WorkspaceOrCwd = summary.WorkspaceOrCwd ?? ftsWorkspace
            };
        }
        else if (string.IsNullOrWhiteSpace(summary.WorkspaceOrCwd) && !string.IsNullOrWhiteSpace(ftsWorkspace))
        {
            summary = summary with { WorkspaceOrCwd = ftsWorkspace };
        }

        return new ConversationDetail(summary, turns);
    }

    private static bool ShouldPrefer(ConversationSummary candidate, ConversationSummary existing)
    {
        if (candidate.TimestampUtc != existing.TimestampUtc)
        {
            return candidate.TimestampUtc > existing.TimestampUtc;
        }

        return candidate.MessageCount > existing.MessageCount;
    }

    private static DateTimeOffset ParseTimestamp(string raw)
    {
        if (DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed))
        {
            return parsed;
        }

        return DateTimeOffset.MinValue;
    }

    private static string? ParseWorkspace(string? workspaceUrisJson, string? fallback)
    {
        if (!string.IsNullOrWhiteSpace(workspaceUrisJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(workspaceUrisJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    var items = new List<string>();
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        if (el.ValueKind != JsonValueKind.String)
                        {
                            continue;
                        }

                        var raw = el.GetString();
                        if (string.IsNullOrWhiteSpace(raw))
                        {
                            continue;
                        }

                        if (Uri.TryCreate(raw, UriKind.Absolute, out var uri) && uri.IsFile)
                        {
                            items.Add(uri.LocalPath);
                        }
                        else
                        {
                            items.Add(Uri.UnescapeDataString(raw));
                        }
                    }

                    if (items.Count > 0)
                    {
                        return string.Join("; ", items);
                    }
                }
            }
            catch
            {
                // Ignore malformed JSON array.
            }
        }

        return string.IsNullOrWhiteSpace(fallback) ? null : fallback.Trim();
    }

    private static string TruncateOneLine(string text, int maxLength)
    {
        var compact = text.Replace("\r", " ", StringComparison.Ordinal)
                          .Replace("\n", " ", StringComparison.Ordinal)
                          .Trim();
        return compact.Length <= maxLength ? compact : compact[..(maxLength - 1)].TrimEnd() + "…";
    }
}
