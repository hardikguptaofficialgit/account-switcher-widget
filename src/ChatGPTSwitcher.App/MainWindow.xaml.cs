using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ChatGPTSwitcher.App.Interop;
using ChatGPTSwitcher.App.ViewModels;
using ChatGPTSwitcher.Core.Models;
using Microsoft.Win32;

namespace ChatGPTSwitcher.App;

public sealed class InverseBoolToVisConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is not Visibility.Visible;
}

public partial class MainWindow : Window
{
    private const int HotkeyId = 0x4D33;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkS = 0x53;
    private const int WmHotKey = 0x0312;

    private static readonly Duration TabAnimDuration = new(TimeSpan.FromMilliseconds(165));
    private static readonly Duration QuickPeekFadeDuration = new(TimeSpan.FromMilliseconds(160));
    private static readonly CubicEase EaseOut = new() { EasingMode = EasingMode.EaseOut };

    private readonly MainViewModel _viewModel;
    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _toastTimer;
    private DesktopPinningHelper? _pinningHelper;
    private HwndSource? _hotkeySource;
    private bool _hotkeyRegistered;
    private bool _isQuickPeek;
    private bool _isExitingQuickPeek;
    private bool _isUserHidden;
    private bool _isDragging;
    private int _lastTabIndex;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;
        _lastTabIndex = GetTabIndex(_viewModel.SelectedApp);

        InitializeComponent();

        _pollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _pollTimer.Tick += async (_, _) => await _viewModel.RefreshProcessStatusAsync();

