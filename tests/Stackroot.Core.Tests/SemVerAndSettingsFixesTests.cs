using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Stackroot.Core.Abstractions;
using Stackroot.Core.Catalog;
using Stackroot.Core.Databases;
using Stackroot.Core.Databases.Models;
using Stackroot.Core.Dns;
using Stackroot.Core.IO;
using Stackroot.Core.Settings;
using Xunit;

namespace Stackroot.Core.Tests;

[Collection(Dns.LiveDnsServerTestCollection.Name)]
public sealed class SemVerAndSettingsFixesTests
{
    [Fact]
    public void SemVerComparer_orders_major_minor_patch_and_prerelease_correctly()
    {
        var versions = new[]
        {
            "9.9.0",
            "22.14.0",
            "10.0.0",
            "8.5.9",
            "8.5.12",
            "8.6.0RC1",
            "8.6.0"
        };

        var sorted = versions.OrderByDescending(v => v, SemVerComparer.Instance).ToArray();

        Assert.Equal(
            ["22.14.0", "10.0.0", "9.9.0", "8.6.0", "8.6.0RC1", "8.5.12", "8.5.9"],
            sorted);
    }

    [Fact]
    public void SettingsStore_preserves_postgresql_mongodb_and_service_php_version_id()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "stackroot-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var store = new SettingsStore(tempRoot);
            var initial = store.Load();

            store.UpdateDatabases(initial.Databases with
            {
                Postgresql = new DatabaseCredentials { Username = "pgadmin", Password = "secret" },
                Mongodb = new DatabaseCredentials { Username = "mongoadmin", Password = "msecret" }
            });

            var nginxCurrent = store.Load().Services[ServiceId.Nginx];
            store.UpdateService(ServiceId.Nginx, nginxCurrent with { PhpVersionId = "php-8.6.0" });

            // Reload from a fresh store instance to verify MergeWithDefaults & MergeServices
            var freshStore = new SettingsStore(tempRoot);
            var reloaded = freshStore.Load();

