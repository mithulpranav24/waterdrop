namespace WaterDrop.Core.Transfer;

/// <summary>
/// Builds a normalized <see cref="TransferBatch"/> from local file and directory paths.
/// </summary>
public static class TransferManifestBuilder
{
    /// <summary>
    /// Enumerates files and directories recursively while preserving relative paths and empty folders.
    /// </summary>
    public static TransferBatch BuildFromPaths(IEnumerable<string> inputPaths)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);

        List<TransferManifestDirectory> directories = [];
        List<TransferManifestFile> files = [];
        List<string> previewNames = [];
        HashSet<string> seenSourcePaths = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> seenRelativeDirs = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> seenRelativeFiles = new(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;

        foreach (string rawPath in inputPaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string fullPath = Path.GetFullPath(rawPath);
            if (!seenSourcePaths.Add(fullPath))
            {
                continue;
            }

            if (File.Exists(fullPath))
            {
                FileInfo fileInfo = new(fullPath);
                string relative = EnsureUniqueRelativeName(fileInfo.Name, seenRelativeFiles);
                previewNames.Add(relative);
                files.Add(new TransferManifestFile(
                    fullPath,
                    relative,
                    fileInfo.Length,
                    fileInfo.LastWriteTimeUtc));
                totalBytes += fileInfo.Length;
            }
            else if (Directory.Exists(fullPath))
            {
                DirectoryInfo rootDir = new(fullPath);
                string rootRelative = EnsureUniqueRelativeName(rootDir.Name, seenRelativeDirs);
                previewNames.Add(rootRelative);
                directories.Add(new TransferManifestDirectory(rootRelative));

                CollectDirectoryRecursive(
                    rootDir,
                    rootRelative,
                    directories,
                    files,
                    seenRelativeDirs,
                    seenRelativeFiles,
                    ref totalBytes);
            }
            else
            {
                throw new FileNotFoundException($"Selected path does not exist: '{rawPath}'.", rawPath);
            }
        }

        if (files.Count == 0 && directories.Count == 0)
        {
            throw new ArgumentException("At least one existing file or directory is required.", nameof(inputPaths));
        }

        return new TransferBatch(directories, files, previewNames, totalBytes);
    }

    private static void CollectDirectoryRecursive(
        DirectoryInfo currentDir,
        string currentRelative,
        List<TransferManifestDirectory> directories,
        List<TransferManifestFile> files,
        HashSet<string> seenRelativeDirs,
        HashSet<string> seenRelativeFiles,
        ref long totalBytes)
    {
        foreach (DirectoryInfo subDir in currentDir.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        {
            // Skip reparse points/junctions to prevent symlink cycles.
            if (subDir.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            string subRelative = TransferPathValidator.NormalizeRelativePath($"{currentRelative}/{subDir.Name}");
            if (seenRelativeDirs.Add(subRelative))
            {
                directories.Add(new TransferManifestDirectory(subRelative));
            }

            CollectDirectoryRecursive(
                subDir,
                subRelative,
                directories,
                files,
                seenRelativeDirs,
                seenRelativeFiles,
                ref totalBytes);
        }

        foreach (FileInfo file in currentDir.EnumerateFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            string fileRelative = TransferPathValidator.NormalizeRelativePath($"{currentRelative}/{file.Name}");
            if (seenRelativeFiles.Add(fileRelative))
            {
                files.Add(new TransferManifestFile(
                    file.FullName,
                    fileRelative,
                    file.Length,
                    file.LastWriteTimeUtc));
                totalBytes += file.Length;
            }
        }
    }

    private static string EnsureUniqueRelativeName(string rawName, HashSet<string> seenNames)
    {
        string normalized = TransferPathValidator.NormalizeRelativePath(rawName);
        if (seenNames.Add(normalized))
        {
            return normalized;
        }

        string stem = Path.GetFileNameWithoutExtension(normalized);
        string extension = Path.GetExtension(normalized);
        int counter = 1;

        while (true)
        {
            string candidate = $"{stem} ({counter}){extension}";
            if (seenNames.Add(candidate))
            {
                return candidate;
            }

            counter++;
        }
    }
}
