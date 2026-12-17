using System.Globalization;
using ChatGPTSwitcher.Core.Accounts;
using ChatGPTSwitcher.Core.Usage;

namespace ChatGPTSwitcher.App.ViewModels;

/// <summary>
/// View model for a single account card inside the selected application tab.
/// </summary>
public sealed class AccountCardViewModel : ObservableObject
{
    private readonly MainViewModel _parent;
    private string _name;
    private string _email;
    private string _tag;
    private string _note;
    private DateTimeOffset? _cooldownUntilUtc;
    private string? _cooldownRemainingText;
    private UsageSnapshot? _usage;
    private bool _supportsLocalUsage;
    private bool _isActive;
    private bool _isSaved;
    private bool _isMenuOpen;
    private bool _isBusy;

    public AccountCardViewModel(
        MainViewModel parent,
        string id,
        string name,
        string email,
        string? tag,
        string? note,
        DateTimeOffset? cooldownUntilUtc,
        DateTimeOffset nowUtc,
        bool isActive,
        bool isSaved,
        bool isBusy,
        UsageSnapshot? usage = null,
        bool supportsLocalUsage = true)
    {
        _parent = parent ?? throw new ArgumentNullException(nameof(parent));
        Id = id;
        _name = name;
        _email = email;
        _tag = tag?.Trim() ?? string.Empty;
        _note = note?.Trim() ?? string.Empty;
        _cooldownUntilUtc = cooldownUntilUtc;
        _cooldownRemainingText = AccountService.FormatCooldownRemaining(cooldownUntilUtc, nowUtc);
        _usage = usage;
        _supportsLocalUsage = supportsLocalUsage;
        _isActive = isActive;
        _isSaved = isSaved;
        _isBusy = isBusy;

        SwitchCommand = new RelayCommand(() => _parent.RequestSwitch(this), () => CanSwitch);
        SaveCurrentCommand = new RelayCommand(() => _parent.RequestSaveCurrent(this), () => CanSaveCurrent);
        ToggleMenuCommand = new RelayCommand(() => _parent.ToggleCardMenu(this), () => !_isBusy);
        BeginEditCommand = new RelayCommand(() =>
        {
            IsMenuOpen = false;
            _parent.OpenEditDialog(this);
        }, () => !_isBusy);
        RemoveCommand = new RelayCommand(() =>
        {
            IsMenuOpen = false;
            _parent.RequestRemove(this);
        }, () => CanRemove);
        MarkExhausted5hCommand = new RelayCommand(() =>
        {
            IsMenuOpen = false;
            _parent.SetCooldown(this, TimeSpan.FromHours(5));
        }, () => !_isBusy);
        MarkExhausted24hCommand = new RelayCommand(() =>
        {
            IsMenuOpen = false;
            _parent.SetCooldown(this, TimeSpan.FromHours(24));
        }, () => !_isBusy);
        MarkExhausted7dCommand = new RelayCommand(() =>
        {
            IsMenuOpen = false;
            _parent.SetCooldown(this, TimeSpan.FromDays(7));
        }, () => !_isBusy);
        ClearCooldownCommand = new RelayCommand(() =>
        {
            IsMenuOpen = false;
            _parent.ClearCooldown(this);
        }, () => IsCoolingDown && !_isBusy);
    }

    public string Id { get; }

    public string Name
    {
        get => _name;
        private set
        {
            if (SetProperty(ref _name, value))
            {
                OnPropertyChanged(nameof(Initial));
                OnPropertyChanged(nameof(CompactPillToolTip));
            }
        }
    }

