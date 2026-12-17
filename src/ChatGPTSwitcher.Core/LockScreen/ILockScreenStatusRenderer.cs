namespace ChatGPTSwitcher.Core.LockScreen;

/// <summary>
/// Renders a <see cref="LockScreenStatusSnapshot"/> into a PNG image file.
/// </summary>
public interface ILockScreenStatusRenderer
{
    void RenderToFile(
        LockScreenStatusSnapshot snapshot,
        string outputPath,
        int width = 1920,
        int height = 1200);
}
