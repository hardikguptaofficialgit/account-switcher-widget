using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.Detection;

/// <summary>
/// Detects the currently active account for an application using strictly read-only inspection.
/// </summary>
public interface IActiveAccountDetector
{
    string? DetectActiveAccountId(
        AppKind app,
        IReadOnlyList<AccountEntry> accounts,
        string? configuredActiveAccountId);
}

/// <summary>
/// Default read-only active account detector delegating to per-app <see cref="IAccountDetector"/> instances.
/// </summary>
public sealed class ActiveAccountDetector : IActiveAccountDetector
{
    private readonly IReadOnlyDictionary<AppKind, IAccountDetector> _detectors;

    public ActiveAccountDetector(IReadOnlyDictionary<AppKind, AppDefinition>? appDefinitions = null)
    {
        var defs = appDefinitions ?? AppDefinitions.CreateDefault();

        var classicDir = defs.TryGetValue(AppKind.Classic, out var classicDef) && classicDef.LiveDirs.Count > 0
            ? classicDef.LiveDirs[0].Path
            : null;
        var codexHomeDir = defs.TryGetValue(AppKind.CodexApp, out var codexDef)
            ? codexDef.LiveDirs.FirstOrDefault(d => string.Equals(d.SlotKey, AppDefinitions.CodexHomeSlotKey, StringComparison.OrdinalIgnoreCase))?.Path
            : null;
        var geminiDir = defs.TryGetValue(AppKind.Antigravity, out var agDef)
            ? agDef.LiveFileSets.FirstOrDefault(s => string.Equals(s.SlotKey, AppDefinitions.GeminiSlotKey, StringComparison.OrdinalIgnoreCase))?.DirectoryPath
            : null;

        _detectors = new Dictionary<AppKind, IAccountDetector>
        {
            [AppKind.Classic] = new ClassicAccountDetector(classicDir),
            [AppKind.CodexApp] = new CodexAccountDetector(codexHomeDir),
            [AppKind.Antigravity] = new AntigravityAccountDetector(geminiDir)
        };
    }

    public ActiveAccountDetector(IEnumerable<IAccountDetector> detectors)
    {
        ArgumentNullException.ThrowIfNull(detectors);
        _detectors = detectors.ToDictionary(d => d.App);
    }

    public AccountDetectionResult DetectDetails(
        AppKind app,
        IReadOnlyList<AccountEntry> accounts,
        string? configuredActiveAccountId)
    {
        ArgumentNullException.ThrowIfNull(accounts);

        if (_detectors.TryGetValue(app, out var detector))
        {
            return detector.Detect(accounts, configuredActiveAccountId);
        }

        return new AccountDetectionResult(
            Email: null,
            MatchedAccountId: configuredActiveAccountId,
            DisplayName: null,
            PlanType: null,
            IsUnknownAccount: false,
            Source: "config");
    }

    public string? DetectActiveAccountId(
        AppKind app,
        IReadOnlyList<AccountEntry> accounts,
        string? configuredActiveAccountId)
    {
        var details = DetectDetails(app, accounts, configuredActiveAccountId);
        return details.MatchedAccountId ?? configuredActiveAccountId;
    }
}
