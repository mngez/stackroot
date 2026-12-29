using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Stackroot.Launcher;

internal static class Program
{
    private const string CurrentVersionFileName = "current.txt";
    private const string AppFolderName = "app";
    private const string AppExecutableName = "Stackroot.exe";
    private static readonly Regex SafeVersionRegex = new(
        @"^[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?(?:-[0-9A-Za-z.-]+)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [STAThread]
    private static int Main()
    {
        // Reads current.txt and starts app\{version}\Stackroot.exe. Setup must keep the
        // install root free of legacy 0.2 self-contained runtime files (hostfxr.dll, etc.).
        var installRoot = ResolveInstallRoot();

        var currentFile = Path.Combine(installRoot, CurrentVersionFileName);
        if (!File.Exists(currentFile))
        {
            NativeMessageBox.ShowError(
                $"Missing {CurrentVersionFileName} in the install folder.\n\nReinstall Stackroot from the latest installer.");
            return 1;
        }

        string version;
        try
        {
            version = File.ReadAllText(currentFile).Trim();
        }
        catch (Exception ex)
        {
            NativeMessageBox.ShowError(
                $"Could not read {CurrentVersionFileName}:\n{ex.Message}\n\nReinstall Stackroot from the latest installer.");
            return 1;
        }

        if (string.IsNullOrWhiteSpace(version) || !SafeVersionRegex.IsMatch(version))
        {
            NativeMessageBox.ShowError(
                $"{CurrentVersionFileName} is empty or invalid ('{version}').\n\nReinstall Stackroot from the latest installer.");
            return 1;
        }

        var appRootFull = Path.GetFullPath(Path.Combine(installRoot, AppFolderName))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var appDir = Path.GetFullPath(Path.Combine(installRoot, AppFolderName, version));
        var appExe = Path.GetFullPath(Path.Combine(appDir, AppExecutableName));

        if (!appExe.StartsWith(appRootFull, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(Environment.ProcessPath)
                && string.Equals(appExe, Path.GetFullPath(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase)))
        {
            NativeMessageBox.ShowError(
                $"Invalid target path in {CurrentVersionFileName}.\n\nReinstall Stackroot from the latest installer.");
            return 1;
        }

        if (!File.Exists(appExe))
        {
            NativeMessageBox.ShowError(
                $"App not found for version {version}:\n{appExe}\n\nReinstall or run the Stackroot updater.");
            return 1;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = appExe,
                WorkingDirectory = appDir,
                UseShellExecute = false
            };

            foreach (var arg in Environment.GetCommandLineArgs().Skip(1))
            {
                startInfo.ArgumentList.Add(arg);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                NativeMessageBox.ShowError("Stackroot could not start the application process.");
                return 1;
            }

            CleanupOldVersions(installRoot, version);
            return 0;
        }
        catch (Exception ex)
        {
            NativeMessageBox.ShowError($"Failed to start Stackroot:\n{ex.Message}");
            return 1;
        }
    }

    private static string ResolveInstallRoot()
    {
        var exePath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            return Path.GetDirectoryName(exePath)!;
        }

        return AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static void CleanupOldVersions(string installRoot, string currentVersion)
    {
        var appRoot = Path.Combine(installRoot, AppFolderName);
        if (!Directory.Exists(appRoot))
        {
            return;
        }

        foreach (var dir in Directory.EnumerateDirectories(appRoot))
        {
            var dirName = Path.GetFileName(dir);
            if (string.Equals(dirName, currentVersion, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            TryDeleteDirectoryWithRetries(dir);
        }
    }

    private static void TryDeleteDirectoryWithRetries(string directoryPath)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Directory.Delete(directoryPath, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(250);
            }
            catch (UnauthorizedAccessException) when (attempt < 2)
            {
                Thread.Sleep(250);
            }
            catch
            {
                return;
            }
        }
    }
}
