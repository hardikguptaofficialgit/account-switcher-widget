using ChatGPTSwitcher.Core.Conversations;

namespace ChatGPTSwitcher.App.ViewModels;

/// <summary>
/// View model for a conversation item inside the Conversations drawer.
/// </summary>
public sealed class ConversationItemViewModel : ObservableObject
{
    private readonly MainViewModel _parent;
    private bool _isExporting;

    public ConversationItemViewModel(MainViewModel parent, ConversationSummary summary)
    {
        _parent = parent ?? throw new ArgumentNullException(nameof(parent));
        Summary = summary ?? throw new ArgumentNullException(nameof(summary));

        ExportCommand = new AsyncRelayCommand(() => _parent.ExportConversationAsync(this), () => !_isExporting);
        CopyCommand = new AsyncRelayCommand(() => _parent.CopyConversationAsync(this), () => !_isExporting);
    }

    public ConversationSummary Summary { get; }
    public string Id => Summary.Id;
    public string Title => Summary.Title;
    public string Preview => Summary.Preview;
    public bool HasPreview => !string.IsNullOrWhiteSpace(Preview);
    public string DateText => Summary.TimestampUtc == default
        ? "Unknown date"
        : Summary.TimestampUtc.ToLocalTime().ToString("MMM d, HH:mm");

    public string CountText => Summary.MessageCount > 0
        ? $"{Summary.MessageCount} msgs"
        : "session";

    public string? WorkspaceOrCwd => Summary.WorkspaceOrCwd;

    public bool IsExporting
    {
        get => _isExporting;
        internal set
        {
            if (SetProperty(ref _isExporting, value))
            {
                ExportCommand.RaiseCanExecuteChanged();
                CopyCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public AsyncRelayCommand ExportCommand { get; }
    public AsyncRelayCommand CopyCommand { get; }
}
