using System.IO.Compression;
using ChatGPTSwitcher.Core.Conversations;
using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.Tests.TestDoubles;
using Microsoft.Data.Sqlite;

namespace ChatGPTSwitcher.Core.Tests;

public sealed class M4ConversationTests : IDisposable
{
    private readonly TempTestSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public async Task CodexConversationSource_StreamsSessionAndSkipsBoilerplateAndDeveloperTurns()
    {
        var sessionId = "01a2806a-6bf3-7243-bd2d-28b51990a4e5";
        TempTestSandbox.WriteFile(
            _sandbox.CodexHomeDir,
            "session_index.jsonl",
            $$$"""{"id":"{{{sessionId}}}","thread_name":"Build M4 Switcher","updated_at":"2026-12-18T02:15:00Z"}""" + "\n");

        var sessionDir = Path.Combine(_sandbox.CodexHomeDir, "sessions", "2026", "12", "18");
        Directory.CreateDirectory(sessionDir);
        var jsonlPath = Path.Combine(sessionDir, $"rollout-{sessionId}.jsonl");

        var lines = new[]
        {
            $$$"""{"type":"session_meta","payload":{"id":"{{{sessionId}}}","cwd":"C:\\Projects\\demo","timestamp":"2026-12-18T01:00:00Z"}}""",
            """{"type":"response_item","payload":{"type":"message","role":"developer","content":[{"type":"input_text","text":"System developer prompt"}]}}""",
            """{"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"<environment_context>\n  <cwd>C:\\Projects\\demo</cwd>\n</environment_context>"}]}}""",
            """{"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"How do I stream JSONL?"}]}}""",
            """{"type":"response_item","payload":{"type":"reasoning","text":"thinking..."}}""",
            """{"type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"Use StreamReader line by line."}]}}"""
        };
        File.WriteAllLines(jsonlPath, lines);

        var source = new CodexConversationSource(_sandbox.CodexHomeDir);
        var list = await source.ListAsync();

        Assert.Single(list);
        Assert.Equal(sessionId, list[0].Id);
        Assert.Equal("Build M4 Switcher", list[0].Title);
        Assert.Equal(@"C:\Projects\demo", list[0].WorkspaceOrCwd);

        var detail = await source.LoadDetailAsync(sessionId);
        Assert.NotNull(detail);
        Assert.Equal(2, detail.Turns.Count);
        Assert.Equal("User", detail.Turns[0].Role);
        Assert.Equal("How do I stream JSONL?", detail.Turns[0].Content);
        Assert.Equal("Assistant", detail.Turns[1].Role);
        Assert.Equal("Use StreamReader line by line.", detail.Turns[1].Content);
    }

    [Fact]
    public async Task AntigravityConversationSource_ReadsTwoSqliteDbsReadOnlyAndDeduplicates()
    {
        var db1 = Path.Combine(_sandbox.GeminiDir, "ag1.db");
        var db2 = Path.Combine(_sandbox.GeminiDir, "ag2.db");

        CreateAntigravityDb(db1, db =>
        {
            InsertSummary(db, "conv-shared", "Old Title", "old preview", 2, "2026-12-17T10:00:00Z", """["file:///C:/Projects/a"]""", "antigravity");
            InsertFtsChunk(db, "conv-shared", 0, "Old Title", "a", "user old", "agent old");
            InsertSummary(db, "conv-only-1", "First Only", "first preview", 4, "2026-12-16T10:00:00Z", "", "antigravity");
            InsertFtsChunk(db, "conv-only-1", 0, "First Only", "", "hello 1", "reply 1");
        });

        CreateAntigravityDb(db2, db =>
        {
            InsertSummary(db, "conv-shared", "Newer Shared Title", "newer preview", 6, "2026-12-18T10:00:00Z", """["file:///C:/Projects/b"]""", "antigravity-cli");
            InsertFtsChunk(db, "conv-shared", -1, "Newer Shared Title", "b", "", "");
            InsertFtsChunk(db, "conv-shared", 1, "Newer Shared Title", "b", "second question", "second answer");
            InsertFtsChunk(db, "conv-shared", 0, "Newer Shared Title", "b", "first question", "first answer");
        });

        var source = new AntigravityConversationSource([db1, db2]);
        var list = await source.ListAsync();

        Assert.Equal(2, list.Count);
        Assert.Equal("conv-shared", list[0].Id);
        Assert.Equal("Newer Shared Title", list[0].Title);
        Assert.Equal(@"C:\Projects\b", list[0].WorkspaceOrCwd);

        var detail = await source.LoadDetailAsync("conv-shared");
        Assert.NotNull(detail);
        Assert.Equal(4, detail.Turns.Count);
        Assert.Equal("first question", detail.Turns[0].Content);
        Assert.Equal("first answer", detail.Turns[1].Content);
        Assert.Equal("second question", detail.Turns[2].Content);
        Assert.Equal("second answer", detail.Turns[3].Content);
    }

