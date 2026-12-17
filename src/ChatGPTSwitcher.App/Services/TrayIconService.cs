using System.Drawing;
using Forms = System.Windows.Forms;

namespace ChatGPTSwitcher.App.Services;

/// <summary>
/// Manages the Windows system tray icon and context menu.
/// </summary>
internal sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ToolStripMenuItem _showHideItem;
    private readonly Forms.ToolStripMenuItem _compactModeItem;
    private readonly Forms.ToolStripMenuItem _lockUnlockItem;
    private readonly Forms.ToolStripMenuItem _autoStartItem;
    private readonly Forms.ToolStripMenuItem _lockScreenWallpaperItem;
    private readonly Icon? _ownedIcon;
    private bool _shownHotkeyBalloon;
    private bool _disposed;

    public event Action? RevealRequested;
    public event Action? ShowHideRequested;
    public event Action? CompactToggleRequested;
    public event Action? ResetPositionRequested;
    public event Action? LockToggleRequested;
    public event Action? AutoStartToggleRequested;
    public event Action? LockScreenWallpaperToggleRequested;
    public event Action? OpenProfilesFolderRequested;
    public event Action? ExportBackupRequested;
    public event Action? ImportBackupRequested;
    public event Action? QuitRequested;

    public TrayIconService()
    {
        _ownedIcon = LoadEmbeddedIcon();

        var menu = new Forms.ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(),
            ShowImageMargin = false,
            ForeColor = Color.FromArgb(243, 244, 246),
            BackColor = Color.FromArgb(30, 32, 40)
        };

        _showHideItem = new Forms.ToolStripMenuItem("Hide");
        _showHideItem.Click += (_, _) => ShowHideRequested?.Invoke();

        _compactModeItem = new Forms.ToolStripMenuItem("Compact mode");
        _compactModeItem.Click += (_, _) => CompactToggleRequested?.Invoke();

        var resetPositionItem = new Forms.ToolStripMenuItem("Reset position");
        resetPositionItem.Click += (_, _) => ResetPositionRequested?.Invoke();

        _lockUnlockItem = new Forms.ToolStripMenuItem("Lock position");
        _lockUnlockItem.Click += (_, _) => LockToggleRequested?.Invoke();

        _autoStartItem = new Forms.ToolStripMenuItem("Start with Windows");
        _autoStartItem.Click += (_, _) => AutoStartToggleRequested?.Invoke();

        _lockScreenWallpaperItem = new Forms.ToolStripMenuItem("Lock screen status wallpaper");
        _lockScreenWallpaperItem.Click += (_, _) => LockScreenWallpaperToggleRequested?.Invoke();

        var openFolderItem = new Forms.ToolStripMenuItem("Open profiles folder");
        openFolderItem.Click += (_, _) => OpenProfilesFolderRequested?.Invoke();

        var exportBackupItem = new Forms.ToolStripMenuItem("Export backup");
        exportBackupItem.Click += (_, _) => ExportBackupRequested?.Invoke();

        var importBackupItem = new Forms.ToolStripMenuItem("Import backup");
        importBackupItem.Click += (_, _) => ImportBackupRequested?.Invoke();

        var quitItem = new Forms.ToolStripMenuItem("Quit");
        quitItem.Click += (_, _) => QuitRequested?.Invoke();

        menu.Items.Add(_showHideItem);
        menu.Items.Add(_compactModeItem);
        menu.Items.Add(resetPositionItem);
        menu.Items.Add(_lockUnlockItem);
        menu.Items.Add(_autoStartItem);
        menu.Items.Add(_lockScreenWallpaperItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(openFolderItem);
        menu.Items.Add(exportBackupItem);
        menu.Items.Add(importBackupItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(quitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Text = "Account Switcher",
            Icon = _ownedIcon ?? SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                RevealRequested?.Invoke();
            }
        };
    }

    public void UpdateState(
        bool isWindowVisible,
        bool isLocked,
        bool isAutoStart,
        bool isCompactMode,
        bool isLockScreenWallpaperEnabled = false)
    {
        if (_disposed)
        {
            return;
        }

        _showHideItem.Text = isWindowVisible ? "Hide" : "Show";
        _compactModeItem.Checked = isCompactMode;
        _lockUnlockItem.Text = isLocked ? "Unlock position" : "Lock position";
        _lockUnlockItem.Checked = isLocked;
        _autoStartItem.Checked = isAutoStart;
        _lockScreenWallpaperItem.Checked = isLockScreenWallpaperEnabled;
    }

    public void ShowBalloonOnce(string message)
    {
        if (_disposed || _shownHotkeyBalloon)
        {
            return;
        }

        _shownHotkeyBalloon = true;
        _notifyIcon.ShowBalloonTip(3500, "Account Switcher", message, Forms.ToolTipIcon.Info);
    }

    private static Icon? LoadEmbeddedIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/AccountSwitcher.ico", UriKind.Absolute));
            if (streamInfo?.Stream is null)
            {
                return null;
            }

            using var stream = streamInfo.Stream;
            return new Icon(stream);
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Dispose();
        _ownedIcon?.Dispose();
    }

    private sealed class DarkMenuRenderer : Forms.ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColorTable())
        {
        }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled
                ? Color.FromArgb(243, 244, 246)
                : Color.FromArgb(156, 163, 175);
            base.OnRenderItemText(e);
        }
    }

    private sealed class DarkColorTable : Forms.ProfessionalColorTable
    {
        private static readonly Color Bg = Color.FromArgb(30, 32, 40);
        private static readonly Color Hover = Color.FromArgb(46, 50, 64);
        private static readonly Color Border = Color.FromArgb(48, 255, 255, 255);

        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => Hover;
        public override Color MenuStripGradientBegin => Bg;
        public override Color MenuStripGradientEnd => Bg;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color ToolStripDropDownBackground => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color SeparatorDark => Color.FromArgb(40, 255, 255, 255);
        public override Color SeparatorLight => Color.Transparent;
        public override Color CheckBackground => Color.FromArgb(70, 91, 124, 250);
        public override Color CheckSelectedBackground => Color.FromArgb(100, 91, 124, 250);
    }
}
