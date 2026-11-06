namespace BMTB.FiveMDLSSInstaller.Services;

/// Numeric version handling. Versions are never compared as strings, so
/// 1.10.0 correctly beats 1.9.0.
public static class VersionUtil
{
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var text = value.Trim();

        if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            text = text[1..];
        }

        // Drop any pre-release or build metadata suffix, e.g. "1.2.0-beta.1".
        var cut = text.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut > 0)
        {
            text = text[..cut];
        }

        return text.Trim();
    }

    public static bool TryParse(string? value, out Version version)
    {
        version = new Version(0, 0, 0);
        var normalized = Normalize(value);

        if (normalized.Length == 0)
        {
            return false;
        }

        if (!Version.TryParse(normalized, out var parsed))
        {
            // Accept a bare major such as "2".
            if (int.TryParse(normalized, out var major))
            {
                version = new Version(major, 0, 0);
                return true;
            }

            return false;
        }

        version = new Version(
            parsed.Major,
            Math.Max(parsed.Minor, 0),
            Math.Max(parsed.Build, 0),
            Math.Max(parsed.Revision, 0));

        return true;
    }

    /// True when <paramref name="candidate"/> is strictly newer than <paramref name="current"/>.
    /// Equal or older versions never trigger an update, so downgrades cannot happen.
    public static bool IsNewer(string? candidate, string? current)
    {
        if (!TryParse(candidate, out var candidateVersion) || !TryParse(current, out var currentVersion))
        {
            return false;
        }

        return candidateVersion > currentVersion;
    }

    public static bool SameVersion(string? left, string? right) =>
        TryParse(left, out var a) && TryParse(right, out var b) && a == b;
}
