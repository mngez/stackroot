using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Stackroot.Cli;
using Stackroot.Core.Abstractions;
using Stackroot.Engine;

return StackrootCliProgram.Run(args);

internal static class StackrootCliProgram
{
    public static int Run(string[] args)
    {
        try
        {
            if (args.Length == 0 || IsHelp(args[0]))
            {
                PrintHelp();
                return args.Length == 0 ? 1 : 0;
            }

            if (args[0] is "--version" or "-v" or "version")
            {
                var ver = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
                Console.WriteLine(ver);
                return 0;
            }

            var services = new ServiceCollection();
            services.AddStackrootEngineCore();

            using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true
            });

            return args[0].ToLowerInvariant() switch
            {
                "migrate" => RunMigrate(args[1..], provider),
                "settings-check" => RunSettingsCheck(args[1..], provider),
                "health" => RunHealth(args[1..], provider),
                "dns" => DnsCliCommands.Run(args[1..], provider),
                _ => UnknownCommand(args[0])
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static int RunMigrate(string[] args, ServiceProvider provider)
    {
        if (args.Any(IsHelp))
        {
            Console.WriteLine("Usage: stackroot migrate [--json]");
            return 0;
        }

        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var report = StackrootEngineServiceCollectionExtensions.RunDataMigrations(provider, allowRepeat: true);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                hasChanges = report.HasChanges,
                changeCount = report.Changes.Count
            }));
            return 0;
        }

        Console.WriteLine(report.HasChanges
            ? $"Migration complete ({report.Changes.Count} change(s))."
            : "Migration complete (no changes).");
        return 0;
    }

    private static int RunSettingsCheck(string[] args, ServiceProvider provider)
    {
        if (args.Any(IsHelp))
        {
            Console.WriteLine("Usage: stackroot settings-check [--json]");
            return 0;
        }

        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var ok = StackrootEngineServiceCollectionExtensions.TryValidateSettings(provider, out var message);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { ok, message }));
            return ok ? 0 : 2;
        }

        Console.WriteLine(message);
        return ok ? 0 : 2;
    }

    private static int RunHealth(string[] args, ServiceProvider provider)
    {
        if (args.Any(IsHelp))
        {
            Console.WriteLine("Usage: stackroot health [--migrate] [--json]");
            return 0;
        }

        var runMigrate = args.Contains("--migrate", StringComparer.OrdinalIgnoreCase);
        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var paths = provider.GetRequiredService<StackrootPaths>();
        var settingsOk = StackrootEngineServiceCollectionExtensions.TryValidateSettings(provider, out var settingsMessage);

        int? migrationChanges = null;
        if (runMigrate)
        {
            var migrationReport = StackrootEngineServiceCollectionExtensions.RunDataMigrations(provider, allowRepeat: true);
            migrationChanges = migrationReport.Changes.Count;
        }

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                ok = settingsOk,
                dataRoot = paths.DataRoot,
                runtimeRoot = paths.RuntimeRoot,
                settings = settingsMessage,
                migrationChanges
            }));
            return settingsOk ? 0 : 2;
        }

        Console.WriteLine($"dataRoot={paths.DataRoot}");
        Console.WriteLine($"runtimeRoot={paths.RuntimeRoot}");
        Console.WriteLine($"settings={settingsMessage}");
        if (migrationChanges is int count)
        {
            Console.WriteLine(count > 0 ? $"migrations={count} change(s)" : "migrations=ok");
        }

        Console.WriteLine(DiagnosticsCounters.FormatSummary());
        return settingsOk ? 0 : 2;
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"Unknown command: {command}");
        PrintHelp();
        return 1;
    }

    private static bool IsHelp(string command)
        => command is "-h" or "--help" or "help";

    private static void PrintHelp()
    {
        Console.WriteLine("""
            Stackroot CLI (headless)

            Usage:
              stackroot migrate [--json]             Run JSON data migrations
              stackroot settings-check [--json]      Validate settings.json
              stackroot health [--migrate] [--json]  Read-only settings + paths health check
              stackroot dns serve                    Run local dev DNS (from settings + sites)
              stackroot dns probe HOST               Test an A-record query against 127.0.0.1:53
              stackroot dns cleanup                  Remove Stackroot NRPT dev-DNS routing rules
              stackroot --version                    Print CLI version
              stackroot help                         Show this help
            """);
    }
}
