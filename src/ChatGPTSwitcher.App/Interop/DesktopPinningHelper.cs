using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ChatGPTSwitcher.App.Interop;

/// <summary>
/// Pins a WPF window directly above the Windows desktop host (Progman or WorkerW hosting SHELLDLL_DefView)
/// and below all normal application windows, surviving Win+D / Show Desktop events without flicker.
/// </summary>
internal sealed class DesktopPinningHelper : IDisposable
{
    private static readonly IntPtr HwndTop = IntPtr.Zero;
    private static readonly IntPtr HwndBottom = new(1);
    private static readonly IntPtr HwndNoTopmost = new(-2);

    private const int GwlExStyle = -20;
    private const long WsExTopmost = 0x00000008L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExAppWindow = 0x00040000L;

    private const uint GwHwndPrev = 3;

    private const int WmSize = 0x0005;
    private const int WmWindowPosChanging = 0x0046;
    private const int WmSysCommand = 0x0112;
    private const int SizeMinimized = 1;
    private const int ScMinimize = 0xF020;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const int SwShowNoActivate = 4;

    private const uint EventSystemForeground = 0x0003;
    private const uint EventSystemMinimizeStart = 0x0016;
    private const uint EventSystemMinimizeEnd = 0x0017;
    private const uint WinEventOutOfContext = 0x0000;

    private readonly Window _window;
    private readonly Func<bool> _isUserHidden;
    private readonly IntPtr _hwnd;
    private readonly HwndSource _hwndSource;
    private readonly WinEventDelegate _winEventCallback;
    private readonly IntPtr _foregroundHook;
    private readonly IntPtr _minimizeHook;
    private readonly DispatcherTimer _watchdogTimer;
    private int _reassertPending;
    private bool _isSettingZOrder;
    private bool _isQuickPeek;
    private bool _disposed;

    public bool IsQuickPeek
    {
        get => _isQuickPeek;
        set => _isQuickPeek = value;
    }

    public DesktopPinningHelper(Window window, Func<bool> isUserHidden)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _isUserHidden = isUserHidden ?? throw new ArgumentNullException(nameof(isUserHidden));

        _hwnd = new WindowInteropHelper(window).Handle;
        if (_hwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException("Window handle is not initialized.");
        }

        ApplyToolWindowStyle(_hwnd);

        _hwndSource = HwndSource.FromHwnd(_hwnd)
            ?? throw new InvalidOperationException("Failed to acquire HwndSource.");
        _hwndSource.AddHook(WndProc);

        _winEventCallback = OnWinEvent;
        _foregroundHook = SetWinEventHook(
            EventSystemForeground,
            EventSystemForeground,
            IntPtr.Zero,
            _winEventCallback,
            0,
            0,
            WinEventOutOfContext);
        _minimizeHook = SetWinEventHook(
            EventSystemMinimizeStart,
            EventSystemMinimizeEnd,
            IntPtr.Zero,
            _winEventCallback,
            0,
            0,
            WinEventOutOfContext);

