using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using ChatGPTSwitcher.App.Services;
using ChatGPTSwitcher.Core.Accounts;
using ChatGPTSwitcher.Core.Backup;
using ChatGPTSwitcher.Core.Config;
using ChatGPTSwitcher.Core.Conversations;
using ChatGPTSwitcher.Core.Detection;
using ChatGPTSwitcher.Core.Engine;
using ChatGPTSwitcher.Core.LockScreen;
using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.ProcessControl;
using ChatGPTSwitcher.Core.Profiles;
using ChatGPTSwitcher.Core.Usage;

namespace ChatGPTSwitcher.App.ViewModels;

/// <summary>
/// Main view model for the Account Switcher desktop widget.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private static readonly TimeSpan PeriodicDetectionInterval = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan PeriodicAgyUsageInterval = TimeSpan.FromMinutes(2);

    private readonly ConfigStore _configStore;
    private readonly ProfileStore _profileStore;
    private readonly AccountService _accountService;
    private readonly SwitchEngine _switchEngine;
    private readonly IProcessController _processController;
    private readonly IAutoStartService _autoStartService;
    private readonly IFolderOpener _folderOpener;
    private readonly IActiveAccountDetector _activeAccountDetector;
    private readonly IBackupService _backupService;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly IReadOnlyDictionary<AppKind, IUsageProvider> _usageProviders;
    private readonly UsageCacheStore _usageCacheStore;
    private readonly IReadOnlyDictionary<AppKind, IConversationSource> _conversationSources;
    private readonly MarkdownConversationExporter _conversationExporter;
    private readonly ChatGptExportImporter _chatGptExportImporter;
    private readonly IUrlOpener _urlOpener;
    private readonly IClipboardService _clipboardService;
    private readonly LockScreenStatusCoordinator _lockScreenCoordinator;

    private readonly AppDefinition _classicDef;
    private readonly AppDefinition _codexDef;
    private readonly AppDefinition _antigravityDef;

    private readonly Dictionary<AppKind, AccountDetectionResult> _detectionResults = new();
    private readonly Dictionary<string, UsageSnapshot> _usageCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ConversationItemViewModel> _allConversations = [];

    private AppConfig _config;
    private AppKind _selectedApp;
    private AppKind? _loadedApp;
    private bool _isLocked;
    private bool _isAutoStart;
    private bool _isCompactMode;
    private bool _isLockScreenWallpaperEnabled;
    private bool _isTogglingLockScreen;
    private bool _isSideBySide;
    private bool _isBusy;
    private bool _isPolling;
    private bool _isUsageRefreshing;

    private DateTimeOffset _lastDetectionRefreshUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastAgyUsageRefreshUtc = DateTimeOffset.MinValue;

    private bool _isClassicRunning;
    private bool _isCodexRunning;
    private bool _isAntigravityRunning;
    private bool _isAgyRunning;

    private string _statusText = "Ready";
    private string? _toastMessage;
    private bool _toastIsError;

    private bool _isAddFormOpen;
    private string _newAccountName = string.Empty;
    private string _newAccountEmail = string.Empty;
    private string _newAccountTag = string.Empty;
    private string _newAccountNote = string.Empty;
    private string? _addErrorText;

    private bool _isConfirmOpen;
    private string _confirmTitle = string.Empty;
    private string _confirmMessage = string.Empty;
    private string _confirmActionLabel = "Confirm";
    private bool _confirmIsDestructive;
    private Func<Task>? _pendingConfirmAction;

    private bool _isEditOpen;
    private string _editAccountId = string.Empty;
    private string _editName = string.Empty;
    private string _editEmail = string.Empty;
    private string _editTag = string.Empty;
    private string _editNote = string.Empty;
    private string? _editErrorText;

    private bool _isConversationsOpen;
    private bool _isConversationsLoading;
    private string _conversationSearchText = string.Empty;

    public MainViewModel(
        ConfigStore configStore,
        ProfileStore profileStore,
        AccountService accountService,
        SwitchEngine switchEngine,
        IProcessController processController,
        IAutoStartService autoStartService,
        IFolderOpener folderOpener,
        IActiveAccountDetector? activeAccountDetector = null,
        IBackupService? backupService = null,
        IFileDialogService? fileDialogService = null,
        Func<DateTimeOffset>? utcNow = null,
        IReadOnlyDictionary<AppKind, IUsageProvider>? usageProviders = null,
        UsageCacheStore? usageCacheStore = null,
        IReadOnlyDictionary<AppKind, IConversationSource>? conversationSources = null,
        MarkdownConversationExporter? conversationExporter = null,
        ChatGptExportImporter? chatGptExportImporter = null,
        IUrlOpener? urlOpener = null,
        IClipboardService? clipboardService = null,
        LockScreenStatusCoordinator? lockScreenCoordinator = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
        _accountService = accountService ?? throw new ArgumentNullException(nameof(accountService));
        _switchEngine = switchEngine ?? throw new ArgumentNullException(nameof(switchEngine));
        _processController = processController ?? throw new ArgumentNullException(nameof(processController));
        _autoStartService = autoStartService ?? throw new ArgumentNullException(nameof(autoStartService));
        _folderOpener = folderOpener ?? throw new ArgumentNullException(nameof(folderOpener));
        _activeAccountDetector = activeAccountDetector ?? new ActiveAccountDetector(_profileStore.AppDefinitionsMap);
        _backupService = backupService ?? new EncryptedBackupService(_configStore, _profileStore, utcNow);
        _fileDialogService = fileDialogService ?? new WindowsFileDialogService();
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);

        _classicDef = _profileStore.GetAppDefinition(AppKind.Classic);
        _codexDef = _profileStore.GetAppDefinition(AppKind.CodexApp);
        _antigravityDef = _profileStore.GetAppDefinition(AppKind.Antigravity);

        var codexHomeDir = _codexDef.LiveDirs
            .FirstOrDefault(d => string.Equals(d.SlotKey, AppDefinitions.CodexHomeSlotKey, StringComparison.OrdinalIgnoreCase))
            ?.Path;

        _usageProviders = usageProviders ?? new Dictionary<AppKind, IUsageProvider>
        {
            [AppKind.Classic] = new ClassicUsageProvider(_utcNow),
            [AppKind.CodexApp] = new CodexUsageProvider(codexHomeDir, _utcNow),
            [AppKind.Antigravity] = new AntigravityUsageProvider(utcNow: _utcNow)
        };
        _usageCacheStore = usageCacheStore ?? new UsageCacheStore(_configStore.RootDirectory);
        _conversationExporter = conversationExporter ?? new MarkdownConversationExporter();
        _chatGptExportImporter = chatGptExportImporter ?? new ChatGptExportImporter(_conversationExporter);
        _conversationSources = conversationSources ?? new Dictionary<AppKind, IConversationSource>
        {
            [AppKind.CodexApp] = new CodexConversationSource(codexHomeDir),
            [AppKind.Antigravity] = new AntigravityConversationSource()
        };
        _urlOpener = urlOpener ?? new WindowsUrlOpener();
        _clipboardService = clipboardService ?? new WpfClipboardService();
        _lockScreenCoordinator = lockScreenCoordinator ?? new LockScreenStatusCoordinator(
            new LockScreenStatusRenderer(),
            new WindowsLockScreenWallpaperApplier(),
            Path.Combine(_configStore.RootDirectory, "lockscreen-status.png"),
            Path.Combine(_configStore.RootDirectory, "lockscreen-previous.jpg"),
            utcNow: _utcNow);

        _config = _configStore.Load();
        _selectedApp = _config.SelectedApp;
        _isLocked = _config.Locked;
        _isCompactMode = _config.CompactMode;
        _isLockScreenWallpaperEnabled = _config.LockScreenWallpaperEnabled;
        _isSideBySide = _config.CodexMode == CodexMode.SideBySide;
        _isAutoStart = SyncAutoStartOnInit(_config);

        foreach (var (k, v) in _usageCacheStore.Load())
        {
            _usageCache[k] = v;
        }

        SelectAppCommand = new RelayCommand(param =>
        {
            if (param is AppKind app)
            {
                SelectedApp = app;
            }
            else if (param is string text && Enum.TryParse<AppKind>(text, out var parsed))
            {
                SelectedApp = parsed;
            }
        });

        ToggleLockCommand = new RelayCommand(() => IsLocked = !IsLocked);
        ToggleCompactModeCommand = new RelayCommand(() => IsCompactMode = !IsCompactMode);
        ToggleLockScreenWallpaperCommand = new AsyncRelayCommand(ToggleLockScreenWallpaperAsync, () => !IsBusy && !_isTogglingLockScreen);
        OpenProfilesFolderCommand = new RelayCommand(OpenProfilesFolder);
        ExportBackupCommand = new AsyncRelayCommand(ExportBackupAsync, () => !IsBusy);
        ImportBackupCommand = new RelayCommand(RequestImportBackup, () => !IsBusy);
        DismissToastCommand = new RelayCommand(ClearToast);

        OpenAddFormCommand = new RelayCommand(OpenAddForm, () => !IsBusy);
        AddAccountCommand = new RelayCommand(SubmitAddAccount, () => !IsBusy);
        CancelAddFormCommand = new RelayCommand(CloseAddForm);
        AddUnknownAccountCommand = new RelayCommand(AddUnknownAccount, () => HasUnknownAccount && !IsBusy);
        RefreshUsageCommand = new AsyncRelayCommand(() => RefreshUsageAndDetectionAsync(forceUsageRefresh: true, showToastOnDone: true), () => !IsUsageRefreshing);

        ConfirmAcceptCommand = new AsyncRelayCommand(ConfirmAcceptAsync);
        ConfirmCancelCommand = new RelayCommand(CancelConfirm);

        EditSaveCommand = new RelayCommand(SaveEdit);
        EditCancelCommand = new RelayCommand(CancelEdit);

        OpenConversationsCommand = new AsyncRelayCommand(OpenConversationsAsync, () => !IsBusy);
        CloseConversationsCommand = new RelayCommand(CloseConversations);
        RefreshConversationsCommand = new AsyncRelayCommand(LoadConversationsAsync, () => !IsConversationsLoading);
        ExportAllConversationsCommand = new AsyncRelayCommand(ExportAllConversationsAsync, () => !IsConversationsLoading && FilteredConversations.Count > 0);
        OpenExportFolderCommand = new RelayCommand(OpenExportFolder);
        OpenChatGptExportWebCommand = new RelayCommand(OpenChatGptExportWeb);
        ImportChatGptExportCommand = new AsyncRelayCommand(ImportChatGptExportAsync, () => !IsBusy && !IsConversationsLoading);

        DetectActiveAccountsInto(_config, _detectionResults);
        ReloadAccounts();
        UpdateReadyStatus();
    }

    public event Action? StateChangedForTray;
    public event Action? SwitchStartedForQuickPeek;
    public event Action? BackupImported;

    public bool IsFileDialogOpen { get; private set; }

    public ObservableCollection<AccountCardViewModel> Accounts { get; } = [];
    public ObservableCollection<ConversationItemViewModel> FilteredConversations { get; } = [];

    public RelayCommand SelectAppCommand { get; }
    public RelayCommand ToggleLockCommand { get; }
    public RelayCommand ToggleCompactModeCommand { get; }
    public AsyncRelayCommand ToggleLockScreenWallpaperCommand { get; }
    public RelayCommand OpenProfilesFolderCommand { get; }
    public AsyncRelayCommand ExportBackupCommand { get; }
    public RelayCommand ImportBackupCommand { get; }
    public RelayCommand DismissToastCommand { get; }
    public RelayCommand OpenAddFormCommand { get; }
    public RelayCommand AddAccountCommand { get; }
    public RelayCommand CancelAddFormCommand { get; }
    public RelayCommand AddUnknownAccountCommand { get; }
    public AsyncRelayCommand RefreshUsageCommand { get; }
    public AsyncRelayCommand ConfirmAcceptCommand { get; }
    public RelayCommand ConfirmCancelCommand { get; }
    public RelayCommand EditSaveCommand { get; }
    public RelayCommand EditCancelCommand { get; }
    public AsyncRelayCommand OpenConversationsCommand { get; }
    public RelayCommand CloseConversationsCommand { get; }
    public AsyncRelayCommand RefreshConversationsCommand { get; }
    public AsyncRelayCommand ExportAllConversationsCommand { get; }
    public RelayCommand OpenExportFolderCommand { get; }
    public RelayCommand OpenChatGptExportWebCommand { get; }
    public AsyncRelayCommand ImportChatGptExportCommand { get; }

    public AppKind SelectedApp
    {
        get => _selectedApp;
        set
        {
            if (SetProperty(ref _selectedApp, value))
            {
                _config.SelectedApp = value;
                _configStore.Save(_config);
                CloseAddForm();
                OnPropertyChanged(nameof(IsClassicSelected));
                OnPropertyChanged(nameof(IsCodexSelected));
                OnPropertyChanged(nameof(IsAntigravitySelected));
                OnPropertyChanged(nameof(IsSelectedAppRunning));
                OnPropertyChanged(nameof(ShowAgyChip));
                OnPropertyChanged(nameof(CanImportChatGptExport));
                OnPropertyChanged(nameof(HasLocalConversationSource));
                OnPropertyChanged(nameof(ConversationsEmptyText));
                RaiseDetectionBannerProperties();
                ReloadAccounts();
                UpdateReadyStatus();

                if (IsConversationsOpen)
                {
                    _ = LoadConversationsAsync();
                }
            }
        }
    }

    public bool IsClassicSelected
    {
        get => SelectedApp == AppKind.Classic;
        set
        {
            if (value) SelectedApp = AppKind.Classic;
        }
    }

    public bool IsCodexSelected
    {
        get => SelectedApp == AppKind.CodexApp;
        set
        {
            if (value) SelectedApp = AppKind.CodexApp;
        }
    }

    public bool IsAntigravitySelected
    {
        get => SelectedApp == AppKind.Antigravity;
        set
        {
            if (value) SelectedApp = AppKind.Antigravity;
        }
    }

    public bool IsLocked
    {
        get => _isLocked;
        set
        {
            if (SetProperty(ref _isLocked, value))
            {
                _config.Locked = value;
                _configStore.Save(_config);
                OnPropertyChanged(nameof(LockTooltip));
                StateChangedForTray?.Invoke();
            }
        }
    }

    public string LockTooltip => IsLocked ? "Unlock position" : "Lock position";

    public bool IsCompactMode
    {
        get => _isCompactMode;
        set
        {
            if (SetProperty(ref _isCompactMode, value))
            {
                _config.CompactMode = value;
                _configStore.Save(_config);
                if (value)
                {
                    CloseAllMenus();
                    CloseAddForm();
                    CancelEdit();
                    CloseConversations();
                }

                OnPropertyChanged(nameof(CompactModeTooltip));
                OnPropertyChanged(nameof(WindowWidthDip));
                StateChangedForTray?.Invoke();
            }
        }
    }

    public double WindowWidthDip => IsCompactMode ? 344 : 448;

    public string CompactModeTooltip => IsCompactMode ? "Expand to full view" : "Compact mini-cards mode";

    public bool LockScreenWallpaperEnabled
    {
        get => _isLockScreenWallpaperEnabled;
        private set
        {
            if (SetProperty(ref _isLockScreenWallpaperEnabled, value))
            {
                OnPropertyChanged(nameof(LockScreenWallpaperTooltip));
                StateChangedForTray?.Invoke();
            }
        }
    }

    public string LockScreenWallpaperTooltip => LockScreenWallpaperEnabled
        ? "Lock screen status wallpaper (On)"
        : "Lock screen status wallpaper (Off)";

    public bool IsAutoStart
    {
        get => _isAutoStart;
        set
        {
            if (_isAutoStart == value)
            {
                return;
            }

            try
            {
                _autoStartService.SetEnabled(value);
                _isAutoStart = value;
                _config.AutoStart = value;
                _configStore.Save(_config);
                OnPropertyChanged();
                StateChangedForTray?.Invoke();
            }
            catch (Exception ex)
            {
                ShowToast($"Auto-start update failed: {ex.Message}", isError: true);
            }
        }
    }

    public bool IsSideBySide
    {
        get => _isSideBySide;
        set
        {
            if (SetProperty(ref _isSideBySide, value))
            {
                _config.CodexMode = value ? CodexMode.SideBySide : CodexMode.FolderSwap;
                _configStore.Save(_config);
                UpdateReadyStatus();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                foreach (var card in Accounts)
                {
                    card.IsBusy = value;
                }

                OpenAddFormCommand.RaiseCanExecuteChanged();
                AddAccountCommand.RaiseCanExecuteChanged();
                AddUnknownAccountCommand.RaiseCanExecuteChanged();
                ExportBackupCommand.RaiseCanExecuteChanged();
                ImportBackupCommand.RaiseCanExecuteChanged();
                OpenConversationsCommand.RaiseCanExecuteChanged();
                ImportChatGptExportCommand.RaiseCanExecuteChanged();
                ToggleLockScreenWallpaperCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsUsageRefreshing
    {
        get => _isUsageRefreshing;
        private set
        {
            if (SetProperty(ref _isUsageRefreshing, value))
            {
                RefreshUsageCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? UnknownAccountEmail =>
        _detectionResults.TryGetValue(SelectedApp, out var result) && result.IsUnknownAccount
            ? result.Email
            : null;

    public bool HasUnknownAccount => !string.IsNullOrWhiteSpace(UnknownAccountEmail);

    public string UnknownAccountBannerText => $"Unknown signed-in account: {UnknownAccountEmail}";

    public bool IsClassicRunning
    {
        get => _isClassicRunning;
        private set
        {
            if (SetProperty(ref _isClassicRunning, value))
            {
                OnPropertyChanged(nameof(IsSelectedAppRunning));
            }
        }
    }

    public bool IsCodexRunning
    {
        get => _isCodexRunning;
        private set
        {
            if (SetProperty(ref _isCodexRunning, value))
            {
                OnPropertyChanged(nameof(IsSelectedAppRunning));
            }
        }
    }

    public bool IsAntigravityRunning
    {
        get => _isAntigravityRunning;
        private set
        {
            if (SetProperty(ref _isAntigravityRunning, value))
            {
                OnPropertyChanged(nameof(IsSelectedAppRunning));
            }
        }
    }

    public bool IsSelectedAppRunning => SelectedApp switch
    {
        AppKind.Classic => IsClassicRunning,
        AppKind.CodexApp => IsCodexRunning,
        AppKind.Antigravity => IsAntigravityRunning,
        _ => false
    };

    public bool IsAgyRunning
    {
        get => _isAgyRunning;
        private set
        {
            if (SetProperty(ref _isAgyRunning, value))
            {
                OnPropertyChanged(nameof(ShowAgyChip));
            }
        }
    }

    public bool ShowAgyChip => IsAntigravitySelected && IsAgyRunning;

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string? ToastMessage
    {
        get => _toastMessage;
        private set
        {
            if (SetProperty(ref _toastMessage, value))
            {
                OnPropertyChanged(nameof(HasToast));
            }
        }
    }

    public bool ToastIsError
    {
        get => _toastIsError;
        private set => SetProperty(ref _toastIsError, value);
    }

    public bool HasToast => !string.IsNullOrWhiteSpace(ToastMessage);

    public bool IsAddFormOpen
    {
        get => _isAddFormOpen;
        private set => SetProperty(ref _isAddFormOpen, value);
    }

    public string NewAccountName
    {
        get => _newAccountName;
        set
        {
            if (SetProperty(ref _newAccountName, value))
            {
                AddErrorText = null;
            }
        }
    }

    public string NewAccountEmail
    {
        get => _newAccountEmail;
        set => SetProperty(ref _newAccountEmail, value);
    }

    public string NewAccountTag
    {
        get => _newAccountTag;
        set => SetProperty(ref _newAccountTag, value);
    }

    public string NewAccountNote
    {
        get => _newAccountNote;
        set => SetProperty(ref _newAccountNote, value);
    }

    public string? AddErrorText
    {
        get => _addErrorText;
        private set
        {
            if (SetProperty(ref _addErrorText, value))
            {
                OnPropertyChanged(nameof(HasAddError));
            }
        }
    }

    public bool HasAddError => !string.IsNullOrWhiteSpace(AddErrorText);

    public bool IsConfirmOpen
    {
        get => _isConfirmOpen;
        private set => SetProperty(ref _isConfirmOpen, value);
    }

    public string ConfirmTitle
    {
        get => _confirmTitle;
        private set => SetProperty(ref _confirmTitle, value);
    }

    public string ConfirmMessage
    {
        get => _confirmMessage;
        private set => SetProperty(ref _confirmMessage, value);
    }

    public string ConfirmActionLabel
    {
        get => _confirmActionLabel;
        private set => SetProperty(ref _confirmActionLabel, value);
    }

    public bool ConfirmIsDestructive
    {
        get => _confirmIsDestructive;
        private set => SetProperty(ref _confirmIsDestructive, value);
    }

    public bool IsEditOpen
    {
        get => _isEditOpen;
        private set => SetProperty(ref _isEditOpen, value);
    }

    public string EditName
    {
        get => _editName;
        set
        {
            if (SetProperty(ref _editName, value))
            {
                EditErrorText = null;
            }
        }
    }

    public string EditEmail
    {
        get => _editEmail;
        set => SetProperty(ref _editEmail, value);
    }

    public string EditTag
    {
        get => _editTag;
        set => SetProperty(ref _editTag, value);
    }

    public string EditNote
    {
        get => _editNote;
        set => SetProperty(ref _editNote, value);
    }

    public string? EditErrorText
    {
        get => _editErrorText;
        private set
        {
            if (SetProperty(ref _editErrorText, value))
            {
                OnPropertyChanged(nameof(HasEditError));
            }
        }
    }

    public bool HasEditError => !string.IsNullOrWhiteSpace(EditErrorText);

    public bool IsConversationsOpen
    {
        get => _isConversationsOpen;
        private set => SetProperty(ref _isConversationsOpen, value);
    }

    public bool IsConversationsLoading
    {
        get => _isConversationsLoading;
        private set
        {
            if (SetProperty(ref _isConversationsLoading, value))
            {
                RefreshConversationsCommand.RaiseCanExecuteChanged();
                ExportAllConversationsCommand.RaiseCanExecuteChanged();
                ImportChatGptExportCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(ShowConversationsEmpty));
            }
        }
    }

    public string ConversationSearchText
    {
        get => _conversationSearchText;
        set
        {
            if (SetProperty(ref _conversationSearchText, value))
            {
                ApplyConversationFilter();
            }
        }
    }

    public bool CanImportChatGptExport => SelectedApp is AppKind.Classic or AppKind.CodexApp;

    public bool HasLocalConversationSource => SelectedApp is AppKind.CodexApp or AppKind.Antigravity;

    public bool ShowConversationsEmpty => !IsConversationsLoading && FilteredConversations.Count == 0;

    public string ConversationsEmptyText => SelectedApp == AppKind.Classic
        ? "ChatGPT Classic chats are server-side. Export from chatgpt.com and import .zip or conversations.json."
        : "No local conversations found.";

    public string ExportRootDirectory =>
        !string.IsNullOrWhiteSpace(_config.ExportRootDirectory)
            ? _config.ExportRootDirectory!
            : MarkdownConversationExporter.GetDefaultExportRoot();

    public (double X, double Y) GetSavedWindowPosition() => (_config.WindowX, _config.WindowY);

    public void SaveWindowPosition(double x, double y)
    {
        if (Math.Abs(_config.WindowX - x) < 0.5 && Math.Abs(_config.WindowY - y) < 0.5)
        {
            return;
        }

        _config.WindowX = x;
        _config.WindowY = y;
        _configStore.Save(_config);
    }

    public async Task RefreshProcessStatusAsync()
    {
        if (_isPolling)
        {
            return;
        }

        _isPolling = true;
        try
        {
            var nowUtc = _utcNow().ToUniversalTime();
            var hasExpiredInMemory = _config.AccountsByApp.Values
                .SelectMany(list => list)
                .Any(a => a.CooldownUntilUtc is { } until && until <= nowUtc);

            var snapshotByApp = Enum.GetValues<AppKind>().ToDictionary(
                app => app,
                app => (
                    Accounts: (IReadOnlyList<AccountEntry>)AppConfig.CloneAccounts(_config.GetAccounts(app)),
                    ConfiguredActive: _config.ActiveAccount.TryGetValue(app, out var id) ? id : null));

            var pollResult = await Task.Run(() =>
            {
                var classic = _processController.IsRunning(_classicDef);
                var codex = _processController.IsRunning(_codexDef);
                var antigravity = _processController.IsRunning(_antigravityDef);
                var agy = _antigravityDef.BusyGuardProcessNames.Count > 0 &&
                          _processController.IsAnyRunning(_antigravityDef.BusyGuardProcessNames);

                var clearedExpired = hasExpiredInMemory && _accountService.ClearExpiredCooldowns();

                var detected = new Dictionary<AppKind, AccountDetectionResult>();
                foreach (var (app, data) in snapshotByApp)
                {
                    detected[app] = DetectApp(app, data.Accounts, data.ConfiguredActive);
                }

                return (classic, codex, antigravity, agy, clearedExpired, detected);
            });

            IsClassicRunning = pollResult.classic;
            IsCodexRunning = pollResult.codex;
            IsAntigravityRunning = pollResult.antigravity;
            IsAgyRunning = pollResult.agy;

            var activeChangedForSelected = ApplyDetectionResults(pollResult.detected);

            if (pollResult.clearedExpired)
            {
                ReloadAccounts();
            }
            else
            {
                var currentActiveId = GetDisplayActiveAccountId(SelectedApp);
                var anyCardExpired = false;
                foreach (var card in Accounts)
                {
                    if (card.RefreshCooldown(nowUtc))
                    {
                        anyCardExpired = true;
                    }

                    var shouldBeActive = !string.IsNullOrWhiteSpace(currentActiveId) &&
                                         string.Equals(card.Id, currentActiveId, StringComparison.OrdinalIgnoreCase);
                    card.IsActive = shouldBeActive;
                }

                if (anyCardExpired)
                {
                    ReloadAccounts();
                }
            }

            if (activeChangedForSelected || pollResult.clearedExpired)
            {
                UpdateReadyStatus();
            }

            if (LockScreenWallpaperEnabled && (activeChangedForSelected || pollResult.clearedExpired))
            {
                _ = NotifyLockScreenIfEnabledAsync();
            }

            if (nowUtc - _lastDetectionRefreshUtc >= PeriodicDetectionInterval)
            {
                _lastDetectionRefreshUtc = nowUtc;
                var shouldRefreshAgy = nowUtc - _lastAgyUsageRefreshUtc >= PeriodicAgyUsageInterval;
                _ = RefreshUsageOnlyAsync(includeAntigravityCli: shouldRefreshAgy, forceAgy: false);
            }
        }
        catch
        {
            // Process polling is best-effort and must never crash the UI timer.
        }
        finally
        {
            _isPolling = false;
        }
    }

    public async Task RefreshUsageAndDetectionAsync(bool forceUsageRefresh = false, bool showToastOnDone = false)
    {
        if (IsUsageRefreshing)
        {
            return;
        }

        IsUsageRefreshing = true;
        try
        {
            var snapshotByApp = Enum.GetValues<AppKind>().ToDictionary(
                app => app,
                app => (
                    Accounts: (IReadOnlyList<AccountEntry>)AppConfig.CloneAccounts(_config.GetAccounts(app)),
                    ConfiguredActive: _config.ActiveAccount.TryGetValue(app, out var id) ? id : null));

            var detected = await Task.Run(() =>
            {
                var map = new Dictionary<AppKind, AccountDetectionResult>();
                foreach (var (app, data) in snapshotByApp)
                {
                    map[app] = DetectApp(app, data.Accounts, data.ConfiguredActive);
                }

                return map;
            });

            var changed = ApplyDetectionResults(detected);
            if (changed)
            {
                ReloadAccounts();
                UpdateReadyStatus();
            }
            else
            {
                var activeId = GetDisplayActiveAccountId(SelectedApp);
                foreach (var card in Accounts)
                {
                    card.IsActive = !string.IsNullOrWhiteSpace(activeId) &&
                                    string.Equals(card.Id, activeId, StringComparison.OrdinalIgnoreCase);
                }
            }

            await RefreshUsageOnlyAsync(includeAntigravityCli: true, forceAgy: forceUsageRefresh);

            if (showToastOnDone)
            {
                ShowToast("Refreshed account detection and usage.", isError: false);
            }
        }
        catch (Exception ex)
        {
            if (showToastOnDone)
            {
                ShowToast($"Refresh failed: {ex.Message}", isError: true);
            }
        }
        finally
        {
            IsUsageRefreshing = false;
        }
    }

    private async Task RefreshUsageOnlyAsync(bool includeAntigravityCli, bool forceAgy)
    {
        try
        {
            var now = _utcNow().ToUniversalTime();
            _lastDetectionRefreshUtc = now;

            var tasks = new List<Task<(AppKind App, UsageSnapshot Snapshot)>>();
            foreach (var (app, provider) in _usageProviders)
            {
                if (app == AppKind.Antigravity && !includeAntigravityCli)
                {
                    continue;
                }

                if (app == AppKind.Antigravity)
                {
                    _lastAgyUsageRefreshUtc = now;
                }

                tasks.Add(FetchUsageAsync(app, provider, forceAgy));
            }

            var results = await Task.WhenAll(tasks);
            var cacheChanged = false;
            foreach (var (app, snapshot) in results)
            {
                if (!snapshot.IsAvailable)
                {
                    continue;
                }

                var activeId = GetDisplayActiveAccountId(app);
                if (!string.IsNullOrWhiteSpace(activeId))
                {
                    var key = UsageCacheStore.GetKey(app, activeId);
                    _usageCache[key] = snapshot;
                    cacheChanged = true;
                }
            }

            if (cacheChanged)
            {
                await Task.Run(() => _usageCacheStore.Save(_usageCache));
            }

            var supportsUsage = SelectedApp != AppKind.Classic;
            foreach (var card in Accounts)
            {
                var cached = _usageCache.TryGetValue(UsageCacheStore.GetKey(SelectedApp, card.Id), out var u)
                    ? u
                    : null;
                card.SetUsage(cached, supportsUsage);
            }

            await NotifyLockScreenIfEnabledAsync();
        }
        catch
        {
            // Usage refresh is strictly best-effort.
        }
    }

    private static async Task<(AppKind App, UsageSnapshot Snapshot)> FetchUsageAsync(
        AppKind app,
        IUsageProvider provider,
        bool forceAgy)
    {
        if (provider is AntigravityUsageProvider agProvider)
        {
            var snap = await agProvider.GetUsageAsync(forceAgy).ConfigureAwait(false);
            return (app, snap);
        }

        var regular = await provider.GetUsageAsync().ConfigureAwait(false);
        return (app, regular);
    }

    public void ReloadAccounts()
    {
        _config = _configStore.Load();
        DetectActiveAccountsInto(_config, _detectionResults);
        RaiseDetectionBannerProperties();
        var activeId = GetDisplayActiveAccountId(SelectedApp);
        var entries = _config.GetAccounts(SelectedApp);
        var nowUtc = _utcNow().ToUniversalTime();
        var supportsLocalUsage = SelectedApp != AppKind.Classic;

        if (_loadedApp != SelectedApp)
        {
            Accounts.Clear();
            _loadedApp = SelectedApp;
        }

        var targetIds = entries.Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = Accounts.Count - 1; i >= 0; i--)
        {
            if (!targetIds.Contains(Accounts[i].Id))
            {
                Accounts.RemoveAt(i);
            }
        }

        var existingById = Accounts.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var isActive = !string.IsNullOrWhiteSpace(activeId) &&
                           string.Equals(entry.Id, activeId, StringComparison.OrdinalIgnoreCase);
            var isSaved = _profileStore.HasSnapshot(SelectedApp, entry.Id);
            var usage = _usageCache.TryGetValue(UsageCacheStore.GetKey(SelectedApp, entry.Id), out var cachedUsage)
                ? cachedUsage
                : null;

            if (existingById.TryGetValue(entry.Id, out var existing))
            {
                existing.Update(
                    entry.Name,
                    entry.Email,
                    entry.Tag,
                    entry.Note,
                    entry.CooldownUntilUtc,
                    nowUtc,
                    isActive,
                    isSaved,
                    IsBusy,
                    usage,
                    supportsLocalUsage);
                var currentIndex = Accounts.IndexOf(existing);
                if (currentIndex != i)
                {
                    Accounts.Move(currentIndex, i);
                }
            }
            else
            {
                Accounts.Insert(i, new AccountCardViewModel(
                    this,
                    entry.Id,
                    entry.Name,
                    entry.Email,
                    entry.Tag,
                    entry.Note,
                    entry.CooldownUntilUtc,
                    nowUtc,
                    isActive,
                    isSaved,
                    IsBusy,
                    usage,
                    supportsLocalUsage));
            }
        }
    }

    public void AddUnknownAccount()
    {
        if (IsBusy || !_detectionResults.TryGetValue(SelectedApp, out var detection) ||
            !detection.IsUnknownAccount || string.IsNullOrWhiteSpace(detection.Email))
        {
            return;
        }

        try
        {
            var email = detection.Email.Trim();
            var fallbackName = email.Split('@')[0];
            var name = !string.IsNullOrWhiteSpace(detection.DisplayName)
                ? detection.DisplayName.Trim()
                : fallbackName;

            _accountService.Add(SelectedApp, name, email, tag: detection.PlanType);
            ReloadAccounts();
            UpdateReadyStatus();
            _ = RefreshUsageOnlyAsync(includeAntigravityCli: SelectedApp == AppKind.Antigravity, forceAgy: false);
            ShowToast($"Added '{name}' ({email}).", isError: false);
        }
        catch (Exception ex)
        {
            ShowToast($"Could not add account: {ex.Message}", isError: true);
        }
    }

    public async Task OpenConversationsAsync()
    {
        CloseAllMenus();
        CloseAddForm();
        CancelEdit();
        IsConversationsOpen = true;
        await LoadConversationsAsync();
    }

    public void CloseConversations()
    {
        IsConversationsOpen = false;
    }

    public async Task LoadConversationsAsync()
    {
        if (IsConversationsLoading)
        {
            return;
        }

        IsConversationsLoading = true;
        try
        {
            _allConversations.Clear();
            FilteredConversations.Clear();

            if (_conversationSources.TryGetValue(SelectedApp, out var source))
            {
                var items = await Task.Run(() => source.ListAsync());
                foreach (var summary in items)
                {
                    _allConversations.Add(new ConversationItemViewModel(this, summary));
                }
            }

            ApplyConversationFilter();
        }
        catch (Exception ex)
        {
            ShowToast($"Failed to load conversations: {ex.Message}", isError: true);
        }
        finally
        {
            IsConversationsLoading = false;
            OnPropertyChanged(nameof(ShowConversationsEmpty));
        }
    }

    public async Task ExportConversationAsync(ConversationItemViewModel item)
    {
        if (!_conversationSources.TryGetValue(SelectedApp, out var source))
        {
            return;
        }

        item.IsExporting = true;
        try
        {
            var accountSlug = GetCurrentAccountSlug();
            var accountLabel = GetCurrentAccountLabel();
            var exportRoot = ExportRootDirectory;

            var exportedPath = await Task.Run(async () =>
            {
                var detail = await source.LoadDetailAsync(item.Id).ConfigureAwait(false)
                             ?? new ConversationDetail(item.Summary, []);
                return _conversationExporter.ExportToFile(detail, exportRoot, accountSlug, accountLabel);
            });

            ShowToast($"Exported {Path.GetFileName(exportedPath)}.", isError: false);
        }
        catch (Exception ex)
        {
            ShowToast($"Export failed: {ex.Message}", isError: true);
        }
        finally
        {
            item.IsExporting = false;
        }
    }

    public async Task CopyConversationAsync(ConversationItemViewModel item)
    {
        if (!_conversationSources.TryGetValue(SelectedApp, out var source))
        {
            return;
        }

        item.IsExporting = true;
        try
        {
            var accountLabel = GetCurrentAccountLabel();
            var markdown = await Task.Run(async () =>
            {
                var detail = await source.LoadDetailAsync(item.Id).ConfigureAwait(false)
                             ?? new ConversationDetail(item.Summary, []);
                return MarkdownConversationExporter.RenderMarkdown(detail, accountLabel);
            });

            _clipboardService.SetText(markdown);
            ShowToast($"Copied '{item.Title}' as Markdown.", isError: false);
        }
        catch (Exception ex)
        {
            ShowToast($"Copy failed: {ex.Message}", isError: true);
        }
        finally
        {
            item.IsExporting = false;
        }
    }

    public async Task ExportAllConversationsAsync()
    {
        if (!_conversationSources.TryGetValue(SelectedApp, out var source) || FilteredConversations.Count == 0)
        {
            return;
        }

        IsConversationsLoading = true;
        try
        {
            var itemsToExport = FilteredConversations.Select(c => c.Summary).ToList();
            var accountSlug = GetCurrentAccountSlug();
            var accountLabel = GetCurrentAccountLabel();
            var exportRoot = ExportRootDirectory;

            var count = await Task.Run(async () =>
            {
                var exported = 0;
                foreach (var summary in itemsToExport)
                {
                    var detail = await source.LoadDetailAsync(summary.Id).ConfigureAwait(false)
                                 ?? new ConversationDetail(summary, []);
                    _conversationExporter.ExportToFile(detail, exportRoot, accountSlug, accountLabel);
                    exported++;
                }

                return exported;
            });

            ShowToast($"Exported {count} conversation(s) to {exportRoot}.", isError: false);
        }
        catch (Exception ex)
        {
            ShowToast($"Batch export failed: {ex.Message}", isError: true);
        }
        finally
        {
            IsConversationsLoading = false;
        }
    }

    public void OpenExportFolder()
    {
        try
        {
            _folderOpener.OpenFolder(ExportRootDirectory);
        }
        catch (Exception ex)
        {
            ShowToast($"Could not open export folder: {ex.Message}", isError: true);
        }
    }

    public void OpenChatGptExportWeb()
    {
        try
        {
            _urlOpener.OpenUrl(ChatGptExportImporter.ChatGptDataControlsUrl);
        }
        catch (Exception ex)
        {
            ShowToast($"Could not open ChatGPT export page: {ex.Message}", isError: true);
        }
    }

    public async Task ImportChatGptExportAsync()
    {
        if (IsBusy || IsConversationsLoading)
        {
            return;
        }

        string? sourcePath;
        IsFileDialogOpen = true;
        try
        {
            sourcePath = _fileDialogService.PickChatGptExportFilePath();
        }
        finally
        {
            IsFileDialogOpen = false;
        }

        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return;
        }

        IsConversationsLoading = true;
        try
        {
            var app = SelectedApp;
            var exportRoot = ExportRootDirectory;
            var accountSlug = GetCurrentAccountSlug();
            var accountLabel = GetCurrentAccountLabel();

            var result = await Task.Run(() =>
                _chatGptExportImporter.ImportFromFile(sourcePath, exportRoot, app, accountSlug, accountLabel));

            ShowToast($"Imported {result.FilesExported} conversation(s) to Markdown.", isError: false);
        }
        catch (Exception ex)
        {
            ShowToast($"Import failed: {ex.Message}", isError: true);
        }
        finally
        {
            IsConversationsLoading = false;
        }
    }

    public void ToggleCardMenu(AccountCardViewModel card)
    {
        var nextState = !card.IsMenuOpen;
        CloseAllMenus();
        card.IsMenuOpen = nextState;
    }

    public void CloseAllMenus()
    {
        foreach (var card in Accounts)
        {
            card.IsMenuOpen = false;
        }
    }

    public void RequestSwitch(AccountCardViewModel card)
    {
        if (IsBusy || !card.CanSwitch)
        {
            return;
        }

        CloseAllMenus();
        var appDef = _profileStore.GetAppDefinition(SelectedApp);

        ShowConfirm(
            title: "Switch account",
            message: $"This will close {appDef.DisplayName} and switch to {card.Name}. Continue?",
            actionLabel: "Switch",
            isDestructive: false,
            onConfirm: () => ExecuteSwitchAsync(SelectedApp, card));
    }

    public void RequestSaveCurrent(AccountCardViewModel card)
    {
        if (IsBusy)
        {
            return;
        }

        CloseAllMenus();
        var app = SelectedApp;

        if (_profileStore.HasSnapshot(app, card.Id))
        {
            ShowConfirm(
                title: "Overwrite snapshot",
                message: $"A saved snapshot already exists for {card.Name}. Overwrite it with the current live profile?",
                actionLabel: "Overwrite",
                isDestructive: false,
                onConfirm: () => ExecuteSaveSnapshotAsync(app, card));
            return;
        }

        _ = ExecuteSaveSnapshotAsync(app, card);
    }

    public void RequestRemove(AccountCardViewModel card)
    {
        if (IsBusy || card.IsActive)
        {
            return;
        }

        CloseAllMenus();
        var app = SelectedApp;

        ShowConfirm(
            title: "Remove account",
            message: $"Remove {card.Name}? Its saved snapshot will be archived.",
            actionLabel: "Remove",
            isDestructive: true,
            onConfirm: () =>
            {
                try
                {
                    _accountService.Remove(app, card.Id);
                    ReloadAccounts();
                    UpdateReadyStatus();
                    ShowToast($"Removed '{card.Name}'.", isError: false);
                }
                catch (Exception ex)
                {
                    ShowToast(ex.Message, isError: true);
                }

                return Task.CompletedTask;
            });
    }

    public void OpenEditDialog(AccountCardViewModel card)
    {
        if (IsBusy)
        {
            return;
        }

        CloseAllMenus();
        _editAccountId = card.Id;
        EditName = card.Name;
        EditEmail = card.Email;
        EditTag = card.Tag;
        EditNote = card.Note;
        EditErrorText = null;
        IsEditOpen = true;
    }

    public void SaveEdit()
    {
        if (string.IsNullOrWhiteSpace(EditName))
        {
            EditErrorText = "Name is required.";
            return;
        }

        try
        {
            _accountService.Edit(SelectedApp, _editAccountId, EditName, EditEmail, EditTag, EditNote);
            IsEditOpen = false;
            ReloadAccounts();
            UpdateReadyStatus();
            _ = NotifyLockScreenIfEnabledAsync();
            ShowToast($"Updated '{EditName.Trim()}'.", isError: false);
        }
        catch (Exception ex)
        {
            EditErrorText = ex.Message;
        }
    }

    public void CancelEdit()
    {
        IsEditOpen = false;
        EditErrorText = null;
    }

    public void OpenAddForm()
    {
        if (IsBusy)
        {
            return;
        }

        CloseAllMenus();
        NewAccountName = string.Empty;
        NewAccountEmail = string.Empty;
        NewAccountTag = string.Empty;
        NewAccountNote = string.Empty;
        AddErrorText = null;
        IsAddFormOpen = true;
    }

    public void CloseAddForm()
    {
        IsAddFormOpen = false;
        AddErrorText = null;
    }

    public void SubmitAddAccount()
    {
        if (string.IsNullOrWhiteSpace(NewAccountName))
        {
            AddErrorText = "Name is required.";
            return;
        }

        try
        {
            var addedName = NewAccountName.Trim();
            _accountService.Add(SelectedApp, addedName, NewAccountEmail, NewAccountTag, NewAccountNote);
            CloseAddForm();
            ReloadAccounts();
            UpdateReadyStatus();
            ShowToast($"Added '{addedName}'.", isError: false);
        }
        catch (Exception ex)
        {
            AddErrorText = ex.Message;
        }
    }

    public void SetCooldown(AccountCardViewModel card, TimeSpan duration)
    {
        if (IsBusy)
        {
            return;
        }

        try
        {
            _accountService.SetCooldown(SelectedApp, card.Id, duration);
            ReloadAccounts();
            _ = NotifyLockScreenIfEnabledAsync();
            var label = AccountService.FormatCooldownRemaining(_utcNow().Add(duration), _utcNow()) ?? "";
            ShowToast($"Marked '{card.Name}' exhausted ({label}).", isError: false);
        }
        catch (Exception ex)
        {
            ShowToast($"Failed to set cooldown: {ex.Message}", isError: true);
        }
    }

    public void ClearCooldown(AccountCardViewModel card)
    {
        if (IsBusy)
        {
            return;
        }

        try
        {
            _accountService.ClearCooldown(SelectedApp, card.Id);
            ReloadAccounts();
            _ = NotifyLockScreenIfEnabledAsync();
            ShowToast($"Cleared cooldown for '{card.Name}'.", isError: false);
        }
        catch (Exception ex)
        {
            ShowToast($"Failed to clear cooldown: {ex.Message}", isError: true);
        }
    }

    public async Task ConfirmAcceptAsync()
    {
        var action = _pendingConfirmAction;
        _pendingConfirmAction = null;
        IsConfirmOpen = false;

        if (action is not null)
        {
            await action();
        }
    }

    public void CancelConfirm()
    {
        _pendingConfirmAction = null;
        IsConfirmOpen = false;
    }

    public async Task ExecuteSwitchAsync(AppKind app, AccountCardViewModel card)
    {
        if (IsBusy)
        {
            return;
        }

        var appDef = _profileStore.GetAppDefinition(app);
        IsBusy = true;
        StatusText = $"Switching {appDef.DisplayName} to {card.Name}...";
        ClearToast();
        SwitchStartedForQuickPeek?.Invoke();

        try
        {
            var result = await Task.Run(() => _switchEngine.Switch(app, card.Id));
            ReloadAccounts();
            await RefreshProcessStatusAsync();
            await RefreshUsageOnlyAsync(includeAntigravityCli: app == AppKind.Antigravity, forceAgy: app == AppKind.Antigravity);
            UpdateReadyStatus();
            ShowToast(result.Message, isError: !result.Ok);
        }
        catch (Exception ex)
        {
            ReloadAccounts();
            UpdateReadyStatus();
            ShowToast($"Switch failed: {ex.Message}", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExecuteSaveSnapshotAsync(AppKind app, AccountCardViewModel card)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusText = $"Saving snapshot for {card.Name}...";
        ClearToast();

        try
        {
            var result = await Task.Run(() => _profileStore.SaveSnapshot(app, card.Id));
            ReloadAccounts();
            UpdateReadyStatus();

            var skippedNote = result.SkippedFiles.Count > 0
                ? $" ({result.SkippedFiles.Count} locked file(s) skipped)"
                : string.Empty;
            ShowToast($"Saved snapshot for '{card.Name}'.{skippedNote}", isError: false);
        }
        catch (Exception ex)
        {
            ReloadAccounts();
            UpdateReadyStatus();
            ShowToast($"Save failed: {ex.Message}", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void OpenProfilesFolder()
    {
        try
        {
            _folderOpener.OpenFolder(_profileStore.ProfilesRootDirectory);
        }
        catch (Exception ex)
        {
            ShowToast($"Could not open profiles folder: {ex.Message}", isError: true);
        }
    }

    public async Task ExportBackupAsync()
    {
        if (IsBusy)
        {
            return;
        }

        CloseAllMenus();
        string? destinationPath;
        IsFileDialogOpen = true;
        try
        {
            var suggested = $"account-switcher-backup-{_utcNow().LocalDateTime:yyyyMMdd}.acsw";
            destinationPath = _fileDialogService.PickExportBackupPath(suggested);
        }
        finally
        {
            IsFileDialogOpen = false;
        }

        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            return;
        }

        IsBusy = true;
        StatusText = "Exporting encrypted backup...";
        ClearToast();
        try
        {
            await Task.Run(() => _backupService.Export(destinationPath));
            UpdateReadyStatus();
            ShowToast($"Exported backup to {Path.GetFileName(destinationPath)}.", isError: false);
        }
        catch (Exception ex)
        {
            UpdateReadyStatus();
            ShowToast($"Export failed: {ex.Message}", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void RequestImportBackup()
    {
        if (IsBusy)
        {
            return;
        }

        CloseAllMenus();
        string? sourcePath;
        IsFileDialogOpen = true;
        try
        {
            sourcePath = _fileDialogService.PickImportBackupPath();
        }
        finally
        {
            IsFileDialogOpen = false;
        }

        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return;
        }

        ShowConfirm(
            title: "Import backup",
            message: $"Restore config and profiles from '{Path.GetFileName(sourcePath)}'? Current local state will be backed up first.",
            actionLabel: "Import",
            isDestructive: false,
            onConfirm: () => ExecuteImportBackupAsync(sourcePath));
    }

    public async Task ExecuteImportBackupAsync(string sourcePath)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusText = "Importing encrypted backup...";
        ClearToast();

        try
        {
            var result = await Task.Run(() => _backupService.Import(sourcePath));
            _config = _configStore.Load();

            if (_selectedApp != _config.SelectedApp)
            {
                _selectedApp = _config.SelectedApp;
                OnPropertyChanged(nameof(SelectedApp));
                OnPropertyChanged(nameof(IsClassicSelected));
                OnPropertyChanged(nameof(IsCodexSelected));
                OnPropertyChanged(nameof(IsAntigravitySelected));
                OnPropertyChanged(nameof(IsSelectedAppRunning));
                OnPropertyChanged(nameof(ShowAgyChip));
                OnPropertyChanged(nameof(CanImportChatGptExport));
                OnPropertyChanged(nameof(HasLocalConversationSource));
                OnPropertyChanged(nameof(ConversationsEmptyText));
            }

            if (_isLocked != _config.Locked)
            {
                _isLocked = _config.Locked;
                OnPropertyChanged(nameof(IsLocked));
                OnPropertyChanged(nameof(LockTooltip));
            }

            var sideBySide = _config.CodexMode == CodexMode.SideBySide;
            if (_isSideBySide != sideBySide)
            {
                _isSideBySide = sideBySide;
                OnPropertyChanged(nameof(IsSideBySide));
            }

            if (_isCompactMode != _config.CompactMode)
            {
                _isCompactMode = _config.CompactMode;
                OnPropertyChanged(nameof(IsCompactMode));
                OnPropertyChanged(nameof(CompactModeTooltip));
                OnPropertyChanged(nameof(WindowWidthDip));
            }

            if (_isLockScreenWallpaperEnabled != _config.LockScreenWallpaperEnabled)
            {
                LockScreenWallpaperEnabled = _config.LockScreenWallpaperEnabled;
            }

            ReloadAccounts();
            UpdateReadyStatus();
            StateChangedForTray?.Invoke();
            BackupImported?.Invoke();
            ShowToast($"Restored backup ({result.RestoredProfileFilesCount} file(s)). Pre-import backup saved.", isError: false);
        }
        catch (Exception ex)
        {
            ReloadAccounts();
            UpdateReadyStatus();
            ShowToast($"Import failed: {ex.Message}", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyConversationFilter()
    {
        FilteredConversations.Clear();
        var query = ConversationSearchText?.Trim();
        foreach (var item in _allConversations)
        {
            if (string.IsNullOrEmpty(query) ||
                item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Preview.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(item.WorkspaceOrCwd) &&
                 item.WorkspaceOrCwd.Contains(query, StringComparison.OrdinalIgnoreCase)))
            {
                FilteredConversations.Add(item);
            }
        }

        ExportAllConversationsCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(ShowConversationsEmpty));
    }

    private string GetCurrentAccountSlug()
    {
        var active = Accounts.FirstOrDefault(a => a.IsActive);
        if (active is not null)
        {
            return active.Id;
        }

        if (_detectionResults.TryGetValue(SelectedApp, out var det) &&
            !string.IsNullOrWhiteSpace(det.Email))
        {
            return det.Email.Split('@')[0];
        }

        return "default";
    }

    private string GetCurrentAccountLabel()
    {
        var active = Accounts.FirstOrDefault(a => a.IsActive);
        if (active is not null)
        {
            return !string.IsNullOrWhiteSpace(active.Email)
                ? $"{active.Name} ({active.Email})"
                : active.Name;
        }

        if (_detectionResults.TryGetValue(SelectedApp, out var det) &&
            !string.IsNullOrWhiteSpace(det.Email))
        {
            return det.Email;
        }

        return "default";
    }

    private AccountDetectionResult DetectApp(
        AppKind app,
        IReadOnlyList<AccountEntry> accounts,
        string? configuredActiveAccountId)
    {
        if (_activeAccountDetector is ActiveAccountDetector fullDetector)
        {
            return fullDetector.DetectDetails(app, accounts, configuredActiveAccountId);
        }

        var id = _activeAccountDetector.DetectActiveAccountId(app, accounts, configuredActiveAccountId);
        return new AccountDetectionResult(
            Email: null,
            MatchedAccountId: id,
            DisplayName: null,
            PlanType: null,
            IsUnknownAccount: false,
            Source: "detector");
    }

    private bool ApplyDetectionResults(Dictionary<AppKind, AccountDetectionResult> next)
    {
        var selectedChanged = false;
        foreach (var (app, result) in next)
        {
            if (app == SelectedApp)
            {
                if (!_detectionResults.TryGetValue(app, out var prev) ||
                    !string.Equals(prev.MatchedAccountId, result.MatchedAccountId, StringComparison.OrdinalIgnoreCase) ||
                    prev.IsUnknownAccount != result.IsUnknownAccount ||
                    !string.Equals(prev.Email, result.Email, StringComparison.OrdinalIgnoreCase))
                {
                    selectedChanged = true;
                }
            }

            _detectionResults[app] = result;
        }

        if (selectedChanged)
        {
            RaiseDetectionBannerProperties();
        }

        return selectedChanged;
    }

    private void RaiseDetectionBannerProperties()
    {
        OnPropertyChanged(nameof(UnknownAccountEmail));
        OnPropertyChanged(nameof(HasUnknownAccount));
        OnPropertyChanged(nameof(UnknownAccountBannerText));
        AddUnknownAccountCommand.RaiseCanExecuteChanged();
    }

    private string? GetDisplayActiveAccountId(AppKind app)
    {
        if (_detectionResults.TryGetValue(app, out var detected))
        {
            if (detected.IsUnknownAccount)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(detected.MatchedAccountId))
            {
                return detected.MatchedAccountId;
            }
        }

        return _config.ActiveAccount.TryGetValue(app, out var configured) ? configured : null;
    }

    private void DetectActiveAccountsInto(AppConfig config, Dictionary<AppKind, AccountDetectionResult> target)
    {
        foreach (var app in Enum.GetValues<AppKind>())
        {
            var configured = config.ActiveAccount.TryGetValue(app, out var id) ? id : null;
            target[app] = DetectApp(app, config.GetAccounts(app), configured);
        }
    }

    public void ClearToast()
    {
        ToastMessage = null;
        ToastIsError = false;
    }

    private void ShowConfirm(
        string title,
        string message,
        string actionLabel,
        bool isDestructive,
        Func<Task> onConfirm)
    {
        ConfirmTitle = title;
        ConfirmMessage = message;
        ConfirmActionLabel = actionLabel;
        ConfirmIsDestructive = isDestructive;
        _pendingConfirmAction = onConfirm;
        IsConfirmOpen = true;
    }

    private void ShowToast(string message, bool isError)
    {
        ToastIsError = isError;
        ToastMessage = message;
    }

    private void UpdateReadyStatus()
    {
        var appDef = _profileStore.GetAppDefinition(SelectedApp);
        var active = Accounts.FirstOrDefault(a => a.IsActive);
        var modeSuffix = SelectedApp == AppKind.CodexApp && IsSideBySide ? " (Side-by-side)" : string.Empty;

        if (active is not null)
        {
            StatusText = $"{appDef.DisplayName}{modeSuffix} · {active.Name}";
        }
        else if (HasUnknownAccount)
        {
            StatusText = $"{appDef.DisplayName}{modeSuffix} · Unknown: {UnknownAccountEmail}";
        }
        else
        {
            StatusText = $"{appDef.DisplayName}{modeSuffix} · No active account";
        }
    }

    public async Task ToggleLockScreenWallpaperAsync()
    {
        if (_isTogglingLockScreen || IsBusy)
        {
            return;
        }

        _isTogglingLockScreen = true;
        ToggleLockScreenWallpaperCommand.RaiseCanExecuteChanged();
        try
        {
            var nextEnabled = !LockScreenWallpaperEnabled;
            var snapshot = BuildLockScreenStatusSnapshot();
            var result = await _lockScreenCoordinator.SetEnabledAsync(
                nextEnabled,
                snapshot,
                _config.PreviousLockScreenImagePath);

            _config.LockScreenWallpaperEnabled = result.IsEnabled;
            _config.PreviousLockScreenImagePath = result.IsEnabled
                ? result.PreviousImagePath
                : null;
            _configStore.Save(_config);

            LockScreenWallpaperEnabled = result.IsEnabled;
            ShowToast(result.StatusMessage, isError: !result.Success);
        }
        finally
        {
            _isTogglingLockScreen = false;
            ToggleLockScreenWallpaperCommand.RaiseCanExecuteChanged();
        }
    }

    public LockScreenStatusSnapshot BuildLockScreenStatusSnapshot()
    {
        var nowUtc = _utcNow().ToUniversalTime();
        var apps = new[] { AppKind.Classic, AppKind.CodexApp, AppKind.Antigravity };
        var entries = new List<LockScreenAppStatus>(apps.Length);

        foreach (var app in apps)
        {
            var appDef = _profileStore.GetAppDefinition(app);
            var appDisplayName = app == AppKind.CodexApp ? "ChatGPT App" : appDef.DisplayName;
            var accounts = _config.GetAccounts(app);
            var activeId = GetDisplayActiveAccountId(app);
            var activeEntry = !string.IsNullOrWhiteSpace(activeId)
                ? accounts.FirstOrDefault(a => string.Equals(a.Id, activeId, StringComparison.OrdinalIgnoreCase))
                : null;

            _detectionResults.TryGetValue(app, out var detection);
            var isUnknownActive = activeEntry is null && detection is { IsUnknownAccount: true };
            var isActive = activeEntry is not null || isUnknownActive;

            var rawLabel = activeEntry is not null
                ? activeEntry.Name
                : isUnknownActive
                    ? LockScreenPrivacy.SanitizeDisplayLabel(detection?.DisplayName, LockScreenPrivacy.DefaultFallbackLabel)
                    : "Not signed in";

            var safeLabel = LockScreenPrivacy.SanitizeDisplayLabel(rawLabel, LockScreenPrivacy.DefaultFallbackLabel);

            int? usage5h = null;
            int? usage7d = null;
            string? resetLabel = null;
            if (activeEntry is not null &&
                _usageCache.TryGetValue(UsageCacheStore.GetKey(app, activeEntry.Id), out var usage) &&
                usage.IsAvailable)
            {
                if (usage.FiveHourRemainingPercent is { } fh)
                {
                    usage5h = (int)Math.Round(Math.Clamp(fh, 0, 100));
                }

                if (usage.WeeklyRemainingPercent is { } wk)
                {
                    usage7d = (int)Math.Round(Math.Clamp(wk, 0, 100));
                }

                var resetUtc = usage.FiveHourResetUtc ?? usage.WeeklyResetUtc;
                if (resetUtc is { } r)
                {
                    var local = r.ToLocalTime();
                    var localNow = nowUtc.ToLocalTime();
                    var formatted = local.Date == localNow.Date
                        ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
                        : local.ToString("MMM d HH:mm", CultureInfo.InvariantCulture);
                    resetLabel = $"Resets {formatted}";
                }
            }

            var cooldownSummary = activeEntry is not null
                ? AccountService.FormatCooldownRemaining(activeEntry.CooldownUntilUtc, nowUtc)
                : null;

            entries.Add(new LockScreenAppStatus(
                appKind: app,
                appDisplayName: appDisplayName,
                displayLabel: safeLabel,
                usage5hRemainingPercent: usage5h,
                usage7dRemainingPercent: usage7d,
                cooldownSummary: cooldownSummary,
                resetTimeLabel: resetLabel,
                isActive: isActive));
        }

        return new LockScreenStatusSnapshot(entries, _utcNow().ToLocalTime());
    }

    private async Task NotifyLockScreenIfEnabledAsync()
    {
        if (!LockScreenWallpaperEnabled)
        {
            return;
        }

        try
        {
            var snapshot = BuildLockScreenStatusSnapshot();
            await _lockScreenCoordinator.NotifyStatusChangedAsync(snapshot, LockScreenWallpaperEnabled);
        }
        catch
        {
            // Lock-screen updates are best-effort and must never disrupt widget flows.
        }
    }

    private bool SyncAutoStartOnInit(AppConfig config)
    {
        try
        {
            var actual = _autoStartService.IsEnabled();
            if (actual != config.AutoStart)
            {
                config.AutoStart = actual;
                _configStore.Save(config);
            }

            return actual;
        }
        catch
        {
            return config.AutoStart;
        }
    }
}
