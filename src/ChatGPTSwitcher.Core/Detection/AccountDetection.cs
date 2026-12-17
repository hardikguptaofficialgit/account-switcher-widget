using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.Detection;

/// <summary>
/// Result of inspecting local application state for the currently signed-in account.
/// </summary>
public sealed record AccountDetectionResult(
    string? Email,
    string? MatchedAccountId,
    string? DisplayName,
    string? PlanType,
    bool IsUnknownAccount,
    string Source);

/// <summary>
/// Strictly read-only per-app detector for the currently signed-in account.
/// </summary>
public interface IAccountDetector
{
    AppKind App { get; }

    AccountDetectionResult Detect(
        IReadOnlyList<AccountEntry> accounts,
        string? configuredActiveAccountId);
}

internal static class AccountDetectionHelpers
{
    public static AccountEntry? MatchByEmail(IReadOnlyList<AccountEntry> accounts, string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        var normalized = email.Trim();
        return accounts.FirstOrDefault(a =>
            !string.IsNullOrWhiteSpace(a.Email) &&
            string.Equals(a.Email.Trim(), normalized, StringComparison.OrdinalIgnoreCase));
    }

    public static string? ReadAllTextShared(string path, int maxBytes = 4 * 1024 * 1024)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        var bytesToRead = (int)Math.Min(stream.Length, maxBytes);
        var buffer = new byte[bytesToRead];
        var offset = 0;
        while (offset < bytesToRead)
        {
            var read = stream.Read(buffer, offset, bytesToRead - offset);
            if (read <= 0)
            {
                break;
            }

            offset += read;
        }

        return Encoding.UTF8.GetString(buffer, 0, offset);
    }
}

/// <summary>
/// Detects the active ChatGPT App (Codex) account by decoding only the payload segment
/// of id_token from %USERPROFILE%\.codex\auth.json in memory. Never logs raw tokens.
/// </summary>
public sealed class CodexAccountDetector : IAccountDetector
{
    private readonly string _codexHomeDir;

    public CodexAccountDetector(string? codexHomeDir = null)
    {
        _codexHomeDir = !string.IsNullOrWhiteSpace(codexHomeDir)
            ? codexHomeDir
            : AppDefinitions.CreateDefault()[AppKind.CodexApp].LiveDirs
                .First(d => d.SlotKey == AppDefinitions.CodexHomeSlotKey).Path;
    }

    public AppKind App => AppKind.CodexApp;

    public AccountDetectionResult Detect(
        IReadOnlyList<AccountEntry> accounts,
        string? configuredActiveAccountId)
    {
        ArgumentNullException.ThrowIfNull(accounts);

        var authPath = Path.Combine(_codexHomeDir, "auth.json");
        var decoded = TryReadIdentityFromAuthJson(authPath);
        if (decoded is null || string.IsNullOrWhiteSpace(decoded.Email))
        {
            return new AccountDetectionResult(
                Email: null,
                MatchedAccountId: configuredActiveAccountId,
                DisplayName: null,
                PlanType: decoded?.PlanType,
                IsUnknownAccount: false,
                Source: "config");
        }

        var matched = AccountDetectionHelpers.MatchByEmail(accounts, decoded.Email);
        return new AccountDetectionResult(
            Email: decoded.Email,
            MatchedAccountId: matched?.Id,
            DisplayName: decoded.DisplayName,
            PlanType: decoded.PlanType,
            IsUnknownAccount: matched is null,
            Source: "codex/auth.json");
    }

    internal static CodexJwtIdentity? TryReadIdentityFromAuthJson(string authPath)
    {
        if (!File.Exists(authPath))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(
                authPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? idToken = null;
            if (doc.RootElement.TryGetProperty("tokens", out var tokens) &&
                tokens.ValueKind == JsonValueKind.Object &&
                tokens.TryGetProperty("id_token", out var idTokenProp) &&
                idTokenProp.ValueKind == JsonValueKind.String)
            {
                idToken = idTokenProp.GetString();
            }
            else if (doc.RootElement.TryGetProperty("id_token", out var rootTokenProp) &&
                     rootTokenProp.ValueKind == JsonValueKind.String)
            {
                idToken = rootTokenProp.GetString();
            }

            return DecodeJwtPayload(idToken);
        }
        catch
        {
            return null;
        }
    }

