using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace ChatGPTSwitcher.App.Services;

public interface IAutoStartService
{
    bool IsEnabled();
    void SetEnabled(bool enabled);
}

public interface IFolderOpener
{
    void OpenFolder(string path);
}

public interface IUrlOpener
{
    void OpenUrl(string url);
}

public interface IClipboardService
{
    void SetText(string text);
}

public interface IFileDialogService
{
    string? PickExportBackupPath(string suggestedFileName);
    string? PickImportBackupPath();
    string? PickChatGptExportFilePath();
}

/// <summary>
/// Manages HKCU Run registration for "AccountSwitcher".
/// </summary>
public sealed class WindowsAutoStartService : IAutoStartService
{
    public const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "AccountSwitcher";

    public bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
        var value = key?.GetValue(ValueName) as string;
        return !string.IsNullOrWhiteSpace(value);
    }

    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunRegistryPath, writable: true)
            ?? throw new InvalidOperationException("Failed to open HKCU Run registry key.");

        if (enabled)
        {
            var exePath = Environment.ProcessPath
                ?? throw new InvalidOperationException("Cannot determine current executable path.");
            key.SetValue(ValueName, $"\"{exePath}\"", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}

/// <summary>
/// Opens a folder in Windows Explorer.
/// </summary>
public sealed class WindowsFolderOpener : IFolderOpener
{
    public void OpenFolder(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Directory.CreateDirectory(path);

        using var _ = Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{path}\"",
            UseShellExecute = true
        });
    }
}

/// <summary>
/// Opens an HTTPS URL in the user's default browser.
/// </summary>
public sealed class WindowsUrlOpener : IUrlOpener
{
    public void OpenUrl(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        using var _ = Process.Start(new ProcessStartInfo
        {
            FileName = url,
            UseShellExecute = true
        });
    }
}

/// <summary>
/// Copies text to the Windows clipboard via WPF Clipboard.
/// </summary>
public sealed class WpfClipboardService : IClipboardService
{
    public void SetText(string text)
    {
        System.Windows.Clipboard.SetText(text ?? string.Empty);
    }
}

/// <summary>
/// Opens standard Windows file dialogs for .acsw encrypted backup and ChatGPT export import.
/// </summary>
public sealed class WindowsFileDialogService : IFileDialogService
{
    private const string BackupFilter = "Account Switcher Backup (*.acsw)|*.acsw";
    private const string ChatGptExportFilter = "ChatGPT Export (*.zip;*.json)|*.zip;*.json|ZIP Archive (*.zip)|*.zip|JSON File (*.json)|*.json";

    public string? PickExportBackupPath(string suggestedFileName)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export encrypted backup",
            Filter = BackupFilter,
            DefaultExt = ".acsw",
            AddExtension = true,
            FileName = suggestedFileName,
            OverwritePrompt = true
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickImportBackupPath()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import encrypted backup",
            Filter = BackupFilter,
            DefaultExt = ".acsw",
            CheckFileExists = true,
            Multiselect = false
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickChatGptExportFilePath()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import ChatGPT Export (.zip or conversations.json)",
            Filter = ChatGptExportFilter,
            CheckFileExists = true,
            Multiselect = false
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
