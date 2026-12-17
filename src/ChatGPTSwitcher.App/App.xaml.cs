using System.Windows;
using ChatGPTSwitcher.App.Services;
using ChatGPTSwitcher.App.ViewModels;
using ChatGPTSwitcher.Core.Accounts;
using ChatGPTSwitcher.Core.Config;
using ChatGPTSwitcher.Core.Engine;
using ChatGPTSwitcher.Core.ProcessControl;
using ChatGPTSwitcher.Core.Profiles;

namespace ChatGPTSwitcher.App;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\AccountSwitcher_ChatGPTSwitcher_SingleInstance";
    private const string ShowExistingEventName = @"Local\AccountSwitcher_ChatGPTSwitcher_ShowEvent";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showEvent;
    private CancellationTokenSource? _signalCts;
    private TrayIconService? _trayIcon;
    private LiveFileWatcherService? _liveWatcher;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            try
            {
                using var existingEvent = EventWaitHandle.OpenExisting(ShowExistingEventName);
                existingEvent.Set();
            }
            catch
            {
                // Existing instance may be starting or shutting down.
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowExistingEventName);
        _signalCts = new CancellationTokenSource();
        StartShowSignalListener(_signalCts.Token);

        var configStore = new ConfigStore();
        var profileStore = new ProfileStore();
        var accountService = new AccountService(configStore, profileStore);
        var processController = new WindowsProcessController();
        var switchEngine = new SwitchEngine(configStore, profileStore, processController);
        var autoStartService = new WindowsAutoStartService();
        var folderOpener = new WindowsFolderOpener();

        var viewModel = new MainViewModel(
            configStore,
            profileStore,
            accountService,
            switchEngine,
            processController,
            autoStartService,
            folderOpener);

        _mainWindow = new MainWindow(viewModel);

        _trayIcon = new TrayIconService();
        _trayIcon.RevealRequested += () => Dispatcher.Invoke(() => _mainWindow.RevealAndHighlight());
        _trayIcon.ShowHideRequested += () => Dispatcher.Invoke(() => _mainWindow.ToggleVisibility());
        _trayIcon.CompactToggleRequested += () => Dispatcher.Invoke(() => viewModel.IsCompactMode = !viewModel.IsCompactMode);
        _trayIcon.ResetPositionRequested += () => Dispatcher.Invoke(() => _mainWindow.ResetPositionToTopRight());
        _trayIcon.LockToggleRequested += () => Dispatcher.Invoke(() => viewModel.IsLocked = !viewModel.IsLocked);
        _trayIcon.AutoStartToggleRequested += () => Dispatcher.Invoke(() => viewModel.IsAutoStart = !viewModel.IsAutoStart);
        _trayIcon.LockScreenWallpaperToggleRequested += () => Dispatcher.Invoke(async () => await viewModel.ToggleLockScreenWallpaperAsync());
        _trayIcon.OpenProfilesFolderRequested += () => Dispatcher.Invoke(() => viewModel.OpenProfilesFolder());
        _trayIcon.ExportBackupRequested += () => Dispatcher.Invoke(async () =>
        {
            _mainWindow.RevealAndHighlight();
            await viewModel.ExportBackupAsync();
        });
        _trayIcon.ImportBackupRequested += () => Dispatcher.Invoke(() =>
        {
            _mainWindow.RevealAndHighlight();
            viewModel.RequestImportBackup();
        });
        _trayIcon.QuitRequested += () => Dispatcher.Invoke(ShutdownApplication);
        _mainWindow.HotkeyRegistrationFailed += () =>
            Dispatcher.Invoke(() => _trayIcon?.ShowBalloonOnce("Ctrl+Alt+S shortcut is already in use by another app."));

        void SyncTray() => _trayIcon.UpdateState(
            _mainWindow.IsVisible,
            viewModel.IsLocked,
            viewModel.IsAutoStart,
            viewModel.IsCompactMode,
            viewModel.LockScreenWallpaperEnabled);
        viewModel.StateChangedForTray += SyncTray;
        _mainWindow.IsVisibleChanged += (_, _) => SyncTray();

        _mainWindow.Show();
        SyncTray();

        _liveWatcher = new LiveFileWatcherService(
            profileStore.AppDefinitionsMap,
            () => Dispatcher.BeginInvoke(async () =>
                await viewModel.RefreshUsageAndDetectionAsync(forceUsageRefresh: false, showToastOnDone: false)));
    }

    private void StartShowSignalListener(CancellationToken cancellationToken)
    {
        var showEvent = _showEvent;
        if (showEvent is null)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            var handles = new WaitHandle[] { showEvent, cancellationToken.WaitHandle };
            while (!cancellationToken.IsCancellationRequested)
            {
                var signaled = WaitHandle.WaitAny(handles);
                if (signaled == 0)
                {
                    Dispatcher.BeginInvoke(() => _mainWindow?.ShowFromTray());
                }
                else
                {
                    break;
                }
            }
        }, cancellationToken);
    }

    private void ShutdownApplication()
    {
        _signalCts?.Cancel();
        _liveWatcher?.Dispose();
        _liveWatcher = null;
        _trayIcon?.Dispose();
        _trayIcon = null;

        if (_mainWindow is not null)
        {
            _mainWindow.AllowClose = true;
            _mainWindow.Close();
            _mainWindow = null;
        }

        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _signalCts?.Cancel();
        _signalCts?.Dispose();
        _showEvent?.Dispose();
        _liveWatcher?.Dispose();
        _trayIcon?.Dispose();

        if (_singleInstanceMutex is not null)
        {
            try
            {
                _singleInstanceMutex.ReleaseMutex();
            }
            catch
            {
                // Ignore if already released.
            }

            _singleInstanceMutex.Dispose();
        }

        base.OnExit(e);
    }
}
