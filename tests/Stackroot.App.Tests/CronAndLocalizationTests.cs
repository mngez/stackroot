using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Stackroot.App.Scheduling;
using Stackroot.App.Services;
using Stackroot.App.Services.AppUpdate;
using Stackroot.Core.Abstractions;
using Stackroot.Core.Services;
using Xunit;

namespace Stackroot.App.Tests;

public sealed class CronAndLocalizationTests
{
    [Theory]
    [InlineData("*/0 * * * *")]
    [InlineData("*/-5 * * * *")]
    [InlineData("60 * * * *")]
    [InlineData("* 24 * * *")]
    [InlineData("* * 0 * *")]
    [InlineData("* * * 13 *")]
    [InlineData("* * * * 8")]
    [InlineData("* * * * 5-2")]
    [InlineData("* * * JANUARY *")]
    [InlineData("* * * 1JAN *")]
    [InlineData("")]
    public void CronParser_rejects_invalid_and_zero_step_expressions_without_hanging(string invalidCron)
    {
        Assert.False(CronParser.IsValid(invalidCron));
        Assert.Null(CronParser.GetNextRun(invalidCron, new DateTime(2026, 1, 5, 9, 0, 0)));
    }

    [Fact]
    public void CronParser_supports_weekday_ranges_names_sunday_seven_and_comma_step_lists()
    {
        // 2026-01-03 is Saturday, 2026-01-04 is Sunday, 2026-01-05 is Monday
        var saturday = new DateTime(2026, 1, 3, 9, 0, 0);
        var nextWeekday = CronParser.GetNextRun("0 9 * * 1-5", saturday);
        Assert.Equal(new DateTime(2026, 1, 5, 9, 0, 0), nextWeekday);

        var nextNamedWeekday = CronParser.GetNextRun("0 9 * * MON-FRI", saturday);
        Assert.Equal(new DateTime(2026, 1, 5, 9, 0, 0), nextNamedWeekday);

        // Sunday matches both 0 and 7
        var sundayNine = new DateTime(2026, 1, 4, 9, 0, 0);
        Assert.True(CronParser.MatchesDateTime("0 9 * * 0", sundayNine));
        Assert.True(CronParser.MatchesDateTime("0 9 * * 7", sundayNine));
        Assert.True(CronParser.MatchesDateTime("0 9 * * 5-7", sundayNine));

        // Comma + step list should continue evaluating subsequent segments
        Assert.True(CronParser.MatchesDateTime("*/20,15 * * * *", new DateTime(2026, 1, 5, 9, 15, 0)));

        // Named months (case-insensitive ranges and lists)
        Assert.True(CronParser.IsValid("0 9 1 JAN,JUN,DEC *"));
        Assert.True(CronParser.MatchesDateTime("0 9 1 JAN,JUN,DEC *", new DateTime(2026, 6, 1, 9, 0, 0)));
        Assert.False(CronParser.MatchesDateTime("0 9 1 JAN,JUN,DEC *", new DateTime(2026, 5, 1, 9, 0, 0)));
        Assert.Equal(
            new DateTime(2026, 6, 1, 9, 0, 0),
            CronParser.GetNextRun("0 9 1 JAN,JUN,DEC *", new DateTime(2026, 2, 1, 9, 0, 0)));

        // Standard cron OR matching when both day-of-month and day-of-week are restricted:
        // "0 0 13 * 5" matches every Friday AND the 13th of any month.
        var fridayJan9 = new DateTime(2026, 1, 9, 0, 0, 0);   // Friday, day 9
        var mondayJan12 = new DateTime(2026, 1, 12, 0, 0, 0); // Monday, day 12
        var tuesdayJan13 = new DateTime(2026, 1, 13, 0, 0, 0); // Tuesday, day 13
        Assert.True(CronParser.MatchesDateTime("0 0 13 * 5", fridayJan9));
        Assert.False(CronParser.MatchesDateTime("0 0 13 * 5", mondayJan12));
        Assert.True(CronParser.MatchesDateTime("0 0 13 * 5", tuesdayJan13));
        Assert.Equal(fridayJan9, CronParser.GetNextRun("0 0 13 * 5", new DateTime(2026, 1, 8, 12, 0, 0)));
        Assert.Equal(tuesdayJan13, CronParser.GetNextRun("0 0 13 * 5", new DateTime(2026, 1, 10, 12, 0, 0)));
    }

