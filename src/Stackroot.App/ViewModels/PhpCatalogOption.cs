using Stackroot.App.Localization;
using Stackroot.Core.Abstractions;

namespace Stackroot.App.ViewModels;

public sealed class PhpCatalogOption
{
    public const string OlderVersionsSeparatorId = "php-catalog-older-versions";
    public const string OlderVersionsLabel = "-- old versions --";

    public string Id { get; init; } = string.Empty;

    public string Label { get; init; } = string.Empty;

    public bool IsSeparator { get; init; }

    public static PhpCatalogOption FromPackage(PackageEntry package) => new()
    {
        Id = package.Id,
        Label = string.IsNullOrWhiteSpace(package.Label) ? package.Id : package.Label
    };

    public static PhpCatalogOption OlderVersionsSeparator => new()
    {
        Id = OlderVersionsSeparatorId,
        Label = LocalizationManager.Get("Loc.Php.OlderVersions", OlderVersionsLabel),
        IsSeparator = true
    };
}
