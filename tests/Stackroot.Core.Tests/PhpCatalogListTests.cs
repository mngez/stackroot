using Stackroot.Core.Abstractions;
using Stackroot.Core.Catalog;
using Xunit;

namespace Stackroot.Core.Tests;

public sealed class PhpCatalogListTests
{
    [Fact]
    public void Split_puts_the_newest_build_of_each_series_first()
    {
        var packages = new[]
        {
            Entry("php-8.5.8", "8.5.8", "8.5", deprecated: true),
            Entry("php-8.6.0", "8.6.0", "8.6"),
            Entry("php-8.5.12", "8.5.12", "8.5"),
            Entry("php-8.4.23", "8.4.23", "8.4"),
            Entry("php-8.4.27", "8.4.27", "8.4"),
            Entry("php-8.5.9", "8.5.9", "8.5"),
            Entry("php-7.4.33", "7.4.33", "7.4")
        };

        var (current, older) = PhpCatalogList.Split(packages);

        Assert.Equal(["php-8.6.0", "php-8.5.12", "php-8.4.27", "php-7.4.33"], current.Select(p => p.Id).ToArray());
        Assert.Equal(["php-8.5.9", "php-8.5.8", "php-8.4.23"], older.Select(p => p.Id).ToArray());
    }

    [Fact]
    public void Split_has_no_older_section_when_each_series_has_one_build()
    {
        var packages = new[]
        {
            Entry("php-8.6.0", "8.6.0", "8.6"),
            Entry("php-8.3.36", "8.3.36", "8.3")
        };

        var (current, older) = PhpCatalogList.Split(packages);

        Assert.Equal(["php-8.6.0", "php-8.3.36"], current.Select(p => p.Id).ToArray());
        Assert.Empty(older);
    }

    [Fact]
    public void Split_prefers_non_deprecated_build_and_parses_rc_versions()
    {
        var packages = new[]
        {
            Entry("php-8.6.0RC1", "8.6.0RC1", "8.6"),
            Entry("php-8.6.0", "8.6.0", "8.6"),
            Entry("php-8.5.13", "8.5.13", "8.5", deprecated: true),
            Entry("php-8.5.12", "8.5.12", "8.5")
        };

        var (current, older) = PhpCatalogList.Split(packages);

        Assert.Equal(["php-8.6.0", "php-8.5.12"], current.Select(p => p.Id).ToArray());
        Assert.Equal(["php-8.6.0RC1", "php-8.5.13"], older.Select(p => p.Id).ToArray());
    }

    private static PackageEntry Entry(string id, string version, string series, bool deprecated = false) => new()
    {
        Id = id,
        Type = PackageType.Php,
        Version = version,
        Series = series,
        Label = id,
        Deprecated = deprecated ? true : null
    };
}