    [Fact]
    public void All_14_localization_dictionaries_maintain_exact_key_and_placeholder_parity_with_english()
    {
        var repoRoot = ResolveRepoRoot();
        var langDir = Path.Combine(repoRoot, "src", "Stackroot.App", "Localization", "Languages");
        var files = Directory.GetFiles(langDir, "*.xaml").OrderBy(Path.GetFileName).ToArray();
        Assert.Equal(14, files.Length);

        var enKeys = LoadDictionary(Path.Combine(langDir, "en.xaml"));
        Assert.True(enKeys.Count >= 625);

        var placeholderRegex = new Regex(@"\{\d+(?::[^}]*)?\}", RegexOptions.Compiled);

        foreach (var file in files)
        {
            var fileName = Path.GetFileName(file);
            if (string.Equals(fileName, "en.xaml", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var dict = LoadDictionary(file);
            var missing = enKeys.Keys.Except(dict.Keys, StringComparer.Ordinal).ToArray();
            var extra = dict.Keys.Except(enKeys.Keys, StringComparer.Ordinal).ToArray();
            Assert.True(missing.Length == 0, $"{fileName} is missing keys: {string.Join(", ", missing)}");
            Assert.True(extra.Length == 0, $"{fileName} has extra keys: {string.Join(", ", extra)}");

            foreach (var (key, enVal) in enKeys)
            {
                var enPlaceholders = placeholderRegex.Matches(enVal).Select(m => m.Value).OrderBy(s => s).ToArray();
                var locPlaceholders = placeholderRegex.Matches(dict[key]).Select(m => m.Value).OrderBy(s => s).ToArray();
                Assert.True(
                    enPlaceholders.SequenceEqual(locPlaceholders),
                    $"Placeholder mismatch in {fileName} for key '{key}': en=[{string.Join(",", enPlaceholders)}] vs [{string.Join(",", locPlaceholders)}]");
            }
        }
    }

    private static Dictionary<string, string> LoadDictionary(string path)
    {
        var doc = XDocument.Load(path);
        XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var element in doc.Root!.Elements())
        {
            var key = element.Attribute(xNs + "Key")?.Value;
            if (!string.IsNullOrEmpty(key))
            {
                result[key] = element.Value;
            }
        }

        return result;
    }

    private static string ResolveRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Stackroot.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Stackroot.sln above test output directory.");
    }

    [Fact]
    public async Task SiteThumbnailService_supports_both_sync_and_async_ServiceProvider_disposal()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "stackroot-thumb-di-test", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var paths = new StackrootPaths
            {
                DataRoot = tempRoot,
                RuntimeRoot = Path.Combine(tempRoot, "runtime")
            };

            // 1. Synchronous ServiceProvider.Dispose() must NOT throw InvalidOperationException
            var syncServices = new ServiceCollection();
            syncServices.AddSingleton(_ => new SiteThumbnailService(paths));
            var syncProvider = syncServices.BuildServiceProvider();
            _ = syncProvider.GetRequiredService<SiteThumbnailService>();
            var syncException = Record.Exception(() => syncProvider.Dispose());
            Assert.Null(syncException);

            // 2. Asynchronous ServiceProvider.DisposeAsync() must also succeed cleanly
            var asyncServices = new ServiceCollection();
            asyncServices.AddSingleton(_ => new SiteThumbnailService(paths));
            await using var asyncProvider = asyncServices.BuildServiceProvider();
            _ = asyncProvider.GetRequiredService<SiteThumbnailService>();
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SiteRestoreService_database_selection_keys_preserve_engine_and_name()
    {
        var pgKey = SiteRestoreService.FormatDatabaseSelectionKey("my_app", "postgresql");
        Assert.Equal("postgresql:my_app", pgKey);

        var (parsedName, parsedEngine) = SiteRestoreService.ParseDatabaseSelectionKey(pgKey);
        Assert.Equal("my_app", parsedName);
        Assert.Equal(SqlEngine.Postgresql, parsedEngine);

        // Plain legacy names without engine prefix remain supported
        var (legacyName, legacyEngine) = SiteRestoreService.ParseDatabaseSelectionKey("legacy_db");
        Assert.Equal("legacy_db", legacyName);
        Assert.Null(legacyEngine);

        // Import conflict labels disambiguate same database name across different engines
        Assert.Equal("app (MySQL)", SiteRestoreService.FormatDatabaseDisplayLabel("app", "mysql"));
        Assert.Equal("app (PostgreSQL)", SiteRestoreService.FormatDatabaseDisplayLabel("app", "postgresql"));
        Assert.Equal("legacy_db", SiteRestoreService.FormatDatabaseDisplayLabel("legacy_db", null));
    }

    [Fact]
    public void GitHubAppReleaseClient_IsValidInstallerFile_requires_pe_header_and_sha256()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"stackroot-setup-test-{Guid.NewGuid():N}.exe");
        try
        {
            var payload = new byte[128];
            payload[0] = (byte)'M';
            payload[1] = (byte)'Z';
            for (var i = 2; i < payload.Length; i++)
            {
                payload[i] = (byte)(i & 0xFF);
            }

            File.WriteAllBytes(tempFile, payload);
            var expectedSha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

            Assert.True(GitHubAppReleaseClient.IsValidInstallerFile(tempFile, expectedSha256));
            Assert.False(GitHubAppReleaseClient.IsValidInstallerFile(tempFile, null));
            Assert.False(GitHubAppReleaseClient.IsValidInstallerFile(tempFile, string.Empty));
            Assert.False(GitHubAppReleaseClient.IsValidInstallerFile(tempFile, new string('0', 64)));
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }
}
