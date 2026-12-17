using System.Text.Json.Serialization;

namespace ChatGPTSwitcher.Core.Models;

/// <summary>
/// Supported desktop applications.
/// </summary>
public enum AppKind
{
    Classic,
    CodexApp,
    Antigravity
}

/// <summary>
/// Switching strategy for the Codex desktop app.
/// </summary>
public enum CodexMode
{
    FolderSwap,
    SideBySide
}

/// <summary>
/// Represents a configured ChatGPT account entry.
/// </summary>
public sealed class AccountEntry
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Tag { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? CooldownUntilUtc { get; set; }
}

/// <summary>
/// Represents a single live profile directory with a stable snapshot slot key and optional excluded cache directories.
/// </summary>
public sealed record LiveDirectorySlot(
    string SlotKey,
    string Path,
    IReadOnlySet<string>? ExcludedDirectoryNames = null);

/// <summary>
/// Represents a set of individual live files inside a shared directory (only listed files are snapshotted/swapped).
/// </summary>
public sealed record LiveFileSetSlot(
    string SlotKey,
    string DirectoryPath,
    IReadOnlyList<string> FileNames);

/// <summary>
/// Represents a Windows Credential Manager generic target stored in the snapshot.
/// </summary>
public sealed record CredentialSlot(
    string SlotKey,
    string TargetName);

/// <summary>
/// Describes an application's identity, process names, launch targets, and live profile slots.
/// </summary>
public sealed class AppDefinition
{
    public AppKind Kind { get; }
    public string DisplayName { get; }
    public string Aumid { get; }
    public string? LaunchExePath { get; }
    public string? OptionalLaunchShortcutPath { get; }
    public IReadOnlyList<string> ProcessNames { get; }
    public IReadOnlyList<string> BusyGuardProcessNames { get; }
    public IReadOnlyList<LiveDirectorySlot> LiveDirs { get; }
    public IReadOnlyList<LiveFileSetSlot> LiveFileSets { get; }
    public CredentialSlot? Credential { get; }

    public AppDefinition(
        AppKind kind,
        string displayName,
        string aumid,
        IReadOnlyList<string> processNames,
        IReadOnlyList<LiveDirectorySlot> liveDirs,
        IReadOnlyList<LiveFileSetSlot>? liveFileSets = null,
        CredentialSlot? credential = null,
        IReadOnlyList<string>? busyGuardProcessNames = null,
        string? launchExePath = null,
        string? optionalLaunchShortcutPath = null)
    {
        Kind = kind;
        DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
        Aumid = aumid ?? throw new ArgumentNullException(nameof(aumid));
        ProcessNames = processNames ?? throw new ArgumentNullException(nameof(processNames));
        LiveDirs = liveDirs ?? throw new ArgumentNullException(nameof(liveDirs));
        LiveFileSets = liveFileSets ?? [];
        Credential = credential;
        BusyGuardProcessNames = busyGuardProcessNames ?? [];
        LaunchExePath = launchExePath;
        OptionalLaunchShortcutPath = optionalLaunchShortcutPath;
    }
}

/// <summary>
/// Factory for default and path-overridden application definitions.
/// </summary>
public static class AppDefinitions
{
    public const string ClassicAumid = "OpenAI.ChatGPT-Desktop_2p2nqsd0c76g0!ChatGPT";
    public const string CodexAppAumid = "OpenAI.Codex_2p2nqsd0c76g0!App";
    public const string AntigravityCredentialTarget = "gemini:antigravity-unified";

    public const string UserDataSlotKey = "userdata";
    public const string CodexHomeSlotKey = "codexhome";
    public const string AntigravityAppSlotKey = "app";
    public const string AntigravityIdeSlotKey = "ide";
    public const string GeminiSlotKey = "gemini";
    public const string CredentialSlotKey = "cred";

    public static IReadOnlyList<string> GeminiFileNames { get; } =
    [
        "google_accounts.json",
        "oauth_creds.json",
        "state.json"
    ];

    public static IReadOnlySet<string> AntigravityExcludedDirectories { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Cache",
            "Code Cache",
            "GPUCache",
            "DawnGraphiteCache",
            "DawnWebGPUCache",
            "GPUPersistentCache",
            "GrShaderCache",
            "ShaderCache",
            "CachedData",
            "CachedExtensionVSIXs",
            "logs",
            "Crashpad"
        };

