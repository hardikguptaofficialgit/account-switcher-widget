using ChatGPTSwitcher.Core.Credentials;
using ChatGPTSwitcher.Core.IO;
using ChatGPTSwitcher.Core.Models;
using ChatGPTSwitcher.Core.ProcessControl;

namespace ChatGPTSwitcher.Core.Tests.TestDoubles;

internal sealed class FakeProcessController : IProcessController
{
    public bool Running { get; set; }
    public bool ExitOnRequestClose { get; set; } = true;
    public HashSet<string> RunningProcessNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<AppKind> RequestCloseCalls { get; } = [];
    public List<(AppKind App, TimeSpan Timeout)> WaitForExitCalls { get; } = [];
    public List<(AppKind App, IReadOnlyDictionary<string, string>? Env)> LaunchCalls { get; } = [];

    public bool IsRunning(AppDefinition app) =>
        Running || IsAnyRunning(app.ProcessNames);

    public bool IsAnyRunning(IEnumerable<string> processNames) =>
        processNames.Any(name => RunningProcessNames.Contains(name));

    public void RequestClose(AppDefinition app)
    {
        RequestCloseCalls.Add(app.Kind);
        if (ExitOnRequestClose)
        {
            Running = false;
            foreach (var name in app.ProcessNames)
            {
                RunningProcessNames.Remove(name);
            }
        }
    }

    public bool WaitForExit(AppDefinition app, TimeSpan timeout)
    {
        WaitForExitCalls.Add((app.Kind, timeout));
        return !IsRunning(app);
    }

    public void Launch(AppDefinition app, IReadOnlyDictionary<string, string>? environmentVariables = null)
    {
        var envCopy = environmentVariables is null
            ? null
            : new Dictionary<string, string>(environmentVariables, StringComparer.Ordinal);
        LaunchCalls.Add((app.Kind, envCopy));
        Running = true;
    }
}

internal sealed class FakeCredentialStore : ICredentialStore
{
    private readonly Dictionary<string, CredentialRecord> _entries = new(StringComparer.OrdinalIgnoreCase);

    public bool ThrowOnWrite { get; set; }
    public List<(string Action, string Target)> Operations { get; } = [];

    public CredentialRecord? Read(string target)
    {
        Operations.Add(("Read", target));
        return _entries.TryGetValue(target, out var record)
            ? new CredentialRecord([.. record.Blob], record.UserName)
            : null;
    }

    public void Write(string target, byte[] blob, string? userName = null)
    {
        Operations.Add(("Write", target));
        if (ThrowOnWrite)
        {
            throw new InvalidOperationException($"Simulated credential write failure for '{target}'.");
        }

        _entries[target] = new CredentialRecord([.. blob], userName);
    }

    public void Delete(string target)
    {
        Operations.Add(("Delete", target));
        _entries.Remove(target);
    }
}

internal sealed class FailingFileCopier : IFileCopier
{
    private readonly DefaultFileCopier _inner = new();
    private readonly Func<string, string, int, bool> _shouldFail;
    private int _copyCount;

    public FailingFileCopier(Func<string, string, int, bool> shouldFail)
    {
        _shouldFail = shouldFail;
    }

    public void CopyFile(string sourceFilePath, string destinationFilePath)
    {
        _copyCount++;
        if (_shouldFail(sourceFilePath, destinationFilePath, _copyCount))
        {
            throw new IOException($"Simulated mid-copy failure on '{sourceFilePath}'.");
        }

        _inner.CopyFile(sourceFilePath, destinationFilePath);
    }
}

internal sealed class TempTestSandbox : IDisposable
{
    public string RootDir { get; }
    public string ConfigRootDir { get; }
    public string ProfilesRootDir { get; }
    public string ClassicUserDataDir { get; }
    public string CodexUserDataDir { get; }
    public string CodexHomeDir { get; }
    public string AntigravityAppDir { get; }
    public string AntigravityIdeDir { get; }
    public string GeminiDir { get; }
    public string AntigravityExePath { get; }
    public string AntigravityIdeShortcutPath { get; }
    public FakeCredentialStore CredentialStore { get; } = new();
    public IReadOnlyDictionary<AppKind, AppDefinition> AppDefinitions { get; }

    public TempTestSandbox()
    {
        RootDir = Path.Combine(Path.GetTempPath(), "ChatGPTSwitcher.Tests", Guid.NewGuid().ToString("N"));
        ConfigRootDir = Path.Combine(RootDir, "config");
        ProfilesRootDir = Path.Combine(RootDir, "profiles");
        ClassicUserDataDir = Path.Combine(RootDir, "live", "classic-userdata");
        CodexUserDataDir = Path.Combine(RootDir, "live", "codex-userdata");
        CodexHomeDir = Path.Combine(RootDir, "live", "codex-home");
        AntigravityAppDir = Path.Combine(RootDir, "live", "antigravity-app");
        AntigravityIdeDir = Path.Combine(RootDir, "live", "antigravity-ide");
        GeminiDir = Path.Combine(RootDir, "live", "gemini");
        AntigravityExePath = Path.Combine(RootDir, "bin", "Antigravity.exe");
        AntigravityIdeShortcutPath = Path.Combine(RootDir, "bin", "Antigravity IDE.lnk");

        Directory.CreateDirectory(ConfigRootDir);
        Directory.CreateDirectory(ProfilesRootDir);
        Directory.CreateDirectory(ClassicUserDataDir);
        Directory.CreateDirectory(CodexUserDataDir);
        Directory.CreateDirectory(CodexHomeDir);
        Directory.CreateDirectory(AntigravityAppDir);
        Directory.CreateDirectory(AntigravityIdeDir);
        Directory.CreateDirectory(GeminiDir);

        AppDefinitions = Core.Models.AppDefinitions.Create(
            ClassicUserDataDir,
            CodexUserDataDir,
            CodexHomeDir,
            AntigravityAppDir,
            AntigravityIdeDir,
            GeminiDir,
            AntigravityExePath,
            AntigravityIdeShortcutPath);
    }

    public static void WriteFile(string directory, string relativePath, string content)
    {
        var fullPath = Path.Combine(directory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
    }

    public static string ReadFile(string directory, string relativePath)
    {
        return File.ReadAllText(Path.Combine(directory, relativePath));
    }

    public void Dispose()
    {
        if (Directory.Exists(RootDir))
        {
            try
            {
                Directory.Delete(RootDir, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }
}
