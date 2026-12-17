using ChatGPTSwitcher.Core.Detection;
using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.Tests.TestDoubles;

namespace ChatGPTSwitcher.Core.Tests;

public sealed class ActiveAccountDetectorTests : IDisposable
{
    private readonly TempTestSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public void DetectActiveAccountId_AntigravityMatchesEmailReadOnlyEvenWithSharedOpenHandle()
    {
        var accountsFile = Path.Combine(_sandbox.GeminiDir, "google_accounts.json");
        TempTestSandbox.WriteFile(
            _sandbox.GeminiDir,
            "google_accounts.json",
            """
            {
              "active": "bob@example.com",
              "old": ["alice@example.com"]
            }
            """);

        var accounts = new List<AccountEntry>
        {
            new() { Id = "acc1", Name = "Account 1", Email = "alice@example.com" },
            new() { Id = "acc2", Name = "Account 2", Email = "BOB@EXAMPLE.COM" }
        };

        var detector = new ActiveAccountDetector(_sandbox.AppDefinitions);

        // Hold an open FileStream with ReadWrite|Delete sharing to verify detector never locks or fails.
        using var concurrentHandle = new FileStream(
            accountsFile,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete);

        var detected = detector.DetectActiveAccountId(AppKind.Antigravity, accounts, "acc1");
        Assert.Equal("acc2", detected);
    }

    [Fact]
    public void DetectActiveAccountId_AntigravityFallsBackWhenMissingCorruptOrUnknown()
    {
        var accounts = new List<AccountEntry>
        {
            new() { Id = "acc1", Name = "Account 1", Email = "alice@example.com" }
        };
        var detector = new ActiveAccountDetector(_sandbox.AppDefinitions);

        // Missing file -> fallback.
        Assert.Equal("acc1", detector.DetectActiveAccountId(AppKind.Antigravity, accounts, "acc1"));

        // Corrupt JSON -> fallback.
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "google_accounts.json", "{ broken");
        Assert.Equal("acc1", detector.DetectActiveAccountId(AppKind.Antigravity, accounts, "acc1"));

        // Unknown email -> fallback.
        TempTestSandbox.WriteFile(_sandbox.GeminiDir, "google_accounts.json", """{"active":"other@example.com"}""");
        Assert.Equal("acc1", detector.DetectActiveAccountId(AppKind.Antigravity, accounts, "acc1"));
    }

    [Fact]
    public void DetectActiveAccountId_ClassicAndCodexUseConfiguredActiveOnly()
    {
        var accounts = new List<AccountEntry>
        {
            new() { Id = "acc1", Name = "Account 1", Email = "alice@example.com" }
        };
        var detector = new ActiveAccountDetector(_sandbox.AppDefinitions);

        Assert.Equal("acc1", detector.DetectActiveAccountId(AppKind.Classic, accounts, "acc1"));
        Assert.Null(detector.DetectActiveAccountId(AppKind.CodexApp, accounts, null));
    }
}
