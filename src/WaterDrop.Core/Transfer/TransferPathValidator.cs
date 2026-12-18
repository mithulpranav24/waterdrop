namespace WaterDrop.Core.Transfer;

/// <summary>
/// Validates and canonicalizes relative wire paths against a destination root to block directory traversal.
/// </summary>
public static class TransferPathValidator
{
    private static readonly HashSet<string> ReservedWindowsDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>
    /// Normalizes a relative path using forward slashes for wire transmission and validates its segments.
    /// </summary>
    public static string NormalizeRelativePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new InvalidDataException("Relative path cannot be empty.");
        }

        if (relativePath.StartsWith('/') ||
            relativePath.StartsWith('\\') ||
            Path.IsPathRooted(relativePath) ||
            (relativePath.Length >= 2 && relativePath[1] == ':'))
        {
            throw new InvalidDataException($"Rooted or drive-qualified path is not allowed: '{relativePath}'.");
        }

        string[] rawSegments = relativePath.Split(['/', '\\'], StringSplitOptions.None);
        if (rawSegments.Length == 0)
        {
            throw new InvalidDataException($"Relative path has no segments: '{relativePath}'.");
        }

        char[] invalidFileNameChars = Path.GetInvalidFileNameChars();
        List<string> validatedSegments = new(rawSegments.Length);

        foreach (string rawSegment in rawSegments)
        {
            if (string.IsNullOrWhiteSpace(rawSegment))
            {
                throw new InvalidDataException($"Path contains an empty segment: '{relativePath}'.");
            }

            if (rawSegment is "." or "..")
            {
                throw new InvalidDataException($"Path traversal segment is not allowed: '{relativePath}'.");
            }

            if (rawSegment.EndsWith(' ') || rawSegment.EndsWith('.'))
            {
                throw new InvalidDataException($"Trailing dot or space in path segment is not allowed: '{rawSegment}'.");
            }

            if (rawSegment.IndexOfAny(invalidFileNameChars) >= 0 || rawSegment.Contains(':', StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Path segment contains invalid characters: '{rawSegment}'.");
            }

            string stem = Path.GetFileNameWithoutExtension(rawSegment);
            if (ReservedWindowsDeviceNames.Contains(rawSegment) || ReservedWindowsDeviceNames.Contains(stem))
            {
                throw new InvalidDataException($"Reserved Windows device name is not allowed: '{rawSegment}'.");
            }

            validatedSegments.Add(rawSegment);
        }

        return string.Join('/', validatedSegments);
    }

    /// <summary>
    /// Resolves a normalized relative path under <paramref name="destinationRoot"/> and guarantees containment.
    /// </summary>
    public static string ResolveSafeDestinationPath(string destinationRoot, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(destinationRoot))
        {
            throw new ArgumentException("Destination root cannot be empty.", nameof(destinationRoot));
        }

        string normalizedRelative = NormalizeRelativePath(relativePath);
        string canonicalRoot = Path.GetFullPath(destinationRoot);
        string rootWithSeparator = canonicalRoot.EndsWith(Path.DirectorySeparatorChar)
            ? canonicalRoot
            : canonicalRoot + Path.DirectorySeparatorChar;

        string platformRelative = normalizedRelative.Replace('/', Path.DirectorySeparatorChar);
        string candidateFullPath = Path.GetFullPath(Path.Combine(canonicalRoot, platformRelative));

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!candidateFullPath.StartsWith(rootWithSeparator, comparison))
        {
            throw new InvalidDataException($"Resolved path escapes destination directory: '{relativePath}'.");
        }

        return candidateFullPath;
    }

    /// <summary>
    /// Resolves a non-colliding file path when <see cref="FileConflictPolicy.Rename"/> is active.
    /// </summary>
    public static string ResolveUniquePath(string desiredPath)
    {
        if (!File.Exists(desiredPath) && !Directory.Exists(desiredPath))
        {
            return desiredPath;
        }

        string directory = Path.GetDirectoryName(desiredPath) ?? string.Empty;
        string stem = Path.GetFileNameWithoutExtension(desiredPath);
        string extension = Path.GetExtension(desiredPath);

        int index = 1;
        while (true)
        {
            string candidateName = $"{stem} ({index}){extension}";
            string candidatePath = string.IsNullOrEmpty(directory)
                ? candidateName
                : Path.Combine(directory, candidateName);

            if (!File.Exists(candidatePath) && !Directory.Exists(candidatePath))
            {
                return candidatePath;
            }

            index++;
        }
    }
}
