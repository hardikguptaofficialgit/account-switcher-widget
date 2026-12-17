using System.Diagnostics;
using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.ProcessControl;

/// <summary>
/// Windows process controller using Win32 process enumeration and Shell AppsFolder activation.
/// For production UI use only; never invoke in automated tests.
/// </summary>
public sealed class WindowsProcessController : IProcessController
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    public bool IsRunning(AppDefinition app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return IsAnyRunning(app.ProcessNames);
    }

    public bool IsAnyRunning(IEnumerable<string> processNames)
    {
        ArgumentNullException.ThrowIfNull(processNames);

        foreach (var processName in processNames)
        {
            var processes = Process.GetProcessesByName(processName);
            try
            {
                if (processes.Length > 0)
                {
                    return true;
                }
            }
            finally
            {
                DisposeAll(processes);
            }
        }

        return false;
    }

    public void RequestClose(AppDefinition app)
    {
        ArgumentNullException.ThrowIfNull(app);

        foreach (var processName in app.ProcessNames)
        {
            var processes = Process.GetProcessesByName(processName);
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (!process.HasExited)
                        {
                            process.CloseMainWindow();
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        // Process exited between enumeration and CloseMainWindow.
                    }
                }
            }
            finally
            {
                DisposeAll(processes);
            }
        }
    }

    public bool WaitForExit(AppDefinition app, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (!IsRunning(app))
        {
            return true;
        }

        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            Thread.Sleep(PollInterval);
            if (!IsRunning(app))
            {
                return true;
            }
        }

        return !IsRunning(app);
    }

    /// <summary>
    /// Launches an app via <c>explorer.exe shell:AppsFolder\&lt;AUMID&gt;</c>.
    /// </summary>
    /// <remarks>
    /// Limitation for side-by-side MSIX/Store launches: when <paramref name="environmentVariables"/>
    /// is supplied (e.g. CODEX_ELECTRON_USER_DATA_PATH and CODEX_HOME), they are populated on
    /// <see cref="ProcessStartInfo.Environment"/> with <c>UseShellExecute = false</c>. However,
    /// <c>explorer.exe shell:AppsFolder\...</c> delegates activation over RPC to the already-running
    /// Explorer shell, so Windows packaged-app activation may not propagate custom environment variables
    /// to the activated MSIX process without resolving and launching the package executable directly.
    /// </remarks>
    public void Launch(AppDefinition app, IReadOnlyDictionary<string, string>? environmentVariables = null)
    {
        ArgumentNullException.ThrowIfNull(app);

        var hasEnvVars = environmentVariables is { Count: > 0 };
        var startInfo = !string.IsNullOrWhiteSpace(app.LaunchExePath)
            ? new ProcessStartInfo
            {
                FileName = app.LaunchExePath,
                UseShellExecute = !hasEnvVars
            }
            : new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"shell:AppsFolder\\{app.Aumid}",
                UseShellExecute = !hasEnvVars
            };

        if (hasEnvVars)
        {
            foreach (var kvp in environmentVariables!)
            {
                startInfo.Environment[kvp.Key] = kvp.Value;
            }
        }

        using var started = Process.Start(startInfo);
    }

    /// <summary>
    /// Launches an app's optional secondary Start Menu shortcut (e.g. Antigravity IDE) if configured and present.
    /// </summary>
    public bool LaunchOptionalShortcut(AppDefinition app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (string.IsNullOrWhiteSpace(app.OptionalLaunchShortcutPath) || !File.Exists(app.OptionalLaunchShortcutPath))
        {
            return false;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = app.OptionalLaunchShortcutPath,
            UseShellExecute = true
        };

        using var started = Process.Start(startInfo);
        return true;
    }

    private static void DisposeAll(Process[] processes)
    {
        foreach (var process in processes)
        {
            process.Dispose();
        }
    }
}
