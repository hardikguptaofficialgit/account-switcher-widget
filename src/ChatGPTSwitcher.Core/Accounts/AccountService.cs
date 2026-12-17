using System.Text;
using ChatGPTSwitcher.Core.Config;
using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.Profiles;

namespace ChatGPTSwitcher.Core.Accounts;

/// <summary>
/// Manages per-app account entries (add, edit/rename, remove with snapshot archiving).
/// </summary>
public sealed class AccountService
{
    private readonly ConfigStore _configStore;
    private readonly ProfileStore _profileStore;
    private readonly Func<DateTimeOffset> _utcNow;

    public AccountService(
        ConfigStore configStore,
        ProfileStore profileStore,
        Func<DateTimeOffset>? utcNow = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public IReadOnlyList<AccountEntry> List(AppKind app)
    {
        var config = _configStore.Load();
        return config.GetAccounts(app);
    }

    /// <summary>
    /// Adds a new account to <paramref name="app"/> with a unique slug ID and persists configuration.
    /// </summary>
    public string Add(
        AppKind app,
        string name,
        string? email = null,
        string? tag = null,
        string? note = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var config = _configStore.Load();
        var accounts = config.GetAccounts(app);

        var existingIds = new HashSet<string>(accounts.Select(a => a.Id), StringComparer.OrdinalIgnoreCase);
        var baseSlug = CreateSlug(name);
        var id = AllocateUniqueId(app, baseSlug, existingIds);

        accounts.Add(new AccountEntry
        {
            Id = id,
            Name = name.Trim(),
            Email = (email ?? string.Empty).Trim(),
            Tag = NormalizeOptionalText(tag),
            Note = NormalizeOptionalText(note)
        });

        _configStore.Save(config);
        return id;
    }

    /// <summary>
    /// Updates the name, email, tag, or note of an existing account for <paramref name="app"/> and persists configuration.
    /// </summary>
    public void Edit(
        AppKind app,
        string id,
        string name,
        string? email = null,
        string? tag = null,
        string? note = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var config = _configStore.Load();
        var accounts = config.GetAccounts(app);
        var entry = accounts.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"Account '{id}' not found for {app}.");

        entry.Name = name.Trim();
        entry.Email = (email ?? string.Empty).Trim();
        if (tag is not null)
        {
            entry.Tag = NormalizeOptionalText(tag);
        }

        if (note is not null)
        {
            entry.Note = NormalizeOptionalText(note);
        }

        _configStore.Save(config);
    }

    /// <summary>
    /// Marks an account as exhausted for <paramref name="duration"/> and persists the UTC expiry timestamp.
    /// </summary>
    public DateTimeOffset SetCooldown(AppKind app, string id, TimeSpan duration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), "Cooldown duration must be positive.");
        }

        var config = _configStore.Load();
        var accounts = config.GetAccounts(app);
        var entry = accounts.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"Account '{id}' not found for {app}.");

        var until = _utcNow().ToUniversalTime().Add(duration);
        entry.CooldownUntilUtc = until;
        _configStore.Save(config);
        return until;
    }

    /// <summary>
    /// Clears any active cooldown for the given account and persists configuration.
    /// </summary>
    public void ClearCooldown(AppKind app, string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var config = _configStore.Load();
        var accounts = config.GetAccounts(app);
        var entry = accounts.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"Account '{id}' not found for {app}.");

        if (entry.CooldownUntilUtc is not null)
        {
            entry.CooldownUntilUtc = null;
            _configStore.Save(config);
        }
    }

    /// <summary>
    /// Clears any expired cooldown timestamps across all apps. Returns true if configuration was updated.
    /// </summary>
    public bool ClearExpiredCooldowns()
    {
        var now = _utcNow().ToUniversalTime();
        var config = _configStore.Load();
        var changed = false;

        foreach (var list in config.AccountsByApp.Values)
        {
            foreach (var entry in list)
            {
                if (entry.CooldownUntilUtc is { } until && until <= now)
                {
                    entry.CooldownUntilUtc = null;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            _configStore.Save(config);
        }

        return changed;
    }

    /// <summary>
    /// Formats remaining cooldown time (e.g. "4h 12m" or "2d 3h"), returning null if expired or unset.
    /// </summary>
    public static string? FormatCooldownRemaining(DateTimeOffset? cooldownUntilUtc, DateTimeOffset nowUtc)
    {
        if (cooldownUntilUtc is null)
        {
            return null;
        }

        var remaining = cooldownUntilUtc.Value.ToUniversalTime() - nowUtc.ToUniversalTime();
        if (remaining <= TimeSpan.Zero)
        {
            return null;
        }

        if (remaining.TotalDays >= 1)
        {
            var days = (int)remaining.TotalDays;
            return $"{days}d {remaining.Hours}h";
        }

        if (remaining.TotalHours >= 1)
        {
            var hours = (int)remaining.TotalHours;
            return $"{hours}h {remaining.Minutes}m";
        }

        if (remaining.TotalMinutes >= 1)
        {
            return $"{(int)remaining.TotalMinutes}m";
        }

        return "<1m";
    }

    /// <summary>
    /// Removes an inactive account from <paramref name="app"/>, archiving its snapshot folder to profiles\_removed.
    /// </summary>
    public void Remove(AppKind app, string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var config = _configStore.Load();
        if (config.ActiveAccount.TryGetValue(app, out var activeId) &&
            string.Equals(activeId, id, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Cannot remove active account '{id}' for {app}.");
        }

        var accounts = config.GetAccounts(app);
        var index = accounts.FindIndex(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            throw new KeyNotFoundException($"Account '{id}' not found for {app}.");
        }

        var entry = accounts[index];
        _profileStore.ArchiveRemovedAccountSnapshot(app, entry.Id);

        accounts.RemoveAt(index);
        _configStore.Save(config);
    }

    private string AllocateUniqueId(AppKind app, string baseSlug, HashSet<string> existingIds)
    {
        var candidate = baseSlug;
        var suffix = 2;

        while (existingIds.Contains(candidate) ||
               Directory.Exists(_profileStore.GetAccountDirectory(app, candidate)))
        {
            candidate = $"{baseSlug}-{suffix}";
            suffix++;
        }

        return candidate;
    }

    private static string CreateSlug(string name)
    {
        var sb = new StringBuilder(name.Length);
        var pendingHyphen = false;

        foreach (var ch in name.Trim().ToLowerInvariant())
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
            {
                if (pendingHyphen && sb.Length > 0)
                {
                    sb.Append('-');
                }

                sb.Append(ch);
                pendingHyphen = false;
            }
            else
            {
                pendingHyphen = true;
            }
        }

        return sb.Length > 0 ? sb.ToString() : "account";
    }

    private static string? NormalizeOptionalText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim();
    }
}
