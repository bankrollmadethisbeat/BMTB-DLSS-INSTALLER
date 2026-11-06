namespace BMTB.FiveMDLSSInstaller.Services;

/// Guards every write the installer performs. Payload paths are data, so they are
/// treated as untrusted: nothing may escape FiveM.app\plugins.
public static class PathSafety
{
    public static bool IsSafeRelativePath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        if (Path.IsPathRooted(relativePath) || relativePath.Contains(':'))
        {
            return false;
        }

        var segments = relativePath.Split('/', '\\');
        return segments.All(segment =>
            segment.Length > 0
            && segment != "."
            && segment != ".."
            && segment.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);
    }

    /// Combines and verifies the result still sits underneath <paramref name="rootDirectory"/>.
    public static bool TryResolveUnderRoot(string rootDirectory, string relativePath, out string fullPath)
    {
        fullPath = string.Empty;

        if (!IsSafeRelativePath(relativePath))
        {
            return false;
        }

        var root = Normalize(rootDirectory);
        var candidate = Path.GetFullPath(Path.Combine(root, relativePath));

        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        if (!candidate.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        fullPath = candidate;
        return true;
    }

    public static string ResolveUnderRoot(string rootDirectory, string relativePath)
    {
        if (!TryResolveUnderRoot(rootDirectory, relativePath, out var fullPath))
        {
            throw new InvalidOperationException(
                $"Refusing to write outside the install folder: '{relativePath}'.");
        }

        return fullPath;
    }

    /// Trailing separators and casing must never make two identical folders look different.
    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var full = Path.GetFullPath(path.Trim());
        return full.Length > 3 ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
    }

    public static bool SamePath(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        try
        {
            return string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsUnder(string rootDirectory, string path)
    {
        try
        {
            var root = Normalize(rootDirectory);
            var candidate = Normalize(path);
            var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;

            return candidate.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// True when any existing entry between <paramref name="rootDirectory"/> (exclusive)
    /// and <paramref name="path"/> (inclusive) is a junction or symlink. The root itself
    /// is allowed to be one, because users move FiveM to other drives that way.
    public static bool HasReparsePointBelow(string rootDirectory, string path)
    {
        var root = Normalize(rootDirectory);
        var current = Normalize(path);

        if (!IsUnder(root, current))
        {
            return false;
        }

        while (!string.IsNullOrEmpty(current)
               && !string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if ((File.Exists(current) || Directory.Exists(current))
                    && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                {
                    return true;
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }

            current = Path.GetDirectoryName(current) ?? string.Empty;
        }

        return false;
    }

    /// Shortens a long path for display while keeping the meaningful tail.
    public static string Shorten(string? path, int maxLength = 58)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length <= maxLength)
        {
            return path ?? string.Empty;
        }

        var parts = path.Split(Path.DirectorySeparatorChar);
        if (parts.Length < 4)
        {
            return path;
        }

        var head = string.Join(Path.DirectorySeparatorChar, parts.Take(2));
        var tail = string.Join(Path.DirectorySeparatorChar, parts.Skip(Math.Max(2, parts.Length - 2)));
        return $"{head}{Path.DirectorySeparatorChar}...{Path.DirectorySeparatorChar}{tail}";
    }
}
