using Stackroot.Core.Abstractions;

namespace Stackroot.Core.Catalog;

/// <summary>
/// Splits the PHP catalog so the install list leads with the newest build of each
/// line, and keeps older patches for a separate section.
/// </summary>
public static class PhpCatalogList
{
    public static (IReadOnlyList<PackageEntry> Current, IReadOnlyList<PackageEntry> Older) Split(
        IEnumerable<PackageEntry> packages)
    {
        var list = packages.ToList();
        var current = list
            .GroupBy(SeriesKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group
                .OrderByDescending(static package => package.Deprecated != true)
                .ThenByDescending(VersionKey, SemVerComparer.Instance)
                .ThenByDescending(static package => package.Id, StringComparer.OrdinalIgnoreCase)
                .First())
            .OrderByDescending(VersionKey, SemVerComparer.Instance)
            .ThenByDescending(static package => package.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var currentIds = new HashSet<string>(current.Select(package => package.Id), StringComparer.OrdinalIgnoreCase);
        var older = list
            .Where(package => !currentIds.Contains(package.Id))
            .OrderByDescending(VersionKey, SemVerComparer.Instance)
            .ThenByDescending(static package => package.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return (current, older);
    }

    private static string SeriesKey(PackageEntry package)
    {
        if (!string.IsNullOrWhiteSpace(package.Series))
        {
            return package.Series;
        }

        return PhpSeriesFallback.SeriesOf(package.Id) ?? package.Id;
    }

    private static string VersionKey(PackageEntry package) =>
        !string.IsNullOrWhiteSpace(package.Version) ? package.Version : package.Id;
}