        _watchdogTimer = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _watchdogTimer.Tick += (_, _) => ReassertNow();
        _watchdogTimer.Start();
    }

    /// <summary>
    /// Ensures the window is un-minimized and positioned directly above the desktop host,
    /// calling SetWindowPos only when the Z-order is actually wrong.
    /// </summary>
    public void ReassertNow(bool force = false)
    {
        if (_disposed || _hwnd == IntPtr.Zero || _isUserHidden() || _isQuickPeek)
        {
            return;
        }

        if (IsIconic(_hwnd) || _window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
            ShowWindow(_hwnd, SwShowNoActivate);
        }

        if (!IsWindowVisible(_hwnd))
        {
            return;
        }

        var host = FindDesktopHostWindow();
        if (!force && IsZOrderCorrect(_hwnd, host))
        {
            return;
        }

        _isSettingZOrder = true;
        try
        {
            if (IsTopmost(_hwnd))
            {
                SetWindowPos(_hwnd, HwndNoTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }

            var insertAfter = ComputeInsertAfterWindow(_hwnd, host);
            SetWindowPos(_hwnd, insertAfter, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        }
        finally
        {
            _isSettingZOrder = false;
        }
    }

    internal static IntPtr FindDesktopHostWindow()
    {
        var progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero && FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
        {
            return progman;
        }

        var worker = IntPtr.Zero;
        while ((worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
        {
            if (FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
            {
                return worker;
            }
        }

        return progman;
    }

    private static IntPtr ComputeInsertAfterWindow(IntPtr hwnd, IntPtr desktopHost)
    {
        if (desktopHost == IntPtr.Zero)
        {
            return HwndBottom;
        }

        var prev = GetWindow(desktopHost, GwHwndPrev);
        var guard = 0;
        while (prev == hwnd && guard++ < 64)
        {
            prev = GetWindow(prev, GwHwndPrev);
        }

        // If nothing sits above the desktop host, HWND_BOTTOM would go behind it; use HWND_TOP instead.
        return prev != IntPtr.Zero ? prev : HwndTop;
    }

    private static bool IsZOrderCorrect(IntPtr hwnd, IntPtr desktopHost)
    {
        if (IsTopmost(hwnd))
        {
            return false;
        }

        if (desktopHost == IntPtr.Zero)
        {
            return true;
        }

        var cur = GetWindow(desktopHost, GwHwndPrev);
        var steps = 0;
        while (cur != IntPtr.Zero && steps++ < 1000)
        {
            if (cur == hwnd)
            {
                return true;
            }

            if (IsWindowVisible(cur))
            {
                // Another visible window sits between us and the desktop host.
                return false;
            }

            cur = GetWindow(cur, GwHwndPrev);
        }

        // Reached the top without finding hwnd above desktopHost -> hwnd is behind desktopHost.
        return false;
    }

    private static bool IsTopmost(IntPtr hwnd) =>
        (GetWindowLongPtr(hwnd, GwlExStyle).ToInt64() & WsExTopmost) != 0;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmWindowPosChanging when lParam != IntPtr.Zero && !_isUserHidden() && !_isSettingZOrder && !_isQuickPeek:
                var pos = Marshal.PtrToStructure<WindowPos>(lParam);
                if ((pos.flags & SwpNoZOrder) == 0)
                {
                    var insertAfter = ComputeInsertAfterWindow(_hwnd, FindDesktopHostWindow());
                    if (insertAfter != _hwnd)
                    {
                        pos.hwndInsertAfter = insertAfter;
                        Marshal.StructureToPtr(pos, lParam, false);
                    }
                }
                break;

            case WmSysCommand when (wParam.ToInt64() & 0xFFF0) == ScMinimize && !_isUserHidden():
                handled = true;
                ScheduleReassert();
                break;

            case WmSize when wParam.ToInt64() == SizeMinimized && !_isUserHidden():
                ScheduleReassert();
                break;
        }

        return IntPtr.Zero;
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint idEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || _isUserHidden() || _isQuickPeek)
        {
            return;
        }

        if (eventType is EventSystemMinimizeStart or EventSystemMinimizeEnd)
        {
            if (hwnd == _hwnd || IsIconic(_hwnd))
            {
                ScheduleReassert();
            }

            return;
        }

        if (eventType == EventSystemForeground)
        {
            ScheduleReassert();
        }
    }

    private void ScheduleReassert()
    {
        if (_disposed || Interlocked.Exchange(ref _reassertPending, 1) == 1)
        {
            return;
        }

        _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Interlocked.Exchange(ref _reassertPending, 0);
            ReassertNow();
        });
    }

    private static void ApplyToolWindowStyle(IntPtr hwnd)
    {
        var exStyle = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        exStyle |= WsExToolWindow;
        exStyle &= ~(WsExAppWindow | WsExTopmost);
        SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(exStyle));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _watchdogTimer.Stop();
        _hwndSource.RemoveHook(WndProc);

        if (_foregroundHook != IntPtr.Zero)
        {
            UnhookWinEvent(_foregroundHook);
        }

        if (_minimizeHook != IntPtr.Zero)
        {
            UnhookWinEvent(_minimizeHook);
        }
    }

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint idEventThread,
        uint dwmsEventTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)]
    private static extern IntPtr GetWindowLong32(IntPtr hWnd, int nIndex);

    private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : GetWindowLong32(hWnd, nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
    private static extern IntPtr SetWindowLong32(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : SetWindowLong32(hWnd, nIndex, dwNewLong);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);
}