    internal static CodexJwtIdentity? DecodeJwtPayload(string? jwt)
    {
        if (string.IsNullOrWhiteSpace(jwt))
        {
            return null;
        }

        var firstDot = jwt.IndexOf('.');
        if (firstDot <= 0)
        {
            return null;
        }

        var secondDot = jwt.IndexOf('.', firstDot + 1);
        if (secondDot <= firstDot + 1)
        {
            return null;
        }

        var payloadSegment = jwt.AsSpan(firstDot + 1, secondDot - firstDot - 1);
        if (payloadSegment.IsEmpty)
        {
            return null;
        }

        try
        {
            var payloadBytes = DecodeBase64Url(payloadSegment);
            using var payloadDoc = JsonDocument.Parse(payloadBytes);
            var root = payloadDoc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var email = GetOptionalString(root, "email");
            var name = GetOptionalString(root, "name");
            string? planType = null;
            string? accountId = null;

            if (root.TryGetProperty("https://api.openai.com/auth", out var authClaim) &&
                authClaim.ValueKind == JsonValueKind.Object)
            {
                planType = GetOptionalString(authClaim, "chatgpt_plan_type");
                accountId = GetOptionalString(authClaim, "chatgpt_account_id");
            }

            return new CodexJwtIdentity(email, name, planType, accountId);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] DecodeBase64Url(ReadOnlySpan<char> input)
    {
        var paddedLength = input.Length + ((4 - input.Length % 4) % 4);
        var buffer = new char[paddedLength];
        for (var i = 0; i < input.Length; i++)
        {
            buffer[i] = input[i] switch
            {
                '-' => '+',
                '_' => '/',
                _ => input[i]
            };
        }

        for (var i = input.Length; i < paddedLength; i++)
        {
            buffer[i] = '=';
        }

        return Convert.FromBase64CharArray(buffer, 0, paddedLength);
    }

    private static string? GetOptionalString(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var prop) &&
            prop.ValueKind == JsonValueKind.String)
        {
            var value = prop.GetString();
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        return null;
    }

    internal sealed record CodexJwtIdentity(
        string? Email,
        string? DisplayName,
        string? PlanType,
        string? AccountId);
}

/// <summary>
/// Detects the active Antigravity account from %USERPROFILE%\.gemini\google_accounts.json.
/// </summary>
public sealed class AntigravityAccountDetector : IAccountDetector
{
    private readonly string _geminiDir;

    public AntigravityAccountDetector(string? geminiDir = null)
    {
        _geminiDir = !string.IsNullOrWhiteSpace(geminiDir)
            ? geminiDir
            : AppDefinitions.CreateDefault()[AppKind.Antigravity].LiveFileSets
                .First(s => s.SlotKey == AppDefinitions.GeminiSlotKey).DirectoryPath;
    }

    public AppKind App => AppKind.Antigravity;

    public AccountDetectionResult Detect(
        IReadOnlyList<AccountEntry> accounts,
        string? configuredActiveAccountId)
    {
        ArgumentNullException.ThrowIfNull(accounts);

        var activeEmail = TryReadActiveEmail();
        if (string.IsNullOrWhiteSpace(activeEmail))
        {
            return new AccountDetectionResult(
                Email: null,
                MatchedAccountId: configuredActiveAccountId,
                DisplayName: null,
                PlanType: null,
                IsUnknownAccount: false,
                Source: "config");
        }

        var matched = AccountDetectionHelpers.MatchByEmail(accounts, activeEmail);
        return new AccountDetectionResult(
            Email: activeEmail,
            MatchedAccountId: matched?.Id,
            DisplayName: null,
            PlanType: null,
            IsUnknownAccount: matched is null,
            Source: "gemini/google_accounts.json");
    }

    private string? TryReadActiveEmail()
    {
        if (string.IsNullOrWhiteSpace(_geminiDir))
        {
            return null;
        }

        var accountsFilePath = Path.Combine(_geminiDir, "google_accounts.json");
        if (!File.Exists(accountsFilePath))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(
                accountsFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("active", out var activeProp) &&
                activeProp.ValueKind == JsonValueKind.String)
            {
                var email = activeProp.GetString();
                return string.IsNullOrWhiteSpace(email) ? null : email.Trim();
            }
        }
        catch
        {
            // Strictly best-effort.
        }

        return null;
    }
}

/// <summary>
/// Detects ChatGPT Classic active account. Scans Local Storage / IndexedDB read-only
/// only for an unambiguous email match, falling back primarily to configured ActiveAccount.
/// </summary>
public sealed partial class ClassicAccountDetector : IAccountDetector
{
    private const int MaxFilesPerFolder = 4;
    private const int MaxBytesPerFile = 2 * 1024 * 1024;

