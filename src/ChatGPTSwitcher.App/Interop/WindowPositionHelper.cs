using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace ChatGPTSwitcher.App.Interop;

/// <summary>
/// Screen work area rectangle in WPF device-independent pixels.
/// </summary>
public readonly record struct ScreenWorkArea(
    double Left,
    double Top,
    double Right,
    double Bottom,
    bool IsPrimary = false)
{
    public double Width => Math.Max(0, Right - Left);
    public double Height => Math.Max(0, Bottom - Top);
}

/// <summary>
/// Converts physical monitor work areas to DIPs and clamps/resets widget window coordinates.
/// </summary>
public static class WindowPositionHelper
{
    public const double DefaultMarginDip = 16.0;

    public static (double X, double Y) ClampToNearestWorkArea(
        double x,
        double y,
        double windowWidth,
        double windowHeight,
        IReadOnlyList<ScreenWorkArea> workAreas)
    {
        if (double.IsNaN(x) || double.IsInfinity(x))
        {
            x = 100;
        }

        if (double.IsNaN(y) || double.IsInfinity(y))
        {
            y = 100;
        }

        if (workAreas.Count == 0)
        {
            return (Math.Max(0, x), Math.Max(0, y));
        }

        var centerX = x + windowWidth / 2.0;
        var centerY = y + windowHeight / 2.0;

        var target = workAreas
            .OrderBy(area => DistanceSquaredToRect(centerX, centerY, area))
            .First();

        return ClampToArea(x, y, windowWidth, windowHeight, target);
    }

    public static (double X, double Y) GetTopRightPosition(
        double windowWidth,
        double windowHeight,
        IReadOnlyList<ScreenWorkArea> workAreas,
        double margin = DefaultMarginDip)
    {
        if (workAreas.Count == 0)
        {
            return (Math.Max(0, margin), Math.Max(0, margin));
        }

        var primary = workAreas.FirstOrDefault(a => a.IsPrimary);
        if (primary.Width <= 0 || primary.Height <= 0)
        {
            primary = workAreas[0];
        }

        var desiredX = primary.Right - windowWidth - margin;
        var desiredY = primary.Top + margin;
        return ClampToArea(desiredX, desiredY, windowWidth, windowHeight, primary);
    }

    public static ScreenWorkArea PhysicalRectToDip(
        int left,
        int top,
        int right,
        int bottom,
        double dpiScaleX,
        double dpiScaleY,
        bool isPrimary = false)
    {
        var scaleX = dpiScaleX > 0 ? dpiScaleX : 1.0;
        var scaleY = dpiScaleY > 0 ? dpiScaleY : 1.0;
        return new ScreenWorkArea(
            left / scaleX,
            top / scaleY,
            right / scaleX,
            bottom / scaleY,
            isPrimary);
    }

    public static IReadOnlyList<ScreenWorkArea> GetDipWorkAreas(Window window)
    {
        var (scaleX, scaleY) = GetWindowDpiScale(window);

        var areas = new List<ScreenWorkArea>();
        foreach (var screen in Forms.Screen.AllScreens)
        {
            var wa = screen.WorkingArea;
            areas.Add(PhysicalRectToDip(wa.Left, wa.Top, wa.Right, wa.Bottom, scaleX, scaleY, screen.Primary));
        }

        if (areas.Count == 0)
        {
            var fallback = SystemParameters.WorkArea;
            areas.Add(new ScreenWorkArea(fallback.Left, fallback.Top, fallback.Right, fallback.Bottom, IsPrimary: true));
        }

        return areas;
    }

    private static (double X, double Y) GetWindowDpiScale(Window window)
    {
        var source = PresentationSource.FromVisual(window);
        if (source?.CompositionTarget is not null)
        {
            var toDevice = source.CompositionTarget.TransformToDevice;
            if (toDevice.M11 > 0 && toDevice.M22 > 0)
            {
                return (toDevice.M11, toDevice.M22);
            }
        }

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            var dpi = GetDpiForWindow(hwnd);
            if (dpi > 0)
            {
                var scale = dpi / 96.0;
                return (scale, scale);
            }
        }

        var visualDpi = VisualTreeHelper.GetDpi(window);
        return (
            visualDpi.DpiScaleX > 0 ? visualDpi.DpiScaleX : 1.0,
            visualDpi.DpiScaleY > 0 ? visualDpi.DpiScaleY : 1.0);
    }

    private static (double X, double Y) ClampToArea(
        double x,
        double y,
        double windowWidth,
        double windowHeight,
        ScreenWorkArea area)
    {
        var maxX = Math.Max(area.Left, area.Right - windowWidth);
        var maxY = Math.Max(area.Top, area.Bottom - windowHeight);

        var clampedX = Math.Clamp(x, area.Left, maxX);
        var clampedY = Math.Clamp(y, area.Top, maxY);
        return (clampedX, clampedY);
    }

    private static double DistanceSquaredToRect(double px, double py, ScreenWorkArea rect)
    {
        var dx = px < rect.Left ? rect.Left - px : px > rect.Right ? px - rect.Right : 0;
        var dy = py < rect.Top ? rect.Top - py : py > rect.Bottom ? py - rect.Bottom : 0;
        return dx * dx + dy * dy;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
