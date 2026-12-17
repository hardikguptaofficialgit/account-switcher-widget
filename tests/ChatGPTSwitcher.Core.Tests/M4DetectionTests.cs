using System.Text;
using System.Text.Json;
using ChatGPTSwitcher.Core.Detection;
using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.Tests.TestDoubles;

namespace ChatGPTSwitcher.Core.Tests;

public sealed class M4DetectionTests : IDisposable
{
    private readonly TempTestSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public void CodexDetector_DecodesJwtPayloadEmailNamePlanAndMatchesAccount()
    {
        var jwt = BuildUnsignedJwt(new
        {
            email = "bob@example.com",
            name = "Bob Example",
            https_claim = "ignored"
        }, planType: "team", accountId: "acct-123");

        TempTestSandbox.WriteFile(
            _sandbox.CodexHomeDir,
            "auth.json",
            JsonSerializer.Serialize(new { tokens = new { id_token = jwt, access_token = "secret-access" } }));

        var accounts = new List<AccountEntry>
        {
            new() { Id = "acc1", Name = "Account 1", Email = "other@example.com" },
            new() { Id = "acc2", Name = "Account 2", Email = "BOB@EXAMPLE.COM" }
        };

        var detector = new CodexAccountDetector(_sandbox.CodexHomeDir);
        var result = detector.Detect(accounts, "acc1");

        Assert.Equal("bob@example.com", result.Email);
        Assert.Equal("acc2", result.MatchedAccountId);
        Assert.Equal("Bob Example", result.DisplayName);
        Assert.Equal("team", result.PlanType);
        Assert.False(result.IsUnknownAccount);
        Assert.Equal("codex/auth.json", result.Source);
    }

    [Fact]
    public void CodexDetector_FlagsUnknownAccountWhenEmailNotInConfig()
    {
        var jwt = BuildUnsignedJwt(new { email = "newuser@example.com", name = "New User" }, "plus", "acct-999");
        TempTestSandbox.WriteFile(
            _sandbox.CodexHomeDir,
            "auth.json",
            JsonSerializer.Serialize(new { tokens = new { id_token = jwt } }));

        var accounts = new List<AccountEntry>
        {
            new() { Id = "acc2", Name = "Account 2", Email = "bob@example.com" }
        };

        var detector = new CodexAccountDetector(_sandbox.CodexHomeDir);
        var result = detector.Detect(accounts, "acc2");

        Assert.Equal("newuser@example.com", result.Email);
        Assert.Null(result.MatchedAccountId);
        Assert.True(result.IsUnknownAccount);
        Assert.Equal("plus", result.PlanType);
    }

    [Fact]
    public void CodexDetector_FallsBackToConfigWhenAuthMissingOrCorrupt()
    {
        var accounts = new List<AccountEntry>
        {
            new() { Id = "acc2", Name = "Account 2", Email = "bob@example.com" }
        };

        var detector = new CodexAccountDetector(_sandbox.CodexHomeDir);
        var missing = detector.Detect(accounts, "acc2");
        Assert.Equal("acc2", missing.MatchedAccountId);
        Assert.False(missing.IsUnknownAccount);

        TempTestSandbox.WriteFile(_sandbox.CodexHomeDir, "auth.json", "{ invalid json");
        var corrupt = detector.Detect(accounts, "acc2");
        Assert.Equal("acc2", corrupt.MatchedAccountId);
        Assert.False(corrupt.IsUnknownAccount);
    }

    [Fact]
    public void AntigravityDetector_FlagsUnknownEmailWhileLegacyMethodFallsBack()
    {
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "google_accounts.json", """{"active":"stranger@gmail.com"}""");

        var accounts = new List<AccountEntry>
        {
            new() { Id = "acc2", Name = "Account 2", Email = "bob@example.com" }
        };

        var agDetector = new AntigravityAccountDetector(_sandbox.GeminiDir);
        var details = agDetector.Detect(accounts, "acc2");
        Assert.Equal("stranger@gmail.com", details.Email);
        Assert.Null(details.MatchedAccountId);
        Assert.True(details.IsUnknownAccount);

        var activeWrapper = new ActiveAccountDetector(_sandbox.AppDefinitions);
        Assert.Equal("acc2", activeWrapper.DetectActiveAccountId(AppKind.Antigravity, accounts, "acc2"));
    }

    [Fact]
    public void ClassicDetector_MatchesSingleUnambiguousEmailAndFallsBackWhenAmbiguous()
    {
        var levelDbDir = Path.Combine(_sandbox.ClassicUserDataDir, "Local Storage", "leveldb");
        Directory.CreateDirectory(levelDbDir);

        var logPath = Path.Combine(levelDbDir, "000005.log");
        File.WriteAllText(logPath, "binary-prefix{\"user\":{\"email\":\"bob@example.net\"}}binary-suffix");

        var accounts = new List<AccountEntry>
        {
            new() { Id = "acc1", Name = "Account 1", Email = "alice@example.net" },
            new() { Id = "acc2", Name = "Account 2", Email = "bob@example.net" }
        };

        var detector = new ClassicAccountDetector(_sandbox.ClassicUserDataDir);
        var single = detector.Detect(accounts, "acc1");
        Assert.Equal("bob@example.net", single.Email);
        Assert.Equal("acc2", single.MatchedAccountId);
        Assert.False(single.IsUnknownAccount);

        // Add second distinct email -> ambiguous -> falls back to configured active account.
        File.WriteAllText(
            Path.Combine(levelDbDir, "000006.ldb"),
            "{\"email\":\"alice@example.net\"}{\"email\":\"bob@example.net\"}");

        var ambiguous = detector.Detect(accounts, "acc1");
        Assert.Null(ambiguous.Email);
        Assert.Equal("acc1", ambiguous.MatchedAccountId);
        Assert.False(ambiguous.IsUnknownAccount);
        Assert.Equal("config", ambiguous.Source);
    }

    [Fact]
    public void ClassicDetector_FlagsUnknownUnambiguousEmail()
    {
        var idbDir = Path.Combine(_sandbox.ClassicUserDataDir, "IndexedDB", "https_chatgpt.com_0.indexeddb.leveldb");
        Directory.CreateDirectory(idbDir);
        File.WriteAllText(Path.Combine(idbDir, "000003.log"), "{\"email\":\"unknown-classic@gmail.com\"}");

        var accounts = new List<AccountEntry>
        {
            new() { Id = "acc1", Name = "Account 1", Email = "alice@example.net" }
        };

        var detector = new ClassicAccountDetector(_sandbox.ClassicUserDataDir);
        var result = detector.Detect(accounts, "acc1");
        Assert.Equal("unknown-classic@gmail.com", result.Email);
        Assert.True(result.IsUnknownAccount);
    }

    private static string BuildUnsignedJwt(object baseClaims, string planType, string accountId)
    {
        var headerJson = """{"alg":"RS256","typ":"JWT"}""";
        var claimsDict = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(baseClaims))!;
        claimsDict["https://api.openai.com/auth"] = new
        {
            chatgpt_plan_type = planType,
            chatgpt_account_id = accountId
        };

        var payloadJson = JsonSerializer.Serialize(claimsDict);
        return $"{Base64UrlEncode(headerJson)}.{Base64UrlEncode(payloadJson)}.sig";
    }

    private static string Base64UrlEncode(string json)
    {
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        return b64.TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
