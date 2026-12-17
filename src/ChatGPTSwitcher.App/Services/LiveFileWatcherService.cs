using System.IO;
using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.App.Services;

/// <summary>
/// Watches live account/session files read-only and debounces change notifications (1.5s) off the UI thread.
/// </summary>
public sealed class LiveFileWatcherService : IDisposable
{
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(1500);

    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly System.Threading.Timer _debounceTimer;
    private readonly Action _onDebouncedChange;
    private bool _disposed;

    public LiveFileWatcherService(
        IReadOnlyDictionary<AppKind, AppDefinition> appDefinitions,
        Action onDebouncedChange)
    {
        ArgumentNullException.ThrowIfNull(appDefinitions);
        _onDebouncedChange = onDebouncedChange ?? throw new ArgumentNullException(nameof(onDebouncedChange));

        _debounceTimer = new System.Threading.Timer(
            _ =>
            {
                if (!_disposed)
                {
                    _onDebouncedChange();
                }
            },
            state: null,
            dueTime: Timeout.InfiniteTimeSpan,
            period: Timeout.InfiniteTimeSpan);

        TryWatchCodex(appDefinitions);
        TryWatchAntigravity(appDefinitions);
        TryWatchClassic(appDefinitions);
    }

    private void TryWatchCodex(IReadOnlyDictionary<AppKind, AppDefinition> defs)
    {
        if (!defs.TryGetValue(AppKind.CodexApp, out var codexDef))
        {
            return;
        }

        var codexHome = codexDef.LiveDirs
            .FirstOrDefault(d => string.Equals(d.SlotKey, AppDefinitions.CodexHomeSlotKey, StringComparison.OrdinalIgnoreCase))
            ?.Path;
        if (string.IsNullOrWhiteSpace(codexHome) || !Directory.Exists(codexHome))
        {
            return;
        }

        TryAddWatcher(codexHome, "auth.json", includeSubdirectories: false);

        var sessionsDir = Path.Combine(codexHome, "sessions");
        if (Directory.Exists(sessionsDir))
        {
            TryAddWatcher(sessionsDir, "*.jsonl", includeSubdirectories: true);
        }
    }

    private void TryWatchAntigravity(IReadOnlyDictionary<AppKind, AppDefinition> defs)
    {
        if (!defs.TryGetValue(AppKind.Antigravity, out var agDef))
        {
            return;
        }

        var geminiDir = agDef.LiveFileSets
            .FirstOrDefault(s => string.Equals(s.SlotKey, AppDefinitions.GeminiSlotKey, StringComparison.OrdinalIgnoreCase))
            ?.DirectoryPath;
        if (string.IsNullOrWhiteSpace(geminiDir) || !Directory.Exists(geminiDir))
        {
            return;
        }

        TryAddWatcher(geminiDir, "google_accounts.json", includeSubdirectories: false);
    }

    private void TryWatchClassic(IReadOnlyDictionary<AppKind, AppDefinition> defs)
    {
        if (!defs.TryGetValue(AppKind.Classic, out var classicDef) || classicDef.LiveDirs.Count == 0)
        {
            return;
        }

        var classicDir = classicDef.LiveDirs[0].Path;
        if (string.IsNullOrWhiteSpace(classicDir))
        {
            return;
        }

        var levelDbDir = Path.Combine(classicDir, "Local Storage", "leveldb");
        if (Directory.Exists(levelDbDir))
        {
            TryAddWatcher(levelDbDir, "*.*", includeSubdirectories: false);
        }
    }

    private void TryAddWatcher(string directoryPath, string filter, bool includeSubdirectories)
    {
        try
        {
            var watcher = new FileSystemWatcher(directoryPath, filter)
            {
                IncludeSubdirectories = includeSubdirectories,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true
            };

            watcher.Changed += OnWatcherEvent;
            watcher.Created += OnWatcherEvent;
            watcher.Deleted += OnWatcherEvent;
            watcher.Renamed += OnWatcherRenamed;
            _watchers.Add(watcher);
        }
        catch
        {
            // Watching is strictly best-effort and must never fail startup.
        }
    }

    private void OnWatcherEvent(object sender, FileSystemEventArgs e) => ScheduleDebounce();

    private void OnWatcherRenamed(object sender, RenamedEventArgs e) => ScheduleDebounce();

    private void ScheduleDebounce()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _debounceTimer.Change(DebounceDelay, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // Ignore during shutdown.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _debounceTimer.Dispose();
        foreach (var watcher in _watchers)
        {
            try
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
            catch
            {
                // Ignore disposal errors.
            }
        }

        _watchers.Clear();
    }
}
