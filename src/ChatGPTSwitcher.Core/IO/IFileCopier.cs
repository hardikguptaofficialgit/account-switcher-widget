namespace ChatGPTSwitcher.Core.IO;

/// <summary>
/// Abstraction for file/directory copying to support test fault injection.
/// </summary>
public interface IFileCopier
{
    void CopyFile(string sourceFilePath, string destinationFilePath);
}

/// <summary>
/// Default filesystem implementation of <see cref="IFileCopier"/>.
/// </summary>
public sealed class DefaultFileCopier : IFileCopier
{
    public void CopyFile(string sourceFilePath, string destinationFilePath)
    {
        var destDir = Path.GetDirectoryName(destinationFilePath);
        if (!string.IsNullOrEmpty(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        // Open with ReadWrite|Delete sharing so active Chromium/Electron non-exclusive files can still be read.
        using var sourceStream = new FileStream(
            sourceFilePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        using var destStream = new FileStream(
            destinationFilePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None);

        sourceStream.CopyTo(destStream);
        File.SetLastWriteTimeUtc(destinationFilePath, File.GetLastWriteTimeUtc(sourceFilePath));
    }
}

/// <summary>
/// Shared recursive directory and file-set copy helper with optional locked-file skipping and directory exclusions.
/// </summary>
public static class DirectoryCopyHelper
{
    public static IReadOnlyList<string> CopyDirectory(
        string sourceDir,
        string destinationDir,
        IFileCopier fileCopier,
        bool skipLockedFiles,
        IReadOnlySet<string>? excludedDirectoryNames = null)
    {
        var skippedFiles = new List<string>();
        CopyDirectoryInternal(sourceDir, destinationDir, fileCopier, skipLockedFiles, excludedDirectoryNames, skippedFiles);
        return skippedFiles;
    }

    public static bool TryCopyFile(
        string sourceFilePath,
        string destinationFilePath,
        IFileCopier fileCopier,
        bool skipLockedFiles,
        ICollection<string> skippedFiles)
    {
        try
        {
            fileCopier.CopyFile(sourceFilePath, destinationFilePath);
            return true;
        }
        catch (Exception ex) when (skipLockedFiles && (ex is IOException || ex is UnauthorizedAccessException))
        {
            skippedFiles.Add(sourceFilePath);
            CleanupPartialFile(destinationFilePath);
            return false;
        }
    }

    private static void CopyDirectoryInternal(
        string sourceDir,
        string destinationDir,
        IFileCopier fileCopier,
        bool skipLockedFiles,
        IReadOnlySet<string>? excludedDirectoryNames,
        List<string> skippedFiles)
    {
        Directory.CreateDirectory(destinationDir);

        foreach (var filePath in Directory.EnumerateFiles(sourceDir))
        {
            var fileName = Path.GetFileName(filePath);
            var destFilePath = Path.Combine(destinationDir, fileName);
            TryCopyFile(filePath, destFilePath, fileCopier, skipLockedFiles, skippedFiles);
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            var dirName = Path.GetFileName(subDir);
            if (excludedDirectoryNames is not null && excludedDirectoryNames.Contains(dirName))
            {
                continue;
            }

            var destSubDir = Path.Combine(destinationDir, dirName);
            CopyDirectoryInternal(subDir, destSubDir, fileCopier, skipLockedFiles, excludedDirectoryNames, skippedFiles);
        }
    }

    private static void CleanupPartialFile(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup of partial destination file.
        }
    }
}