            Assert.Equal("pgadmin", reloaded.Databases.Postgresql.Username);
            Assert.Equal("secret", reloaded.Databases.Postgresql.Password);
            Assert.Equal("mongoadmin", reloaded.Databases.Mongodb.Username);
            Assert.Equal("msecret", reloaded.Databases.Mongodb.Password);
            Assert.Equal("php-8.6.0", reloaded.Services[ServiceId.Nginx].PhpVersionId);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DownloadCacheStore_prefixes_versionless_filenames_and_enforces_trailing_separator()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "stackroot-cache-test", Guid.NewGuid().ToString("N"));
        var cacheDir = Path.Combine(tempRoot, "downloads");
        var store = new DownloadCacheStore(() => cacheDir);

        var wpFileName = DownloadCacheStore.ResolveCacheFileName(
            "https://raw.githubusercontent.com/wp-cli/builds/gh-pages/phar/wp-cli.phar",
            "wp-cli-2.11.0",
            ".phar");
        Assert.Equal("wp-cli-2.11.0-wp-cli.phar", wpFileName);

        Assert.True(store.IsManagedPath(Path.Combine(cacheDir, "test.zip")));
        Assert.False(store.IsManagedPath(Path.Combine(tempRoot, "downloads-evil", "test.zip")));
    }

    [Fact]
    public async Task TestDnsServer_zeroes_edns0_arcount_in_local_responses()
    {
        await using var server = new TestDnsServer(0);
        server.Configure(LocalDnsServerOptions.Create([".test"], []));
        await server.StartAsync();
        var port = server.BoundUdpPort!.Value;

        using var client = new UdpClient();
        client.Connect(IPAddress.Loopback, port);

        // Build an EDNS0 A query for app.test with ARCOUNT = 1 and an 11-byte OPT record
        var baseQuery = Dns.TestDnsServerResponseTests.BuildAQuery("app.test");
        var ednsQuery = new byte[baseQuery.Length + 11];
        baseQuery.CopyTo(ednsQuery, 0);
        BinaryPrimitives.WriteUInt16BigEndian(ednsQuery.AsSpan(10), 1); // ARCOUNT = 1
        // Minimal root OPT record: NAME=0x00, TYPE=41 (0x0029), CLASS=4096 (0x1000), TTL=0, RDLEN=0
        ednsQuery[baseQuery.Length + 0] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(ednsQuery.AsSpan(baseQuery.Length + 1), 41);
        BinaryPrimitives.WriteUInt16BigEndian(ednsQuery.AsSpan(baseQuery.Length + 3), 4096);

        await client.SendAsync(ednsQuery);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var reply = await client.ReceiveAsync(cts.Token);

        Assert.True(reply.Buffer.Length >= 12);
        var anCount = BinaryPrimitives.ReadUInt16BigEndian(reply.Buffer.AsSpan(6));
        var nsCount = BinaryPrimitives.ReadUInt16BigEndian(reply.Buffer.AsSpan(8));
        var arCount = BinaryPrimitives.ReadUInt16BigEndian(reply.Buffer.AsSpan(10));
        Assert.Equal(1, anCount);
        Assert.Equal(0, nsCount);
        Assert.Equal(0, arCount);
    }

    [Fact]
    public void DatabaseManager_disambiguates_same_database_name_across_different_engines()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "stackroot-db-engine-test", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var paths = StackrootPathResolver.Resolve(new StackrootPaths
            {
                DataRoot = tempRoot,
                RuntimeRoot = Path.Combine(tempRoot, "runtime")
            });
            var registryStore = new DatabaseRegistryStore(paths.DataRoot);
            var settingsStore = new SettingsStore(paths.DataRoot);
            var installRegistry = new InstallRegistryStore(paths.DataRoot);
            var manager = new DatabaseManager(paths, registryStore, settingsStore, installRegistry);

            var now = DateTimeOffset.UtcNow.ToString("O");
            registryStore.Save(new DatabasesRegistry
            {
                Databases =
                [
                    new DatabaseRecord { Name = "app", Engine = SqlEngine.Mysql, CreatedAt = now, UpdatedAt = now },
                    new DatabaseRecord { Name = "app", Engine = SqlEngine.Postgresql, CreatedAt = now, UpdatedAt = now }
                ]
            });

            // LinkToSite with explicit engine only updates the targeted engine record
            manager.LinkToSite("app", "site-pg", SqlEngine.Postgresql);
            var afterLink = manager.List();
            Assert.Equal(2, afterLink.Count);
            Assert.Null(afterLink.Single(d => d.Engine == SqlEngine.Mysql).SiteId);
            Assert.Equal("site-pg", afterLink.Single(d => d.Engine == SqlEngine.Postgresql).SiteId);

            // ListBackups filters by both database name and engine
            var backupsDir = StackrootPathResolver.DatabaseBackupsDir(StackrootPathResolver.DefaultBackupsRoot(paths.DataRoot));
            Directory.CreateDirectory(backupsDir);
            File.WriteAllText(Path.Combine(backupsDir, "app-mysql-20261226-120000.sql"), "-- mysql");
            File.WriteAllText(Path.Combine(backupsDir, "app-postgresql-20261226-120000.sql"), "-- pg");

            var pgBackups = manager.ListBackups("app", SqlEngine.Postgresql);
            Assert.Single(pgBackups);
            Assert.Equal(SqlEngine.Postgresql, pgBackups[0].Engine);

            var mysqlBackups = manager.ListBackups("app", SqlEngine.Mysql);
            Assert.Single(mysqlBackups);
            Assert.Equal(SqlEngine.Mysql, mysqlBackups[0].Engine);

            // Delete with explicit engine leaves the sibling engine database untouched
            var deleted = manager.Delete("app", dropFromServer: false, engine: SqlEngine.Postgresql);
            Assert.True(deleted);
            var remaining = manager.List();
            Assert.Single(remaining);
            Assert.Equal(SqlEngine.Mysql, remaining[0].Engine);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CleanupLegacyInstallRoot_preserves_user_files_and_projects_in_shared_and_dedicated_dirs()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "Stackroot.sln")))
        {
            current = current.Parent;
        }

        Assert.NotNull(current);
        var scriptPath = Path.Combine(current!.FullName, "installer", "Cleanup-LegacyInstallRoot.ps1");
        Assert.True(File.Exists(scriptPath));

        var tempBase = Path.Combine(Path.GetTempPath(), "stackroot-legacy-cleanup-test", Guid.NewGuid().ToString("N"));
        var sharedForeignDotNetDir = Path.Combine(tempBase, "DevForeign");
        var sharedLegacyStackrootDir = Path.Combine(tempBase, "DevShared");
        var dedicatedStackrootDir = Path.Combine(tempBase, "Stackroot");
        Directory.CreateDirectory(sharedForeignDotNetDir);
        Directory.CreateDirectory(sharedLegacyStackrootDir);
        Directory.CreateDirectory(dedicatedStackrootDir);

        try
        {
            // Case 1: Shared folder with an unrelated .NET app's hostfxr.dll must NOT be touched at all
            File.WriteAllText(Path.Combine(sharedForeignDotNetDir, "hostfxr.dll"), "foreign");
            File.WriteAllText(Path.Combine(sharedForeignDotNetDir, "OtherApp.dll"), "foreign");
            Directory.CreateDirectory(Path.Combine(sharedForeignDotNetDir, "MyProject"));
            File.WriteAllText(Path.Combine(sharedForeignDotNetDir, "MyProject", "Program.cs"), "code");

            RunPowerShellScript(scriptPath, sharedForeignDotNetDir);

            Assert.True(File.Exists(Path.Combine(sharedForeignDotNetDir, "hostfxr.dll")));
            Assert.True(File.Exists(Path.Combine(sharedForeignDotNetDir, "OtherApp.dll")));
            Assert.True(File.Exists(Path.Combine(sharedForeignDotNetDir, "MyProject", "Program.cs")));

            // Case 2: Shared folder containing legacy 0.2 Stackroot alongside user projects/assets/DLLs
            File.WriteAllText(Path.Combine(sharedLegacyStackrootDir, "Stackroot.exe"), "launcher");
            File.WriteAllText(Path.Combine(sharedLegacyStackrootDir, "Stackroot.dll"), "legacy");
            File.WriteAllText(Path.Combine(sharedLegacyStackrootDir, "hostfxr.dll"), "legacy");
            File.WriteAllText(Path.Combine(sharedLegacyStackrootDir, "coreclr.dll"), "legacy");
            File.WriteAllText(
                Path.Combine(sharedLegacyStackrootDir, "Stackroot.deps.json"),
                """{"targets":{".NETCoreApp,Version=v8.0/win-x64":{"Pkg/1.0":{"runtime":{"lib/net8.0/DepFromManifest.dll":{}}}}}}""");
            File.WriteAllText(Path.Combine(sharedLegacyStackrootDir, "DepFromManifest.dll"), "legacy-dep");
            File.WriteAllText(Path.Combine(sharedLegacyStackrootDir, "UnrelatedTool.dll"), "keep-me");
            File.WriteAllText(Path.Combine(sharedLegacyStackrootDir, "notes.txt"), "keep-me");
            Directory.CreateDirectory(Path.Combine(sharedLegacyStackrootDir, "MyProject"));
            File.WriteAllText(Path.Combine(sharedLegacyStackrootDir, "MyProject", "app.js"), "keep-me");
            Directory.CreateDirectory(Path.Combine(sharedLegacyStackrootDir, "assets"));
            File.WriteAllText(Path.Combine(sharedLegacyStackrootDir, "assets", "user-logo.png"), "keep-me");
            Directory.CreateDirectory(Path.Combine(sharedLegacyStackrootDir, "de"));
            File.WriteAllText(Path.Combine(sharedLegacyStackrootDir, "de", "PresentationCore.resources.dll"), "sat");

            RunPowerShellScript(scriptPath, sharedLegacyStackrootDir);

            Assert.False(File.Exists(Path.Combine(sharedLegacyStackrootDir, "Stackroot.dll")));
            Assert.False(File.Exists(Path.Combine(sharedLegacyStackrootDir, "hostfxr.dll")));
            Assert.False(File.Exists(Path.Combine(sharedLegacyStackrootDir, "coreclr.dll")));
            Assert.False(File.Exists(Path.Combine(sharedLegacyStackrootDir, "Stackroot.deps.json")));
            Assert.False(File.Exists(Path.Combine(sharedLegacyStackrootDir, "DepFromManifest.dll")));
            Assert.False(Directory.Exists(Path.Combine(sharedLegacyStackrootDir, "de")));

            Assert.True(File.Exists(Path.Combine(sharedLegacyStackrootDir, "Stackroot.exe")));
            Assert.True(File.Exists(Path.Combine(sharedLegacyStackrootDir, "UnrelatedTool.dll")));
            Assert.True(File.Exists(Path.Combine(sharedLegacyStackrootDir, "notes.txt")));
            Assert.True(File.Exists(Path.Combine(sharedLegacyStackrootDir, "MyProject", "app.js")));
            Assert.True(File.Exists(Path.Combine(sharedLegacyStackrootDir, "assets", "user-logo.png")));

            // Case 3: Dedicated 'Stackroot' install folder removes all legacy DLLs and legacy runtime dirs,
            // preserves 0.3 layout (Stackroot.exe, current.txt, app, dns-helper) and still never deletes unknown user folders
            File.WriteAllText(Path.Combine(dedicatedStackrootDir, "Stackroot.exe"), "launcher");
            File.WriteAllText(Path.Combine(dedicatedStackrootDir, "current.txt"), "0.3.11");
            File.WriteAllText(Path.Combine(dedicatedStackrootDir, "Stackroot.dll"), "legacy");
            File.WriteAllText(Path.Combine(dedicatedStackrootDir, "hostfxr.dll"), "legacy");
            File.WriteAllText(Path.Combine(dedicatedStackrootDir, "System.Private.CoreLib.dll"), "legacy");
            Directory.CreateDirectory(Path.Combine(dedicatedStackrootDir, "app", "0.3.11"));
            File.WriteAllText(Path.Combine(dedicatedStackrootDir, "app", "0.3.11", "Stackroot.dll"), "current");
            Directory.CreateDirectory(Path.Combine(dedicatedStackrootDir, "dns-helper"));
            File.WriteAllText(Path.Combine(dedicatedStackrootDir, "dns-helper", "StackrootDnsHelper.exe"), "dns");
            Directory.CreateDirectory(Path.Combine(dedicatedStackrootDir, "runtimes", "win-x64"));
            File.WriteAllText(Path.Combine(dedicatedStackrootDir, "runtimes", "win-x64", "native.dll"), "legacy");
            Directory.CreateDirectory(Path.Combine(dedicatedStackrootDir, "CustomUserNotes"));
            File.WriteAllText(Path.Combine(dedicatedStackrootDir, "CustomUserNotes", "todo.md"), "keep");

            RunPowerShellScript(scriptPath, dedicatedStackrootDir);

            Assert.False(File.Exists(Path.Combine(dedicatedStackrootDir, "Stackroot.dll")));
            Assert.False(File.Exists(Path.Combine(dedicatedStackrootDir, "hostfxr.dll")));
            Assert.False(File.Exists(Path.Combine(dedicatedStackrootDir, "System.Private.CoreLib.dll")));
            Assert.False(Directory.Exists(Path.Combine(dedicatedStackrootDir, "runtimes")));

            Assert.True(File.Exists(Path.Combine(dedicatedStackrootDir, "Stackroot.exe")));
            Assert.True(File.Exists(Path.Combine(dedicatedStackrootDir, "current.txt")));
            Assert.True(File.Exists(Path.Combine(dedicatedStackrootDir, "app", "0.3.11", "Stackroot.dll")));
            Assert.True(File.Exists(Path.Combine(dedicatedStackrootDir, "dns-helper", "StackrootDnsHelper.exe")));
            Assert.True(File.Exists(Path.Combine(dedicatedStackrootDir, "CustomUserNotes", "todo.md")));
        }
        finally
        {
            try { Directory.Delete(tempBase, recursive: true); } catch { }
        }
    }

    private static void RunPowerShellScript(string scriptPath, string installDir)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);
        psi.ArgumentList.Add("-InstallDir");
        psi.ArgumentList.Add(installDir);

        using var proc = Process.Start(psi)!;
        var stderr = proc.StandardError.ReadToEnd();
        _ = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit();
        Assert.True(proc.ExitCode == 0, $"Cleanup-LegacyInstallRoot.ps1 failed ({proc.ExitCode}): {stderr}");
    }
}
