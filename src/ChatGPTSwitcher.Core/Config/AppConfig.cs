using System.Text.Json.Serialization;
using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.Config;

/// <summary>
/// Persisted widget and account configuration.
/// </summary>
public sealed class AppConfig
{
    public double WindowX { get; set; } = 100;
    public double WindowY { get; set; } = 100;
    public bool Locked { get; set; }
    public bool AutoStart { get; set; }
    public bool CompactMode { get; set; }
    public bool LockScreenWallpaperEnabled { get; set; } = false;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreviousLockScreenImagePath { get; set; }

    public AppKind SelectedApp { get; set; } = AppKind.Classic;
    public CodexMode CodexMode { get; set; } = CodexMode.FolderSwap;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExportRootDirectory { get; set; }

    public Dictionary<AppKind, List<AccountEntry>> AccountsByApp { get; set; } = new();
    public Dictionary<AppKind, string?> ActiveAccount { get; set; } = new();

    /// <summary>
    /// Legacy flat account list from M1 config.json, read only for migration to <see cref="AccountsByApp"/>.
    /// </summary>
    [JsonInclude]
    [JsonPropertyName("accounts")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal List<AccountEntry>? LegacyAccounts { get; set; }

    /// <summary>
    /// Convenience accessor for Classic accounts (kept for backward compatibility).
    /// </summary>
    [JsonIgnore]
    public List<AccountEntry> Accounts
    {
        get => AccountsByApp.TryGetValue(AppKind.Classic, out var list) ? list : [];
        set => AccountsByApp[AppKind.Classic] = value ?? [];
    }

    public List<AccountEntry> GetAccounts(AppKind app)
    {
        if (!AccountsByApp.TryGetValue(app, out var list) || list is null)
        {
            list = [];
            AccountsByApp[app] = list;
        }

        return list;
    }

    /// <summary>
    /// Creates a new configuration populated with per-app seeded accounts.
    /// </summary>
    public static AppConfig CreateDefault()
    {
        return new AppConfig
        {
            AccountsByApp = CreateDefaultAccountsByApp(),
            ActiveAccount = new Dictionary<AppKind, string?>()
        };
    }

    public static Dictionary<AppKind, List<AccountEntry>> CreateDefaultAccountsByApp() => new()
    {
        [AppKind.Classic] = CreateDefaultAccounts(),
        [AppKind.CodexApp] = CreateDefaultAccounts(),
        [AppKind.Antigravity] = CreateDefaultAntigravityAccounts()
    };

    public static List<AccountEntry> CreateDefaultAccountsFor(AppKind app) => app switch
    {
        AppKind.Classic => CreateDefaultAccounts(),
        AppKind.CodexApp => CreateDefaultAccounts(),
        AppKind.Antigravity => CreateDefaultAntigravityAccounts(),
        _ => []
    };

    /// <summary>
    /// Returns the default placeholder list of ChatGPT accounts.
    /// </summary>
    public static List<AccountEntry> CreateDefaultAccounts() =>
    [
        new AccountEntry { Id = "account1", Name = "Account 1", Email = string.Empty },
        new AccountEntry { Id = "account2", Name = "Account 2", Email = string.Empty },
        new AccountEntry { Id = "account3", Name = "Account 3", Email = string.Empty }
    ];

    /// <summary>
    /// Returns the default placeholder list of Antigravity accounts.
    /// </summary>
    public static List<AccountEntry> CreateDefaultAntigravityAccounts() =>
    [
        new AccountEntry { Id = "primary", Name = "Primary", Email = string.Empty },
        new AccountEntry { Id = "secondary", Name = "Secondary", Email = string.Empty }
    ];

    public static List<AccountEntry> CloneAccounts(IEnumerable<AccountEntry> entries) =>
        entries.Select(e => new AccountEntry
        {
            Id = e.Id,
            Name = e.Name,
            Email = e.Email,
            Tag = e.Tag,
            Note = e.Note,
            CooldownUntilUtc = e.CooldownUntilUtc
        }).ToList();
}
