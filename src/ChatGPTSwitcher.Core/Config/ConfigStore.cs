using System.Text.Json;
using System.Text.Json.Serialization;
using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.Config;

/// <summary>
/// Loads and atomically persists <see cref="AppConfig"/> in config.json.
/// </summary>
public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public string RootDirectory { get; }
    public string ConfigPath { get; }

    public ConfigStore(string? rootDirectory = null)
    {
        RootDirectory = string.IsNullOrWhiteSpace(rootDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ChatGPTSwitcher")
            : rootDirectory;

        ConfigPath = Path.Combine(RootDirectory, "config.json");
    }

    /// <summary>
    /// Loads configuration, seeding defaults if missing or recovering from corrupt JSON.
    /// </summary>
    public AppConfig Load()
    {
        Directory.CreateDirectory(RootDirectory);

        if (!File.Exists(ConfigPath))
        {
            var seeded = AppConfig.CreateDefault();
            Save(seeded);
            return seeded;
        }

        try
        {
            var json = File.ReadAllText(ConfigPath);
            var config = JsonSerializer.Deserialize<AppConfig>(json, SerializerOptions);
            if (config is null)
            {
                return RecoverCorruptConfig();
            }

            config.ActiveAccount ??= new();
            config.AccountsByApp ??= new();

            var needsSave = MigrateOrSeedAccounts(config);
            if (needsSave)
            {
                Save(config);
            }

            return config;
        }
        catch (JsonException)
        {
            return RecoverCorruptConfig();
        }
    }

    /// <summary>
    /// Atomically writes configuration to disk via a temporary file and replace/move.
    /// </summary>
    public void Save(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Directory.CreateDirectory(RootDirectory);

        var tempPath = Path.Combine(RootDirectory, $"config.json.tmp.{Guid.NewGuid():N}");
        var json = JsonSerializer.Serialize(config, SerializerOptions);

        try
        {
            File.WriteAllText(tempPath, json);

            if (File.Exists(ConfigPath))
            {
                File.Replace(tempPath, ConfigPath, destinationBackupFileName: null);
            }
            else
            {
                File.Move(tempPath, ConfigPath);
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
                    // Best-effort cleanup of temp file.
                }
            }
        }
    }

    private static bool MigrateOrSeedAccounts(AppConfig config)
    {
        var changed = false;

        if (config.AccountsByApp.Count == 0)
        {
            if (config.LegacyAccounts is { Count: > 0 })
            {
                config.AccountsByApp[AppKind.Classic] = AppConfig.CloneAccounts(config.LegacyAccounts);
                config.AccountsByApp[AppKind.CodexApp] = AppConfig.CloneAccounts(config.LegacyAccounts);
                config.AccountsByApp[AppKind.Antigravity] = AppConfig.CreateDefaultAntigravityAccounts();
            }
            else
            {
                config.AccountsByApp = AppConfig.CreateDefaultAccountsByApp();
            }

            config.LegacyAccounts = null;
            return true;
        }

        if (config.LegacyAccounts is not null)
        {
            config.LegacyAccounts = null;
            changed = true;
        }

        foreach (var app in Enum.GetValues<AppKind>())
        {
            if (!config.AccountsByApp.TryGetValue(app, out var list) || list is null)
            {
                config.AccountsByApp[app] = AppConfig.CreateDefaultAccountsFor(app);
                changed = true;
            }
        }

        return changed;
    }

    private AppConfig RecoverCorruptConfig()
    {
        var badPath = ConfigPath + ".bad";
        if (File.Exists(ConfigPath))
        {
            File.Move(ConfigPath, badPath, overwrite: true);
        }

        var reseeded = AppConfig.CreateDefault();
        Save(reseeded);
        return reseeded;
    }
}