    [Fact]
    public void ChatGptExportImporter_WalksCurrentNodeTreeAndExportsSanitizedMarkdownFromZip()
    {
        var conversationsJson = """
            [
              {
                "id": "6789abcd-1111-2222-3333-444455556666",
                "title": "Fix: API/Auth? <Retry>*",
                "create_time": 1797500000,
                "update_time": 1797501000,
                "current_node": "n3",
                "mapping": {
                  "root": { "id": "root", "parent": null, "children": ["n0"] },
                  "n0": {
                    "id": "n0",
                    "parent": "root",
                    "children": ["n1"],
                    "message": {
                      "author": { "role": "system" },
                      "content": { "parts": ["Hidden system"] }
                    }
                  },
                  "n1": {
                    "id": "n1",
                    "parent": "n0",
                    "children": ["n2", "n_alt"],
                    "message": {
                      "author": { "role": "user" },
                      "content": { "parts": ["Why does retry fail?"] }
                    }
                  },
                  "n_alt": {
                    "id": "n_alt",
                    "parent": "n1",
                    "children": [],
                    "message": {
                      "author": { "role": "assistant" },
                      "content": { "parts": ["Abandoned branch answer"] }
                    }
                  },
                  "n2": {
                    "id": "n2",
                    "parent": "n1",
                    "children": ["n3"],
                    "message": {
                      "author": { "role": "assistant" },
                      "content": { "parts": ["Check backoff jitter."] }
                    }
                  },
                  "n3": {
                    "id": "n3",
                    "parent": "n2",
                    "children": [],
                    "message": {
                      "author": { "role": "user" },
                      "content": { "parts": ["Thanks, fixed!"] }
                    }
                  }
                }
              }
            ]
            """;

        var zipPath = Path.Combine(_sandbox.RootDir, "chatgpt-export.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("nested/conversations.json");
            using var writer = new StreamWriter(entry.Open());
            writer.Write(conversationsJson);
        }

        var exportRoot = Path.Combine(_sandbox.RootDir, "exports");
        var importer = new ChatGptExportImporter();
        var result = importer.ImportFromFile(zipPath, exportRoot, AppKind.Classic, "account1", "Account 1");

        Assert.Equal(1, result.ConversationsParsed);
        Assert.Equal(1, result.FilesExported);

        var exportedFile = result.OutputFiles[0];
        Assert.True(File.Exists(exportedFile));
        var fileName = Path.GetFileName(exportedFile);
        Assert.Contains("fix-api-auth-retry-6789abcd.md", fileName);
        Assert.DoesNotContain('?', fileName);
        Assert.DoesNotContain('*', fileName);

        var md = File.ReadAllText(exportedFile).Replace("\r\n", "\n");
        Assert.Contains("# Fix: API/Auth? <Retry>*", md);
        Assert.Contains("## User\n\nWhy does retry fail?", md);
        Assert.Contains("## Assistant\n\nCheck backoff jitter.", md);
        Assert.Contains("## User\n\nThanks, fixed!", md);
        Assert.DoesNotContain("Abandoned branch answer", md);
        Assert.DoesNotContain("Hidden system", md);
    }

    private static void CreateAntigravityDb(string path, Action<SqliteConnection> seed)
    {
        using var conn = new SqliteConnection($"Data Source={path};Pooling=False");
        conn.Open();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE conversation_summaries (
                    conversation_id TEXT PRIMARY KEY,
                    title TEXT NOT NULL DEFAULT "",
                    preview TEXT NOT NULL DEFAULT "",
                    step_count INTEGER NOT NULL DEFAULT 0,
                    last_modified_time TEXT NOT NULL,
                    workspace_uris TEXT NOT NULL DEFAULT "",
                    app_data_dir TEXT NOT NULL DEFAULT ""
                );
                CREATE TABLE conversations_fts_content (
                    id INTEGER PRIMARY KEY,
                    c0 TEXT,
                    c1 INTEGER,
                    c10 TEXT,
                    c11 TEXT,
                    c13 TEXT,
                    c14 TEXT
                );
                """;
            cmd.ExecuteNonQuery();
        }

        seed(conn);
    }

    private static void InsertSummary(
        SqliteConnection conn,
        string id,
        string title,
        string preview,
        int stepCount,
        string modified,
        string workspaceUris,
        string appDataDir)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO conversation_summaries (conversation_id, title, preview, step_count, last_modified_time, workspace_uris, app_data_dir)
            VALUES ($id, $title, $preview, $steps, $mod, $ws, $app);
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$title", title);
        cmd.Parameters.AddWithValue("$preview", preview);
        cmd.Parameters.AddWithValue("$steps", stepCount);
        cmd.Parameters.AddWithValue("$mod", modified);
        cmd.Parameters.AddWithValue("$ws", workspaceUris);
        cmd.Parameters.AddWithValue("$app", appDataDir);
        cmd.ExecuteNonQuery();
    }

    private static void InsertFtsChunk(
        SqliteConnection conn,
        string id,
        int chunkIndex,
        string title,
        string workspace,
        string userBody,
        string agentBody)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO conversations_fts_content (c0, c1, c10, c11, c13, c14)
            VALUES ($id, $idx, $title, $ws, $user, $agent);
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$idx", chunkIndex);
        cmd.Parameters.AddWithValue("$title", title);
        cmd.Parameters.AddWithValue("$ws", workspace);
        cmd.Parameters.AddWithValue("$user", userBody);
        cmd.Parameters.AddWithValue("$agent", agentBody);
        cmd.ExecuteNonQuery();
    }
}