    private static readonly string[] IgnoredDomains =
    [
        "example.com",
        "sentry.io",
        "openai.com",
        "chatgpt.com",
        "w3.org"
    ];

    private readonly string _classicUserDataDir;

    public ClassicAccountDetector(string? classicUserDataDir = null)
    {
        _classicUserDataDir = !string.IsNullOrWhiteSpace(classicUserDataDir)
            ? classicUserDataDir
            : AppDefinitions.CreateDefault()[AppKind.Classic].LiveDirs[0].Path;
    }

    public AppKind App => AppKind.Classic;

    public AccountDetectionResult Detect(
        IReadOnlyList<AccountEntry> accounts,
        string? configuredActiveAccountId)
    {
        ArgumentNullException.ThrowIfNull(accounts);

        var unambiguousEmail = TryScanUnambiguousEmail();
        if (string.IsNullOrWhiteSpace(unambiguousEmail))
        {
            return new AccountDetectionResult(
                Email: null,
                MatchedAccountId: configuredActiveAccountId,
                DisplayName: null,
                PlanType: null,
                IsUnknownAccount: false,
                Source: "config");
        }

        var matched = AccountDetectionHelpers.MatchByEmail(accounts, unambiguousEmail);
        return new AccountDetectionResult(
            Email: unambiguousEmail,
            MatchedAccountId: matched?.Id ?? configuredActiveAccountId,
            DisplayName: null,
            PlanType: null,
            IsUnknownAccount: matched is null,
            Source: "classic/leveldb");
    }

    private string? TryScanUnambiguousEmail()
    {
        if (string.IsNullOrWhiteSpace(_classicUserDataDir) || !Directory.Exists(_classicUserDataDir))
        {
            return null;
        }

        var candidateDirs = new[]
        {
            Path.Combine(_classicUserDataDir, "Local Storage", "leveldb"),
            Path.Combine(_classicUserDataDir, "IndexedDB", "https_chatgpt.com_0.indexeddb.leveldb")
        };

        var foundEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dir in candidateDirs)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            try
            {
                var files = new DirectoryInfo(dir)
                    .EnumerateFiles()
                    .Where(f => f.Extension.Equals(".ldb", StringComparison.OrdinalIgnoreCase) ||
                                f.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Take(MaxFilesPerFolder);

                foreach (var file in files)
                {
                    var text = ReadAsciiAndUtf16TextShared(file.FullName);
                    if (string.IsNullOrEmpty(text))
                    {
                        continue;
                    }

                    foreach (Match match in EmailFieldRegex().Matches(text))
                    {
                        var email = match.Groups["email"].Value.Trim();
                        if (IsCandidateUserEmail(email))
                        {
                            foundEmails.Add(email);
                            if (foundEmails.Count > 1)
                            {
                                // Multiple emails cached in Chromium storage -> ambiguous, fall back to config.
                                return null;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Best-effort read-only scan.
            }
        }

        return foundEmails.Count == 1 ? foundEmails.First() : null;
    }

    private static string? ReadAsciiAndUtf16TextShared(string path)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var len = (int)Math.Min(stream.Length, MaxBytesPerFile);
            if (len <= 0)
            {
                return null;
            }

            var bytes = new byte[len];
            var offset = 0;
            while (offset < len)
            {
                var read = stream.Read(bytes, offset, len - offset);
                if (read <= 0)
                {
                    break;
                }

                offset += read;
            }

            return Encoding.UTF8.GetString(bytes, 0, offset);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsCandidateUserEmail(string email)
    {
        var atIndex = email.IndexOf('@');
        if (atIndex <= 0 || atIndex >= email.Length - 3)
        {
            return false;
        }

        var local = email[..atIndex];
        var domain = email[(atIndex + 1)..];
        if (local.StartsWith("noreply", StringComparison.OrdinalIgnoreCase) ||
            local.StartsWith("no-reply", StringComparison.OrdinalIgnoreCase) ||
            local.StartsWith("support", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var ignored in IgnoredDomains)
        {
            if (domain.Equals(ignored, StringComparison.OrdinalIgnoreCase) ||
                domain.EndsWith("." + ignored, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    [GeneratedRegex("\"email\"\\s*:\\s*\"(?<email>[A-Za-z0-9._%+\\-]+@[A-Za-z0-9.\\-]+\\.[A-Za-z]{2,})\"", RegexOptions.Compiled)]
    private static partial Regex EmailFieldRegex();
}
