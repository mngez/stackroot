namespace Stackroot.Core.Abstractions;

/// <summary>
/// Compares version strings numerically (major.minor.patch.revision) and orders stable
/// releases ahead of pre-release suffixes (e.g. 8.6.0 &gt; 8.6.0RC1, 22.14.0 &gt; 9.9.0).
/// </summary>
public sealed class SemVerComparer : IComparer<string?>
{
    public static SemVerComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        var (vx, sx, rx) = Parse(x);
        var (vy, sy, ry) = Parse(y);

        var versionComparison = vx.CompareTo(vy);
        if (versionComparison != 0)
        {
            return versionComparison;
        }

        // Stable release (no pre-release suffix) sorts higher than pre-release of same numeric version.
        var stabilityComparison = sx.CompareTo(sy);
        if (stabilityComparison != 0)
        {
            return stabilityComparison;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(rx, ry);
    }

    public static bool IsStable(string? raw)
    {
        var (_, isStable, _) = Parse(raw);
        return isStable;
    }

    private static (Version Numeric, bool IsStable, string Suffix) Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return (new Version(0, 0, 0), false, string.Empty);
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("php-", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[4..];
        }
        else if (trimmed.Length > 1 && (trimmed[0] is 'v' or 'V') && char.IsAsciiDigit(trimmed[1]))
        {
            trimmed = trimmed[1..];
        }

        var prefixLen = 0;
        while (prefixLen < trimmed.Length && (char.IsAsciiDigit(trimmed[prefixLen]) || trimmed[prefixLen] == '.'))
        {
            prefixLen++;
        }

        var numericPart = trimmed[..prefixLen].Trim('.');
        var suffix = trimmed[prefixLen..].TrimStart('-', '_', '.');

        // Build revision suffixes like "8.5.12-1" (Windows repackage number) are stable numeric builds, not pre-releases.
        var isNumericRepack = suffix.Length > 0 && suffix.All(char.IsAsciiDigit);
        var isStable = suffix.Length == 0 || isNumericRepack;

        if (string.IsNullOrEmpty(numericPart))
        {
            return (new Version(0, 0, 0), false, trimmed);
        }

        var parts = numericPart.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var normalized = parts.Length switch
        {
            1 => $"{parts[0]}.0.0",
            2 => $"{parts[0]}.{parts[1]}.0",
            3 when isNumericRepack => $"{parts[0]}.{parts[1]}.{parts[2]}.{suffix}",
            _ => string.Join('.', parts.Take(4))
        };

        return Version.TryParse(normalized, out var parsed)
            ? (parsed, isStable, suffix)
            : (new Version(0, 0, 0), false, trimmed);
    }
}
