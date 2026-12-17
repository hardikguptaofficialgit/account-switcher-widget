using System.Text.Json;
using System.Text.Json.Serialization;
using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.Usage;

/// <summary>
/// Persists last-known usage snapshots per (AppKind, AccountId) in usage-cache.json
/// so inactive accounts display their last-seen 5h and weekly meters.
/// </summary>
public sealed class UsageCacheStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();

    public string RootDirectory { get; }
    public string CachePath { get; }

    public UsageCacheStore(string? rootDirectory = null)
    {
        RootDirectory = string.IsNullOrWhiteSpace(rootDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ChatGPTSwitcher")
            : rootDirectory;
        CachePath = Path.Combine(RootDirectory, "usage-cache.json");
    }

    public static string GetKey(AppKind app, string accountId) => $"{app}:{accountId}";

    public Dictionary<string, UsageSnapshot> Load()
    {
        lock (_sync)
        {
            if (!File.Exists(CachePath))
            {
                return new Dictionary<string, UsageSnapshot>(StringComparer.OrdinalIgnoreCase);
            }

            try
            {
                var json = File.ReadAllText(CachePath);
                var loaded = JsonSerializer.Deserialize<Dictionary<string, UsageSnapshot>>(json, SerializerOptions);
                return loaded is null
                    ? new Dictionary<string, UsageSnapshot>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, UsageSnapshot>(loaded, StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                return new Dictionary<string, UsageSnapshot>(StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    public UsageSnapshot? Get(AppKind app, string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return null;
        }

        var map = Load();
        return map.TryGetValue(GetKey(app, accountId), out var snapshot) ? snapshot : null;
    }

    public void Set(AppKind app, string accountId, UsageSnapshot snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentNullException.ThrowIfNull(snapshot);

        lock (_sync)
        {
            var map = Load();
            map[GetKey(app, accountId)] = snapshot;
            SaveInternal(map);
        }
    }

    public void Save(IReadOnlyDictionary<string, UsageSnapshot> cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        lock (_sync)
        {
            SaveInternal(new Dictionary<string, UsageSnapshot>(cache, StringComparer.OrdinalIgnoreCase));
        }
    }

    private void SaveInternal(Dictionary<string, UsageSnapshot> cache)
    {
        Directory.CreateDirectory(RootDirectory);
        var tempPath = Path.Combine(RootDirectory, $"usage-cache.json.tmp.{Guid.NewGuid():N}");
        var json = JsonSerializer.Serialize(cache, SerializerOptions);

        try
        {
            File.WriteAllText(tempPath, json);
            if (File.Exists(CachePath))
            {
                File.Replace(tempPath, CachePath, destinationBackupFileName: null);
            }
            else
            {
                File.Move(tempPath, CachePath);
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort cleanup.
                }
            }
        }
    }
}
