using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.ProcessControl;

/// <summary>
/// Controls checking, closing, waiting, and launching target desktop applications.
/// </summary>
public interface IProcessController
{
    bool IsRunning(AppDefinition app);
    bool IsAnyRunning(IEnumerable<string> processNames);
    void RequestClose(AppDefinition app);
    bool WaitForExit(AppDefinition app, TimeSpan timeout);
    void Launch(AppDefinition app, IReadOnlyDictionary<string, string>? environmentVariables = null);
}