        _toastTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            if (!_viewModel.ToastIsError)
            {
                _viewModel.ClearToast();
            }
        };

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.SwitchStartedForQuickPeek += OnSwitchStartedForQuickPeek;
        _viewModel.BackupImported += OnBackupImported;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Deactivated += OnWindowDeactivated;
        SizeChanged += OnWindowSizeChanged;
        DpiChanged += OnWindowDpiChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Closing += OnClosing;
    }

    public event Action? HotkeyRegistrationFailed;

    public bool AllowClose { get; set; }

    public void ToggleVisibility()
    {
        if (IsVisible)
        {
            HideToTray();
        }
        else
        {
            ShowFromTray();
        }
    }

    public void HideToTray()
    {
        _isUserHidden = true;
        _viewModel.CloseAllMenus();
        Hide();
    }

    public void ShowFromTray()
    {
        _isUserHidden = false;
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        ClampAndApplyPosition(_viewModel.GetSavedWindowPosition());
        _pinningHelper?.ReassertNow(force: true);
    }

    public void RevealAndHighlight()
    {
        ShowFromTray();
        PulseHighlight();
    }

    public void ResetPositionToTopRight()
    {
        _isUserHidden = false;
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        var (width, height) = GetCurrentSizeDip();
        var (x, y) = WindowPositionHelper.GetTopRightPosition(
            width,
            height,
            WindowPositionHelper.GetDipWorkAreas(this));

        Left = x;
        Top = y;
        _viewModel.SaveWindowPosition(x, y);
        _pinningHelper?.ReassertNow(force: true);
        PulseHighlight();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _pinningHelper = new DesktopPinningHelper(this, () => _isUserHidden);
        ClampAndApplyPosition(_viewModel.GetSavedWindowPosition());

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            _hotkeySource = HwndSource.FromHwnd(hwnd);
            _hotkeySource?.AddHook(HotkeyWndProc);
            _hotkeyRegistered = RegisterHotKey(hwnd, HotkeyId, ModControl | ModAlt | ModNoRepeat, VkS);
            if (!_hotkeyRegistered)
            {
                HotkeyRegistrationFailed?.Invoke();
            }
        }
    }

    private IntPtr HotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotKey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            ToggleQuickPeek();
        }

        return IntPtr.Zero;
    }

    public void ToggleQuickPeek()
    {
        if (_isQuickPeek)
        {
            ExitQuickPeek();
        }
        else
        {
            EnterQuickPeek();
        }
    }

    private void EnterQuickPeek()
    {
        _isExitingQuickPeek = false;
        _isQuickPeek = true;
        _isUserHidden = false;

        if (_pinningHelper is not null)
        {
            _pinningHelper.IsQuickPeek = true;
        }

        BeginAnimation(OpacityProperty, null);
        Opacity = 0;

        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        ClampAndApplyPosition(_viewModel.GetSavedWindowPosition());
        Topmost = true;
        Activate();
        Focus();

        var fadeIn = new DoubleAnimation(0.0, 1.0, QuickPeekFadeDuration)
        {
            EasingFunction = EaseOut
        };
        BeginAnimation(OpacityProperty, fadeIn);
    }

    private void ExitQuickPeek()
    {
        if (!_isQuickPeek || _isExitingQuickPeek)
        {
            return;
        }

        _isExitingQuickPeek = true;
        _viewModel.CloseAllMenus();

        var fadeOut = new DoubleAnimation(Opacity, 0.0, QuickPeekFadeDuration)
        {
            EasingFunction = EaseOut
        };
        fadeOut.Completed += (_, _) =>
        {
            _isQuickPeek = false;
            _isExitingQuickPeek = false;
            Topmost = false;

            if (_pinningHelper is not null)
            {
                _pinningHelper.IsQuickPeek = false;
                _pinningHelper.ReassertNow(force: true);
            }

            if (!_isUserHidden && IsVisible)
            {
                var settleFade = new DoubleAnimation(0.0, 1.0, QuickPeekFadeDuration)
                {
                    EasingFunction = EaseOut
                };
                BeginAnimation(OpacityProperty, settleFade);
            }
            else
            {
                BeginAnimation(OpacityProperty, null);
                Opacity = 1.0;
            }
        };

        BeginAnimation(OpacityProperty, fadeOut);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (!_isQuickPeek || _isExitingQuickPeek || _viewModel.IsFileDialogOpen)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_isQuickPeek &&
                !_isExitingQuickPeek &&
                !_viewModel.IsFileDialogOpen &&
                !IsActive &&
                !_viewModel.Accounts.Any(c => c.IsMenuOpen))
            {
                ExitQuickPeek();
            }
        });
    }

    private void OnSwitchStartedForQuickPeek()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isQuickPeek)
            {
                ExitQuickPeek();
            }
        });
    }

    private void OnBackupImported()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!_isUserHidden && IsLoaded)
            {
                var (x, y) = ClampAndApplyPosition(_viewModel.GetSavedWindowPosition());
                _viewModel.SaveWindowPosition(x, y);
                SnapActiveTabPill();
                _pinningHelper?.ReassertNow();
            }
        });
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var (clampedX, clampedY) = ClampAndApplyPosition(_viewModel.GetSavedWindowPosition());
        _viewModel.SaveWindowPosition(clampedX, clampedY);
        SnapActiveTabPill();
        _pinningHelper?.ReassertNow(force: true);

        await _viewModel.RefreshProcessStatusAsync();
        _pollTimer.Start();
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsLoaded || _isDragging || _isUserHidden)
        {
            return;
        }

        ClampAndApplyPosition((Left, Top));
    }

    private void OnWindowDpiChanged(object sender, System.Windows.DpiChangedEventArgs e)
    {
        if (_isUserHidden)
        {
            return;
        }

        var (clampedX, clampedY) = ClampAndApplyPosition(_viewModel.GetSavedWindowPosition());
        _viewModel.SaveWindowPosition(clampedX, clampedY);
        SnapActiveTabPill();
        _pinningHelper?.ReassertNow();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isUserHidden || !IsLoaded)
            {
                return;
            }

            var (clampedX, clampedY) = ClampAndApplyPosition(_viewModel.GetSavedWindowPosition());
            _viewModel.SaveWindowPosition(clampedX, clampedY);
            _pinningHelper?.ReassertNow();
        });
    }

    private void TabTrackGrid_SizeChanged(object sender, SizeChangedEventArgs e) => SnapActiveTabPill();

    private void HeaderDragArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed || _viewModel.IsLocked)
        {
            return;
        }

        _isDragging = true;
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // Mouse button released before DragMove began.
        }
        finally
        {
            _isDragging = false;
            var (clampedX, clampedY) = ClampAndApplyPosition((Left, Top));
            _viewModel.SaveWindowPosition(clampedX, clampedY);
            _pinningHelper?.ReassertNow();
        }
    }

    private void HideButton_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ToastMessage))
        {
            _toastTimer.Stop();
            if (_viewModel.HasToast && !_viewModel.ToastIsError)
            {
                _toastTimer.Start();
            }

            return;
        }

        if (e.PropertyName == nameof(MainViewModel.SelectedApp))
        {
            AnimateTabTransition();
            return;
        }

        if (e.PropertyName == nameof(MainViewModel.IsCompactMode))
        {
            AnimateCompactModeTransition();
        }
    }

    private void AnimateCompactModeTransition()
    {
        var fadeAnim = new DoubleAnimation(0.35, 1.0, TabAnimDuration)
        {
            EasingFunction = EaseOut
        };
        ContentAreaHost.BeginAnimation(OpacityProperty, fadeAnim);

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_isUserHidden || !IsLoaded)
            {
                return;
            }

            var (clampedX, clampedY) = ClampAndApplyPosition((Left, Top));
            _viewModel.SaveWindowPosition(clampedX, clampedY);
            SnapActiveTabPill();
            _pinningHelper?.ReassertNow();
        });
    }

    private void SnapActiveTabPill()
    {
        if (TabTrackGrid.ActualWidth <= 0)
        {
            return;
        }

        var targetX = GetTabIndex(_viewModel.SelectedApp) * (TabTrackGrid.ActualWidth / 3.0);
        ActiveTabPillTransform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
        ActiveTabPillTransform.X = targetX;
    }

    private void AnimateTabTransition()
    {
        var newIndex = GetTabIndex(_viewModel.SelectedApp);
        var direction = newIndex >= _lastTabIndex ? 1.0 : -1.0;
        _lastTabIndex = newIndex;

        if (TabTrackGrid.ActualWidth > 0)
        {
            var targetX = newIndex * (TabTrackGrid.ActualWidth / 3.0);
            var pillAnim = new DoubleAnimation(targetX, TabAnimDuration)
            {
                EasingFunction = EaseOut
            };
            ActiveTabPillTransform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, pillAnim);
        }

        var fadeAnim = new DoubleAnimation(0.25, 1.0, TabAnimDuration)
        {
            EasingFunction = EaseOut
        };
        var slideAnim = new DoubleAnimation(direction * 12.0, 0.0, TabAnimDuration)
        {
            EasingFunction = EaseOut
        };

        TabContentHost.BeginAnimation(OpacityProperty, fadeAnim);
        TabContentTransform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, slideAnim);
    }

    private void PulseHighlight()
    {
        var anim = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(560)
        };
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.85, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(160)), EaseOut));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(520)), EaseOut));

        RevealPulseBorder.BeginAnimation(OpacityProperty, anim);
    }

    private static int GetTabIndex(AppKind app) => app switch
    {
        AppKind.Classic => 0,
        AppKind.CodexApp => 1,
        AppKind.Antigravity => 2,
        _ => 0
    };

    private async void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_viewModel.IsConfirmOpen)
            {
                _viewModel.CancelConfirm();
                e.Handled = true;
            }
            else if (_viewModel.IsEditOpen)
            {
                _viewModel.CancelEdit();
                e.Handled = true;
            }
            else if (_viewModel.IsConversationsOpen)
            {
                _viewModel.CloseConversations();
                e.Handled = true;
            }
            else if (_viewModel.IsAddFormOpen)
            {
                _viewModel.CloseAddForm();
                e.Handled = true;
            }
            else if (_viewModel.Accounts.Any(c => c.IsMenuOpen))
            {
                _viewModel.CloseAllMenus();
                e.Handled = true;
            }
            else if (_isQuickPeek)
            {
                ExitQuickPeek();
                e.Handled = true;
            }

            return;
        }

        if (e.Key == Key.Enter)
        {
            if (_viewModel.IsConfirmOpen)
            {
                e.Handled = true;
                await _viewModel.ConfirmAcceptAsync();
            }
            else if (_viewModel.IsEditOpen)
            {
                _viewModel.SaveEdit();
                e.Handled = true;
            }
            else if (_viewModel.IsAddFormOpen)
            {
                _viewModel.SubmitAddAccount();
                e.Handled = true;
            }
        }
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        if (!_isDragging && IsLoaded && !_isUserHidden)
        {
            _pinningHelper?.ReassertNow();
        }
    }

    private (double Width, double Height) GetCurrentSizeDip()
    {
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : 420;
        return (width, height);
    }

    private (double X, double Y) ClampAndApplyPosition((double X, double Y) desired)
    {
        var (width, height) = GetCurrentSizeDip();
        var workAreas = WindowPositionHelper.GetDipWorkAreas(this);
        var (clampedX, clampedY) = WindowPositionHelper.ClampToNearestWorkArea(
            desired.X,
            desired.Y,
            width,
            height,
            workAreas);

        if (double.IsNaN(Left) || Math.Abs(Left - clampedX) > 0.01)
        {
            Left = clampedX;
        }

        if (double.IsNaN(Top) || Math.Abs(Top - clampedY) > 0.01)
        {
            Top = clampedY;
        }

        return (clampedX, clampedY);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        _pollTimer.Stop();
        _toastTimer.Stop();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.SwitchStartedForQuickPeek -= OnSwitchStartedForQuickPeek;
        _viewModel.BackupImported -= OnBackupImported;
        Deactivated -= OnWindowDeactivated;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        if (_hotkeySource is not null)
        {
            if (_hotkeyRegistered)
            {
                UnregisterHotKey(_hotkeySource.Handle, HotkeyId);
                _hotkeyRegistered = false;
            }

            _hotkeySource.RemoveHook(HotkeyWndProc);
            _hotkeySource = null;
        }

        _pinningHelper?.Dispose();
        _pinningHelper = null;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