    /// <summary>
    /// Creates default application definitions bound to real Windows profile directories.
    /// For production UI use only; tests should inject temp paths.
    /// </summary>
    public static IReadOnlyDictionary<AppKind, AppDefinition> CreateDefault()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var classicLiveDir = Path.Combine(
            localAppData,
            "Packages",
            "OpenAI.ChatGPT-Desktop_2p2nqsd0c76g0",
            "LocalCache",
            "Roaming",
            "ChatGPT");

        var codexUserDataDir = Path.Combine(
            localAppData,
            "Packages",
            "OpenAI.Codex_2p2nqsd0c76g0",
            "LocalCache",
            "Roaming",
            "Codex",
            "web",
            "Codex");

        var codexHomeDir = Path.Combine(userProfile, ".codex");
        var antigravityAppDir = Path.Combine(appData, "Antigravity");
        var antigravityIdeDir = Path.Combine(appData, "Antigravity IDE");
        var geminiDir = Path.Combine(userProfile, ".gemini");
        var antigravityExePath = Path.Combine(localAppData, "Programs", "antigravity", "Antigravity.exe");
        var antigravityIdeShortcutPath = Path.Combine(
            appData,
            "Microsoft",
            "Windows",
            "Start Menu",
            "Programs",
            "Antigravity IDE",
            "Antigravity IDE.lnk");

        return Create(
            classicLiveDir,
            codexUserDataDir,
            codexHomeDir,
            antigravityAppDir,
            antigravityIdeDir,
            geminiDir,
            antigravityExePath,
            antigravityIdeShortcutPath);
    }

    /// <summary>
    /// Creates application definitions for Classic and CodexApp with explicit live directory paths.
    /// </summary>
    public static IReadOnlyDictionary<AppKind, AppDefinition> Create(
        string classicUserDataDir,
        string codexUserDataDir,
        string codexHomeDir)
    {
        var classic = CreateClassicDefinition(classicUserDataDir);
        var codex = CreateCodexDefinition(codexUserDataDir, codexHomeDir);

        return new Dictionary<AppKind, AppDefinition>
        {
            [AppKind.Classic] = classic,
            [AppKind.CodexApp] = codex
        };
    }

    /// <summary>
    /// Creates application definitions for all supported apps with explicit paths (for testing or custom layouts).
    /// </summary>
    public static IReadOnlyDictionary<AppKind, AppDefinition> Create(
        string classicUserDataDir,
        string codexUserDataDir,
        string codexHomeDir,
        string antigravityAppDir,
        string antigravityIdeDir,
        string geminiDir,
        string? antigravityExePath = null,
        string? antigravityIdeShortcutPath = null)
    {
        var classic = CreateClassicDefinition(classicUserDataDir);
        var codex = CreateCodexDefinition(codexUserDataDir, codexHomeDir);
        var antigravity = new AppDefinition(
            AppKind.Antigravity,
            "Antigravity",
            string.Empty,
            ["Antigravity", "Antigravity IDE"],
            [
                new LiveDirectorySlot(AntigravityAppSlotKey, antigravityAppDir, AntigravityExcludedDirectories),
                new LiveDirectorySlot(AntigravityIdeSlotKey, antigravityIdeDir, AntigravityExcludedDirectories)
            ],
            [
                new LiveFileSetSlot(GeminiSlotKey, geminiDir, GeminiFileNames)
            ],
            new CredentialSlot(CredentialSlotKey, AntigravityCredentialTarget),
            ["agy"],
            antigravityExePath,
            antigravityIdeShortcutPath);

        return new Dictionary<AppKind, AppDefinition>
        {
            [AppKind.Classic] = classic,
            [AppKind.CodexApp] = codex,
            [AppKind.Antigravity] = antigravity
        };
    }

    private static AppDefinition CreateClassicDefinition(string classicUserDataDir) =>
        new(
            AppKind.Classic,
            "ChatGPT Classic",
            ClassicAumid,
            ["ChatGPT Classic"],
            [new LiveDirectorySlot(UserDataSlotKey, classicUserDataDir)]);

    private static AppDefinition CreateCodexDefinition(string codexUserDataDir, string codexHomeDir) =>
        new(
            AppKind.CodexApp,
            "ChatGPT",
            CodexAppAumid,
            ["ChatGPT"],
            [
                new LiveDirectorySlot(UserDataSlotKey, codexUserDataDir),
                new LiveDirectorySlot(CodexHomeSlotKey, codexHomeDir)
            ]);
}
