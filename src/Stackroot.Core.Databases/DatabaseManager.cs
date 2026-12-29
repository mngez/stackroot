using System.Text;
using Stackroot.Core.Abstractions;
using Stackroot.Core.Catalog;
using Stackroot.Core.Databases.Models;
using Stackroot.Core.IO;
using Stackroot.Core.Settings;

namespace Stackroot.Core.Databases;

public sealed class DatabaseManager
{
    private readonly DatabaseRegistryStore _registryStore;
    private readonly SettingsStore _settingsStore;
    private readonly InstallRegistryStore _installRegistry;
    private readonly string _dataRoot;

    public DatabaseManager(
        StackrootPaths paths,
        DatabaseRegistryStore registryStore,
        SettingsStore settingsStore,
        InstallRegistryStore installRegistry)
    {
        _dataRoot = paths.DataRoot;
        _registryStore = registryStore;
        _settingsStore = settingsStore;
        _installRegistry = installRegistry;
    }

    public IReadOnlyList<DatabaseRecord> List()
    {
        return _registryStore.Load().Databases
            .OrderBy(database => database.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<SqlEngine> ListEngines() => [SqlEngine.Mysql, SqlEngine.Mariadb, SqlEngine.Postgresql, SqlEngine.Mongodb];

    public DatabaseRecord Create(string name, SqlEngine? engine = null, string? siteId = null)
    {
        var normalizedName = NormalizeName(name);
        if (string.IsNullOrWhiteSpace(normalizedName))
        {
            throw new ArgumentException("Database name is required.", nameof(name));
        }

        var selectedEngine = ResolveEngine(engine);
        var normalizedSiteId = string.IsNullOrWhiteSpace(siteId) ? null : siteId.Trim();
        var settings = _settingsStore.Load();
        var registry = _registryStore.Load();
        if (registry.Databases.Any(database =>
                database.Engine == selectedEngine
                && string.Equals(database.Name, normalizedName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Database '{normalizedName}' already exists on {selectedEngine}.");
        }

        CreateOnServer(settings, selectedEngine, normalizedName);

        var now = DateTimeOffset.UtcNow.ToString("O");
        var record = new DatabaseRecord
        {
            Name = normalizedName,
            Engine = selectedEngine,
            SiteId = normalizedSiteId,
            CreatedAt = now,
            UpdatedAt = now
        };

        registry.Databases.Add(record);
        _registryStore.Save(registry);
        return record;
    }

    public bool Delete(string name, bool dropFromServer = true, SqlEngine? engine = null)
    {
        var normalizedName = NormalizeName(name);
        if (string.IsNullOrWhiteSpace(normalizedName))
        {
            return false;
        }

        var registry = _registryStore.Load();
        var record = registry.Databases.FirstOrDefault(
            database => (engine is null || database.Engine == engine.Value)
                        && string.Equals(database.Name, normalizedName, StringComparison.OrdinalIgnoreCase));
        if (record is null)
        {
            return false;
        }

        if (dropFromServer)
        {
            try
            {
                var settings = _settingsStore.Load();
                DropOnServer(settings, record.Engine, record.Name);
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("not running"))
            {
                throw new InvalidOperationException(
                    $"Cannot delete '{normalizedName}' — the {record.Engine} service is not running. Start it from Services first.");
            }
        }

        registry.Databases.RemoveAll(
            database => database.Engine == record.Engine
                        && string.Equals(database.Name, normalizedName, StringComparison.OrdinalIgnoreCase));
        _registryStore.Save(registry);
        return true;
    }

    public void UnlinkSite(string siteId)
    {
        if (string.IsNullOrWhiteSpace(siteId))
        {
            return;
        }

        var registry = _registryStore.Load();
        var changed = false;
        for (var index = 0; index < registry.Databases.Count; index++)
        {
            var database = registry.Databases[index];
            if (!string.Equals(database.SiteId, siteId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            registry.Databases[index] = database with
            {
                SiteId = null,
                UpdatedAt = DateTimeOffset.UtcNow.ToString("O")
            };
            changed = true;
        }

        if (changed)
        {
            _registryStore.Save(registry);
        }
    }

    public void LinkToSite(string databaseName, string siteId, SqlEngine? engine = null)
    {
        if (string.IsNullOrWhiteSpace(databaseName) || string.IsNullOrWhiteSpace(siteId))
            return;

        var registry = _registryStore.Load();
        for (var i = 0; i < registry.Databases.Count; i++)
        {
            if ((engine is null || registry.Databases[i].Engine == engine.Value)
                && string.Equals(registry.Databases[i].Name, databaseName, StringComparison.OrdinalIgnoreCase))
            {
                registry.Databases[i] = registry.Databases[i] with
                {
                    SiteId = siteId.Trim(),
                    UpdatedAt = DateTimeOffset.UtcNow.ToString("O")
                };
                _registryStore.Save(registry);
                return;
            }
        }
    }

    public string Backup(string name, string? destinationDirectory = null, SqlEngine? engine = null)
    {
        var normalizedName = NormalizeName(name);
        if (string.IsNullOrWhiteSpace(normalizedName))
        {
            throw new ArgumentException("Database name is required.", nameof(name));
        }

        var registry = _registryStore.Load();
        var record = registry.Databases.FirstOrDefault(
            database => (engine is null || database.Engine == engine.Value)
                        && string.Equals(database.Name, normalizedName, StringComparison.OrdinalIgnoreCase));
        if (record is null)
        {
            throw new KeyNotFoundException($"Database '{normalizedName}' was not found.");
        }

        var settings = _settingsStore.Load();

        var backupsDirectory = string.IsNullOrWhiteSpace(destinationDirectory)
            ? ResolveDatabaseBackupsDir()
            : destinationDirectory;
        Directory.CreateDirectory(backupsDirectory);

        var timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
        var ext = record.Engine == SqlEngine.Mongodb ? ".archive" : ".sql";
        var fileName = $"{record.Name}-{record.Engine.ToString().ToLowerInvariant()}-{timestamp}{ext}";
        var backupPath = Path.Combine(backupsDirectory, fileName);
        ExportToServer(settings, record.Engine, record.Name, backupPath);

        var now = DateTimeOffset.UtcNow.ToString("O");
        registry.Databases.RemoveAll(database =>
            database.Engine == record.Engine
            && string.Equals(database.Name, record.Name, StringComparison.OrdinalIgnoreCase));
        registry.Databases.Add(record with
        {
            UpdatedAt = now,
            LastBackupAt = now
        });
        _registryStore.Save(registry);

        return backupPath;
    }

    private string ResolveDatabaseBackupsDir()
    {
        var settings = _settingsStore.Load();
        var backupsRoot = !string.IsNullOrWhiteSpace(settings.General.BackupsPath)
            ? settings.General.BackupsPath
            : StackrootPathResolver.DefaultBackupsRoot(_dataRoot);
        return StackrootPathResolver.DatabaseBackupsDir(backupsRoot);
    }

    public IReadOnlyList<DatabaseBackupInfo> ListBackups(string? databaseName = null, SqlEngine? engine = null)
    {
        var backupsDirectory = ResolveDatabaseBackupsDir();

        if (!Directory.Exists(backupsDirectory))
        {
            return [];
        }

        var filter = string.IsNullOrWhiteSpace(databaseName)
            ? null
            : NormalizeName(databaseName);

        var sqlFiles = Directory.EnumerateFiles(backupsDirectory, "*.sql", SearchOption.TopDirectoryOnly);
        var archiveFiles = Directory.EnumerateFiles(backupsDirectory, "*.archive", SearchOption.TopDirectoryOnly);

        // Also scan the legacy flat backups root (0.2.9 and earlier) in case migration hasn't run yet
        var legacyDir = StackrootPathResolver.DatabaseBackupsPath(_dataRoot);
        IEnumerable<string> legacySql = [];
        IEnumerable<string> legacyArchive = [];
        if (!string.Equals(legacyDir, backupsDirectory, StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(legacyDir))
        {
            legacySql = Directory.EnumerateFiles(legacyDir, "*.sql", SearchOption.TopDirectoryOnly);
            legacyArchive = Directory.EnumerateFiles(legacyDir, "*.archive", SearchOption.TopDirectoryOnly);
        }

        return sqlFiles.Concat(archiveFiles).Concat(legacySql).Concat(legacyArchive)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path =>
            {
                var fileName = Path.GetFileName(path);
                var info = new FileInfo(path);
                ParseBackupFileName(fileName, out var dbName, out var parsedEngine);
                return new DatabaseBackupInfo(
                    fileName,
                    path,
                    info.Length,
                    info.LastWriteTimeUtc,
                    dbName,
                    parsedEngine);
            })
            .Where(backup => (filter is null ||
                              string.Equals(backup.DatabaseName, filter, StringComparison.OrdinalIgnoreCase))
                             && (engine is null || backup.Engine == engine.Value))
            .OrderByDescending(backup => backup.CreatedAt)
            .ToList();
    }

    public string RestoreBackup(
        string backupPath,
        string? targetDatabaseName = null,
        bool replaceExistingDatabase = false,
        bool disableForeignKeyChecks = false,
        SqlEngine? engineOverride = null)
    {
        if (ApplicationShutdownState.ShutdownRequested || ApplicationShutdownState.IsShuttingDown)
        {
            throw new InvalidOperationException("Stackroot is closing — restore was cancelled.");
        }

        if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
        {
            throw new FileNotFoundException("Backup file was not found.", backupPath);
        }

        var fileName = Path.GetFileName(backupPath);
        ParseBackupFileName(fileName, out var parsedName, out var parsedEngine);
        var databaseName = NormalizeName(targetDatabaseName ?? parsedName ?? Path.GetFileNameWithoutExtension(fileName));
        if (string.IsNullOrWhiteSpace(databaseName))
        {
            throw new ArgumentException("Could not determine the target database name.", nameof(targetDatabaseName));
        }

        var engine = engineOverride ?? parsedEngine ?? ResolveEngine(null);
        var settings = _settingsStore.Load();
        var registry = _registryStore.Load();
        var existsInRegistry = registry.Databases.Any(
            db => db.Engine == engine
                  && string.Equals(db.Name, databaseName, StringComparison.OrdinalIgnoreCase));

        string? safetyBackupPath = null;
        if (replaceExistingDatabase && existsInRegistry)
        {
            var safetyExt = engine == SqlEngine.Mongodb ? ".archive" : ".sql";
            var safetyTempCandidate = Path.Combine(
                Path.GetTempPath(),
                $"stackroot-db-rollback-{databaseName}-{Guid.NewGuid():N}{safetyExt}");
            try
            {
                ExportToServer(settings, engine, databaseName, safetyTempCandidate);
                if (File.Exists(safetyTempCandidate) && new FileInfo(safetyTempCandidate).Length > 0)
                {
                    safetyBackupPath = safetyTempCandidate;
                }
            }
            catch
            {
                // Best-effort pre-drop snapshot; proceed with requested restore if export wasn't possible.
            }
        }

        try
        {
            if (replaceExistingDatabase)
            {
                ResetDatabaseOnServer(settings, engine, databaseName);
            }
            else if (!existsInRegistry)
            {
                CreateOnServer(settings, engine, databaseName);
            }

            ImportToServer(settings, engine, databaseName, backupPath, disableForeignKeyChecks);
        }
        catch
        {
            if (safetyBackupPath is not null && File.Exists(safetyBackupPath))
            {
                try
                {
                    ResetDatabaseOnServer(settings, engine, databaseName);
                    ImportToServer(settings, engine, databaseName, safetyBackupPath, disableForeignKeyChecks: true);
                }
                catch
                {
                    // Keep original import exception visible.
                }
            }

            throw;
        }
        finally
        {
            if (safetyBackupPath is not null)
            {
                try { if (File.Exists(safetyBackupPath)) File.Delete(safetyBackupPath); } catch { }
            }
        }

        var now = DateTimeOffset.UtcNow.ToString("O");
        if (!existsInRegistry)
        {
            registry.Databases.Add(new DatabaseRecord
            {
                Name = databaseName,
                Engine = engine,
                CreatedAt = now,
                UpdatedAt = now,
                LastBackupAt = now
            });
        }
        else
        {
            var record = registry.Databases.First(
                db => db.Engine == engine
                      && string.Equals(db.Name, databaseName, StringComparison.OrdinalIgnoreCase));
            registry.Databases.RemoveAll(
                db => db.Engine == engine
                      && string.Equals(db.Name, databaseName, StringComparison.OrdinalIgnoreCase));
            registry.Databases.Add(record with
            {
                UpdatedAt = now,
                LastBackupAt = record.LastBackupAt ?? now
            });
        }

        _registryStore.Save(registry);

        return databaseName;
    }

    private void ResetDatabaseOnServer(AppSettings settings, SqlEngine engine, string name)
    {
        DropOnServer(settings, engine, name);
        CreateOnServer(settings, engine, name);
    }

    private static void ParseBackupFileName(string fileName, out string? databaseName, out SqlEngine? engine)
    {
        databaseName = null;
        engine = null;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var parts = stem.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // Format: {dbName}-{engine}-{yyyyMMdd}-{HHmmss}.sql
        // Parse from right: last 2 are date+time, 3rd-last is engine, rest is db name
        if (parts.Length >= 4)
        {
            // Try engine at parts[^3]; if not a known engine, assume old format (parts[0] = db, parts[1] = engine)
            if (Enum.TryParse<SqlEngine>(parts[^3], ignoreCase: true, out var parsedEngine))
            {
                engine = parsedEngine;
                databaseName = string.Join("-", parts[..^3]);
            }
            else if (parts.Length >= 3 && Enum.TryParse<SqlEngine>(parts[1], ignoreCase: true, out var fallbackEngine))
            {
                // Old format: {singleName}-{engine}-{...}
                engine = fallbackEngine;
                databaseName = parts[0];
            }
        }
        else if (parts.Length >= 3)
        {
            // Old format fallback
            databaseName = parts[0];
            if (Enum.TryParse<SqlEngine>(parts[1], ignoreCase: true, out var parsedEngine))
                engine = parsedEngine;
        }
    }

    public string BuildEnvSnippet(string databaseName, SqlEngine? engine = null)
    {
        var resolvedEngine = ResolveEngine(engine);
        var settings = _settingsStore.Load();
        var (credentials, serviceKey, defaultPort, connectionName) = resolvedEngine switch
        {
            SqlEngine.Mysql => (settings.Databases.Mysql, ServiceId.Mysql, 3306, "mysql"),
            SqlEngine.Mariadb => (settings.Databases.Mariadb, ServiceId.Mariadb, 3306, "mysql"),
            SqlEngine.Postgresql => (settings.Databases.Postgresql, ServiceId.Postgresql, 5432, "pgsql"),
            SqlEngine.Mongodb => (settings.Databases.Mongodb, ServiceId.Mongodb, 27017, "mongodb"),
            _ => (settings.Databases.Mysql, ServiceId.Mysql, 3306, "mysql")
        };
        var port = settings.Services.TryGetValue(serviceKey, out var service) ? service.Port : defaultPort;

        var builder = new StringBuilder();
        builder.AppendLine($"DB_CONNECTION={connectionName}");
        builder.AppendLine("DB_HOST=127.0.0.1");
        builder.AppendLine($"DB_PORT={port}");
        builder.AppendLine($"DB_DATABASE={NormalizeName(databaseName)}");
        if (!string.IsNullOrWhiteSpace(credentials.Username))
        {
            builder.AppendLine($"DB_USERNAME={credentials.Username}");
        }
        if (!string.IsNullOrWhiteSpace(credentials.Password))
        {
            builder.Append($"DB_PASSWORD={credentials.Password}");
        }
        else if (builder.ToString().EndsWith('\n'))
        {
            builder.Length -= Environment.NewLine.Length;
        }
        return builder.ToString();
    }

    public IReadOnlyDictionary<SqlEngine, string> BuildEnvSnippets(string databaseName)
    {
        var dict = new Dictionary<SqlEngine, string>();
        foreach (var engine in ListEngines())
        {
            dict[engine] = BuildEnvSnippet(databaseName, engine);
        }
        return dict;
    }

    private void CreateOnServer(AppSettings settings, SqlEngine engine, string name)
    {
        switch (engine)
        {
            case SqlEngine.Mysql or SqlEngine.Mariadb:
                MysqlDatabaseClient.CreateDatabase(_installRegistry, settings, engine, name);
                break;
            case SqlEngine.Postgresql:
                PostgreSqlDatabaseClient.CreateDatabase(_installRegistry, settings, name);
                break;
            case SqlEngine.Mongodb:
                MongoDatabaseClient.CreateDatabase(_installRegistry, settings, name);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(engine), engine, "Unsupported database engine.");
        }
    }

    private void DropOnServer(AppSettings settings, SqlEngine engine, string name)
    {
        switch (engine)
        {
            case SqlEngine.Mysql or SqlEngine.Mariadb:
                MysqlDatabaseClient.DropDatabase(_installRegistry, settings, engine, name);
                break;
            case SqlEngine.Postgresql:
                PostgreSqlDatabaseClient.DropDatabase(_installRegistry, settings, name);
                break;
            case SqlEngine.Mongodb:
                MongoDatabaseClient.DropDatabase(_installRegistry, settings, name);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(engine), engine, "Unsupported database engine.");
        }
    }

    private void ExportToServer(AppSettings settings, SqlEngine engine, string name, string backupPath)
    {
        switch (engine)
        {
            case SqlEngine.Mysql or SqlEngine.Mariadb:
                MysqlDatabaseClient.ExportSqlFile(_installRegistry, settings, engine, name, backupPath);
                break;
            case SqlEngine.Postgresql:
                PostgreSqlDatabaseClient.ExportDump(_installRegistry, settings, name, backupPath);
                break;
            case SqlEngine.Mongodb:
                MongoDatabaseClient.ExportDump(_installRegistry, settings, name, backupPath);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(engine), engine, "Unsupported database engine.");
        }
    }

    private void ImportToServer(
        AppSettings settings,
        SqlEngine engine,
        string name,
        string backupPath,
        bool disableForeignKeyChecks)
    {
        switch (engine)
        {
            case SqlEngine.Mysql or SqlEngine.Mariadb:
                MysqlDatabaseClient.ImportSqlFile(
                    _installRegistry, settings, engine, name, backupPath, disableForeignKeyChecks);
                break;
            case SqlEngine.Postgresql:
                PostgreSqlDatabaseClient.ImportDump(
                    _installRegistry, settings, name, backupPath, disableForeignKeyChecks);
                break;
            case SqlEngine.Mongodb:
                MongoDatabaseClient.ImportDump(_installRegistry, settings, name, backupPath);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(engine), engine, "Unsupported database engine.");
        }
    }

    private SqlEngine ResolveEngine(SqlEngine? engine)
    {
        if (engine is not null)
        {
            return engine.Value;
        }

        var settings = _settingsStore.Load();
        return settings.Databases.ActiveSqlEngine ?? SqlEngine.Mysql;
    }

    private static string NormalizeName(string value)
    {
        var trimmed = value.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return string.Empty;
        }

        return new string(trimmed.Select(ch => char.IsLetterOrDigit(ch) || ch is '_' ? ch : '_').ToArray());
    }
}