    public string Initial
    {
        get
        {
            var trimmed = Name?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return "?";
            }

            return char.ToUpperInvariant(trimmed[0]).ToString();
        }
    }

    public string Email
    {
        get => _email;
        private set
        {
            if (SetProperty(ref _email, value))
            {
                OnPropertyChanged(nameof(HasEmail));
            }
        }
    }

    public bool HasEmail => !string.IsNullOrWhiteSpace(Email);

    public string Tag
    {
        get => _tag;
        private set
        {
            if (SetProperty(ref _tag, value))
            {
                OnPropertyChanged(nameof(HasTag));
            }
        }
    }

    public bool HasTag => !string.IsNullOrWhiteSpace(Tag);

    public string Note
    {
        get => _note;
        private set
        {
            if (SetProperty(ref _note, value))
            {
                OnPropertyChanged(nameof(HasNote));
                OnPropertyChanged(nameof(CardToolTip));
                OnPropertyChanged(nameof(CompactPillToolTip));
            }
        }
    }

    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    public string? CardToolTip => HasNote ? Note : null;

    public string? CooldownRemainingText
    {
        get => _cooldownRemainingText;
        private set
        {
            if (SetProperty(ref _cooldownRemainingText, value))
            {
                OnPropertyChanged(nameof(IsCoolingDown));
                OnPropertyChanged(nameof(CooldownTooltip));
                OnPropertyChanged(nameof(CompactPillToolTip));
                OnPropertyChanged(nameof(ShowCompactUsageBar));
                OnPropertyChanged(nameof(ShowManualUsageFallback));
                ClearCooldownCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsCoolingDown => !string.IsNullOrEmpty(CooldownRemainingText);

    public string? CooldownTooltip => IsCoolingDown ? $"Cooldown: {CooldownRemainingText} remaining" : null;

    public UsageSnapshot? Usage
    {
        get => _usage;
        private set
        {
            _usage = value;
            RaiseUsageProperties();
        }
    }

    public bool HasUsage => Usage is { IsAvailable: true } &&
                            (Usage.FiveHourRemainingPercent.HasValue || Usage.WeeklyRemainingPercent.HasValue);

    public bool HasFiveHourUsage => Usage is { IsAvailable: true, FiveHourRemainingPercent: not null };

    public bool HasWeeklyUsage => Usage is { IsAvailable: true, WeeklyRemainingPercent: not null };

    public double FiveHourPercent => Math.Clamp(Usage?.FiveHourRemainingPercent ?? 0, 0, 100);

    public double WeeklyPercent => Math.Clamp(Usage?.WeeklyRemainingPercent ?? 0, 0, 100);

    public double CompactBarPercent => HasFiveHourUsage ? FiveHourPercent : (HasWeeklyUsage ? WeeklyPercent : 0);

    public bool ShowCompactUsageBar => !IsCoolingDown && HasUsage;

    public bool ShowManualUsageFallback => !_supportsLocalUsage && !HasUsage && !IsCoolingDown;

    public string CompactUsageText =>
        HasFiveHourUsage ? $"{Math.Round(FiveHourPercent):0}%" :
        HasWeeklyUsage ? $"{Math.Round(WeeklyPercent):0}%" :
        string.Empty;

    public string UsageSummaryText => FormatUsageSummary(Usage);

    public string CompactPillToolTip
    {
        get
        {
            var parts = new List<string> { Name };
            if (IsActive) parts.Add("Active");
            else if (!IsSaved) parts.Add("Not saved");
            if (IsCoolingDown) parts.Add($"Cooldown: {CooldownRemainingText}");
            if (HasUsage) parts.Add(UsageSummaryText);
            else if (!_supportsLocalUsage) parts.Add("Manual / no local usage");
            if (HasNote) parts.Add(Note);
            return string.Join(" · ", parts);
        }
    }

    public bool IsActive
    {
        get => _isActive;
        internal set
        {
            if (SetProperty(ref _isActive, value))
            {
                RaiseStateProperties();
                OnPropertyChanged(nameof(CompactPillToolTip));
            }
        }
    }

    public bool IsSaved
    {
        get => _isSaved;
        private set
        {
            if (SetProperty(ref _isSaved, value))
            {
                OnPropertyChanged(nameof(SnapshotBadgeText));
                OnPropertyChanged(nameof(CompactPillToolTip));
            }
        }
    }

    public string SnapshotBadgeText => IsSaved ? "Saved" : "Not saved";

    public bool IsBusy
    {
        get => _isBusy;
        internal set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RaiseStateProperties();
            }
        }
    }

    public bool IsMenuOpen
    {
        get => _isMenuOpen;
        set => SetProperty(ref _isMenuOpen, value);
    }

    public bool CanSwitch => IsSaved && !IsActive && !IsBusy;
    public bool CanSaveCurrent => !IsBusy;
    public bool CanRemove => !IsActive && !IsBusy;

    public RelayCommand SwitchCommand { get; }
    public RelayCommand SaveCurrentCommand { get; }
    public RelayCommand ToggleMenuCommand { get; }
    public RelayCommand BeginEditCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand MarkExhausted5hCommand { get; }
    public RelayCommand MarkExhausted24hCommand { get; }
    public RelayCommand MarkExhausted7dCommand { get; }
    public RelayCommand ClearCooldownCommand { get; }

    internal void Update(
        string name,
        string email,
        string? tag,
        string? note,
        DateTimeOffset? cooldownUntilUtc,
        DateTimeOffset nowUtc,
        bool isActive,
        bool isSaved,
        bool isBusy,
        UsageSnapshot? usage,
        bool supportsLocalUsage)
    {
        Name = name;
        Email = email;
        Tag = tag?.Trim() ?? string.Empty;
        Note = note?.Trim() ?? string.Empty;
        _cooldownUntilUtc = cooldownUntilUtc;
        CooldownRemainingText = AccountService.FormatCooldownRemaining(cooldownUntilUtc, nowUtc);
        _supportsLocalUsage = supportsLocalUsage;
        Usage = usage;

        var stateChanged = _isActive != isActive || _isSaved != isSaved || _isBusy != isBusy;
        _isActive = isActive;
        OnPropertyChanged(nameof(IsActive));
        IsSaved = isSaved;
        if (_isBusy != isBusy)
        {
            _isBusy = isBusy;
            OnPropertyChanged(nameof(IsBusy));
        }

        if (stateChanged)
        {
            RaiseStateProperties();
            OnPropertyChanged(nameof(CompactPillToolTip));
        }
    }

    internal void SetUsage(UsageSnapshot? usage, bool supportsLocalUsage)
    {
        _supportsLocalUsage = supportsLocalUsage;
        Usage = usage;
    }

    internal bool RefreshCooldown(DateTimeOffset nowUtc)
    {
        var next = AccountService.FormatCooldownRemaining(_cooldownUntilUtc, nowUtc);
        var expired = _cooldownUntilUtc is not null && next is null;
        if (expired)
        {
            _cooldownUntilUtc = null;
        }

        CooldownRemainingText = next;
        return expired;
    }

    private void RaiseUsageProperties()
    {
        OnPropertyChanged(nameof(Usage));
        OnPropertyChanged(nameof(HasUsage));
        OnPropertyChanged(nameof(HasFiveHourUsage));
        OnPropertyChanged(nameof(HasWeeklyUsage));
        OnPropertyChanged(nameof(FiveHourPercent));
        OnPropertyChanged(nameof(WeeklyPercent));
        OnPropertyChanged(nameof(CompactBarPercent));
        OnPropertyChanged(nameof(ShowCompactUsageBar));
        OnPropertyChanged(nameof(ShowManualUsageFallback));
        OnPropertyChanged(nameof(CompactUsageText));
        OnPropertyChanged(nameof(UsageSummaryText));
        OnPropertyChanged(nameof(CompactPillToolTip));
    }

    private static string FormatUsageSummary(UsageSnapshot? usage)
    {
        if (usage is not { IsAvailable: true })
        {
            return string.Empty;
        }

        var parts = new List<string>();
        if (usage.FiveHourRemainingPercent is { } fh)
        {
            parts.Add($"5h {Math.Round(Math.Clamp(fh, 0, 100)):0}%");
        }

        if (usage.WeeklyRemainingPercent is { } wk)
        {
            parts.Add($"7d {Math.Round(Math.Clamp(wk, 0, 100)):0}%");
        }

        var reset = usage.FiveHourResetUtc ?? usage.WeeklyResetUtc;
        if (reset is { } resetUtc)
        {
            var local = resetUtc.ToLocalTime();
            var resetLabel = local.Date == DateTimeOffset.Now.Date
                ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
                : local.ToString("MMM d HH:mm", CultureInfo.InvariantCulture);
            parts.Add($"resets {resetLabel}");
        }

        return string.Join(" · ", parts);
    }

    private void RaiseStateProperties()
    {
        OnPropertyChanged(nameof(CanSwitch));
        OnPropertyChanged(nameof(CanSaveCurrent));
        OnPropertyChanged(nameof(CanRemove));
        SwitchCommand.RaiseCanExecuteChanged();
        SaveCurrentCommand.RaiseCanExecuteChanged();
        ToggleMenuCommand.RaiseCanExecuteChanged();
        BeginEditCommand.RaiseCanExecuteChanged();
        RemoveCommand.RaiseCanExecuteChanged();
        MarkExhausted5hCommand.RaiseCanExecuteChanged();
        MarkExhausted24hCommand.RaiseCanExecuteChanged();
        MarkExhausted7dCommand.RaiseCanExecuteChanged();
        ClearCooldownCommand.RaiseCanExecuteChanged();
    }
}
