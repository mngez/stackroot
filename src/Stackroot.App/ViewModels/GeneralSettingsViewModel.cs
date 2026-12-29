using System.IO;
using System.Windows.Forms;
using System.Windows.Threading;
using Stackroot.App.Commands;
using Stackroot.App.Helpers;
using Stackroot.App.Localization;
using Stackroot.App.Services;
using Stackroot.Core.Abstractions;
using Stackroot.Core.IO;
using Stackroot.Core.AdminTools;
using Stackroot.Core.Settings;
using Stackroot.Core.Nginx;
using Stackroot.Core.Sites.Management;
using Stackroot.Core.Windows;

namespace Stackroot.App.ViewModels;

public sealed class GeneralSettingsViewModel : ViewModelBase, IDisposable
{
    private readonly SettingsStore _settingsStore;
    private readonly SiteManager _siteManager;
    private readonly StackrootBinManager _binManager;
    private readonly AppDomainConfigWriter _appDomainConfigWriter;
    private readonly SessionActivityReporter _activity;
    private readonly SettingsLoadState _settingsLoadState;
    private readonly ShellViewModel _shell;
    private readonly DispatcherTimer _autoSaveTimer;
    private readonly SemaphoreSlim _saveSync = new(1, 1);
    private int _saveVersion;
    private bool _suppressAutoSave;
    private bool _isTrustingSsl;
    private string _wwwPath = string.Empty;
    private string _defaultWwwPath = string.Empty;
    private string _appDomain = string.Empty;
    private PreferredEditor _preferredEditor = PreferredEditor.System;
    private string _customEditorPath = string.Empty;
    private CloseBehavior _closeBehavior = CloseBehavior.Background;
    private int _logRetentionDays = 30;
    private bool _addBinToPath;
    private bool _thumbnailsEnabled;
    private bool _shellMetricsEnabled = true;
    private int _shellMetricsCpuRefreshSeconds = ShellMetricsDefaults.CpuRefreshSeconds;
    private bool _launchAtStartup;
    private bool _trustSslCaMachineWide;
    private string _backupsPath = string.Empty;
    private string _language = "en";
    private string _statusMessage = string.Empty;
    private bool _showCorruptedSettingsBanner;
    private string _corruptedSettingsBannerText = string.Empty;

    public bool ShowCorruptedSettingsBanner
    {
        get => _showCorruptedSettingsBanner;
        private set => SetProperty(ref _showCorruptedSettingsBanner, value);
    }

    public string CorruptedSettingsBannerText
    {
        get => _corruptedSettingsBannerText;
        private set => SetProperty(ref _corruptedSettingsBannerText, value);
    }

    public bool ShowRestoreBackupButton
    {
        get => _showRestoreBackupButton;
        private set => SetProperty(ref _showRestoreBackupButton, value);
    }

    private bool _showRestoreBackupButton;

    public GeneralSettingsViewModel(
        SettingsStore settingsStore,
        SiteManager siteManager,
        StackrootBinManager binManager,
        AppDomainConfigWriter appDomainConfigWriter,
        SessionActivityReporter activity,
        SettingsLoadState settingsLoadState,
        ShellViewModel shell)
    {
        _settingsStore = settingsStore;
        _siteManager = siteManager;
        _binManager = binManager;
        _appDomainConfigWriter = appDomainConfigWriter;
        _activity = activity;
        _settingsLoadState = settingsLoadState;
        _shell = shell;
        ShowCorruptedSettingsBanner = settingsLoadState.ShowCorruptedSettingsBanner;
        CorruptedSettingsBannerText = settingsLoadState.CorruptedSettingsBannerText;
        ShowRestoreBackupButton = settingsLoadState.ShowRestoreBackupButton;
        TrustSslCommand = new RelayCommand(_ => _ = TrustSslAsync(), _ => !IsTrustingSsl);
        CleanupSslTrustCommand = new RelayCommand(_ => _ = CleanupSslTrustAsync(), _ => !IsTrustingSsl);
        BrowseWwwCommand = new RelayCommand(_ => BrowseWww());
        BrowseBackupsPathCommand = new RelayCommand(_ => BrowseBackupsPath());
        UseDefaultBackupsPathCommand = new RelayCommand(_ => BackupsPath = string.Empty);
        BrowseEditorCommand = new RelayCommand(_ => BrowseEditor(), _ => PreferredEditor == PreferredEditor.Custom);
        UseDefaultWwwCommand = new RelayCommand(_ => WwwPath = string.Empty);
        RestoreFromBackupCommand = new RelayCommand(_ => _ = RestoreFromBackupAsync(), _ => ShowRestoreBackupButton);

        _autoSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _autoSaveTimer.Tick += (_, _) =>
        {
            _autoSaveTimer.Stop();
            Save();
        };

        Reload();
    }

    public RelayCommand TrustSslCommand { get; }
    public RelayCommand CleanupSslTrustCommand { get; }
    public RelayCommand BrowseWwwCommand { get; }
    public RelayCommand BrowseBackupsPathCommand { get; }
    public RelayCommand UseDefaultBackupsPathCommand { get; }
    public RelayCommand BrowseEditorCommand { get; }
    public RelayCommand UseDefaultWwwCommand { get; }
    public RelayCommand RestoreFromBackupCommand { get; }

    public IReadOnlyList<EditorOptionViewModel> EditorOptions { get; } =
    [
        new(PreferredEditor.System, "Windows default"),
        new(PreferredEditor.Vscode, "Visual Studio Code"),
        new(PreferredEditor.Cursor, "Cursor"),
        new(PreferredEditor.NotepadPlusPlus, "Notepad++"),
        new(PreferredEditor.Custom, "Custom executable…")
    ];

    public bool ShowCustomEditorPath => PreferredEditor == PreferredEditor.Custom;

    public string WwwPath
    {
        get => _wwwPath;
        set
        {
            if (SetProperty(ref _wwwPath, value))
            {
                ScheduleAutoSave();
            }
        }
    }

    public string DefaultWwwPath
    {
        get => _defaultWwwPath;
        private set => SetProperty(ref _defaultWwwPath, value);
    }

    public string BackupsPath
    {
        get => _backupsPath;
        set
        {
            if (SetProperty(ref _backupsPath, value))
            {
                ScheduleAutoSave();
            }
        }
    }

    public string DefaultBackupsPath =>
        StackrootPathResolver.DefaultBackupsRoot(StackrootPathResolver.Resolve(ensureDirectories: false).DataRoot);

    public string AppDomain
    {
        get => _appDomain;
        set
        {
            if (SetProperty(ref _appDomain, value))
            {
                ScheduleAutoSave();
            }
        }
    }

    public PreferredEditor PreferredEditor
    {
        get => _preferredEditor;
        set
        {
            if (SetProperty(ref _preferredEditor, value))
            {
                RaisePropertyChanged(nameof(ShowCustomEditorPath));
                BrowseEditorCommand.RaiseCanExecuteChanged();
                Save();
            }
        }
    }

    public string CustomEditorPath
    {
        get => _customEditorPath;
        set
        {
            if (SetProperty(ref _customEditorPath, value))
            {
                ScheduleAutoSave();
            }
        }
    }

    public CloseBehavior CloseBehavior
    {
        get => _closeBehavior;
        set
        {
            if (SetProperty(ref _closeBehavior, value))
            {
                Save();
            }
        }
    }

    public int LogRetentionDays
    {
        get => _logRetentionDays;
        set
        {
            if (SetProperty(ref _logRetentionDays, value))
            {
                ScheduleAutoSave();
            }
        }
    }

    public bool LaunchAtStartup
    {
        get => _launchAtStartup;
        set
        {
            if (SetProperty(ref _launchAtStartup, value) && !_suppressAutoSave)
            {
                Save();
                _ = Task.Run(() => ApplyStartupSetting(value));
            }
        }
    }

    public bool AddBinToPath
    {
        get => _addBinToPath;
        set
        {
            if (SetProperty(ref _addBinToPath, value))
            {
                Save();
            }
        }
    }

    public bool ThumbnailsEnabled
    {
        get => _thumbnailsEnabled;
        set
        {
            if (SetProperty(ref _thumbnailsEnabled, value))
            {
                Save();
            }
        }
    }

    public bool TrustSslCaMachineWide
    {
        get => _trustSslCaMachineWide;
        set
        {
            if (SetProperty(ref _trustSslCaMachineWide, value))
            {
                Save();
            }
        }
    }

    public bool ShellMetricsEnabled
    {
        get => _shellMetricsEnabled;
        set
        {
            if (SetProperty(ref _shellMetricsEnabled, value))
            {
                RaisePropertyChanged(nameof(ShowShellMetricsCpuRefresh));
                Save();
            }
        }
    }

    public bool ShowShellMetricsCpuRefresh => ShellMetricsEnabled;

    public int ShellMetricsCpuRefreshSeconds
    {
        get => _shellMetricsCpuRefreshSeconds;
        set
        {
            if (SetProperty(ref _shellMetricsCpuRefreshSeconds, value))
            {
                RaisePropertyChanged(nameof(ShellMetricsCpuRefreshHint));
                ScheduleAutoSave();
            }
        }
    }

    public string ShellMetricsCpuRefreshHint =>
        $"CPU refresh every {ShellMetricsDefaults.ClampCpuRefreshSeconds(ShellMetricsCpuRefreshSeconds)}s ({ShellMetricsDefaults.MinCpuRefreshSeconds}-{ShellMetricsDefaults.MaxCpuRefreshSeconds}). RAM updates every 30s.";

    public IReadOnlyList<LanguageOption> AvailableLanguages => LocalizationManager.AvailableLanguages;

    public string Language
    {
        get => _language;
        set
        {
            if (SetProperty(ref _language, value))
            {
                LocalizationManager.Apply(value);
                Save();
            }
        }
    }

    public string BinPathPreview => Path.Combine(StackrootPathResolver.Resolve(ensureDirectories: false).RuntimeRoot, "bin");

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public bool IsTrustingSsl
    {
        get => _isTrustingSsl;
        private set
        {
            if (SetProperty(ref _isTrustingSsl, value))
            {
                TrustSslCommand.RaiseCanExecuteChanged();
                CleanupSslTrustCommand.RaiseCanExecuteChanged();
            }
        }
    }

    private void Reload()
    {
        _suppressAutoSave = true;
        try
        {
            var settings = _settingsStore.Load();
            WwwPath = settings.General.WwwPath ?? string.Empty;
            DefaultWwwPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "www");
            BackupsPath = settings.General.BackupsPath ?? string.Empty;
            AppDomain = settings.General.AppDomain ?? "stackroot.test";
            PreferredEditor = settings.General.PreferredEditor ?? PreferredEditor.System;
            CustomEditorPath = settings.General.CustomEditorPath ?? string.Empty;
            CloseBehavior = settings.General.CloseBehavior ?? CloseBehavior.Ask;
            LogRetentionDays = settings.General.LogRetentionDays ?? 30;
            AddBinToPath = settings.General.AddBinToPath ?? false;
            ThumbnailsEnabled = settings.General.ThumbnailsEnabled ?? false;
            ShellMetricsEnabled = settings.General.ShellMetricsEnabled ?? true;
            ShellMetricsCpuRefreshSeconds = settings.General.ShellMetricsCpuRefreshSeconds
                ?? ShellMetricsDefaults.CpuRefreshSeconds;
            LaunchAtStartup = settings.General.LaunchAtStartup ?? false;
            TrustSslCaMachineWide = settings.General.TrustSslCaMachineWide ?? false;
            _language = settings.General.Language ?? "en";
            RaisePropertyChanged(nameof(Language));
            StatusMessage = string.Empty;
        }
        finally
        {
            _suppressAutoSave = false;
        }
    }

    private void ScheduleAutoSave()
    {
        if (_suppressAutoSave)
        {
            return;
        }

        _autoSaveTimer.Stop();
        _autoSaveTimer.Start();
    }

    private void Save()
    {
        if (_suppressAutoSave || _settingsStore.PersistenceBlocked)
        {
            return;
        }

        var settings = BuildGeneralSettingsSnapshot();
        var version = Interlocked.Increment(ref _saveVersion);
        _ = SaveAsync(settings, version);
    }

    private GeneralSettings BuildGeneralSettingsSnapshot() => new()
    {
        WwwPath = string.IsNullOrWhiteSpace(WwwPath) ? null : WwwPath.Trim(),
        BackupsPath = string.IsNullOrWhiteSpace(BackupsPath) ? null : BackupsPath.Trim(),
        AppDomain = string.IsNullOrWhiteSpace(AppDomain) ? "stackroot.test" : AppDomain.Trim(),
        PreferredEditor = PreferredEditor,
        CustomEditorPath = PreferredEditor == PreferredEditor.Custom && !string.IsNullOrWhiteSpace(CustomEditorPath)
            ? CustomEditorPath.Trim()
            : null,
        CloseBehavior = CloseBehavior,
        LogRetentionDays = LogRetentionDays < 0 ? 0 : LogRetentionDays,
        AddBinToPath = AddBinToPath,
        ThumbnailsEnabled = ThumbnailsEnabled,
        ShellMetricsEnabled = ShellMetricsEnabled,
        ShellMetricsCpuRefreshSeconds = ShellMetricsDefaults.ClampCpuRefreshSeconds(ShellMetricsCpuRefreshSeconds),
        LaunchAtStartup = LaunchAtStartup,
        TrustSslCaMachineWide = TrustSslCaMachineWide,
        Language = _language
    };

    private async Task SaveAsync(GeneralSettings settings, int version)
    {
        await _saveSync.WaitAsync().ConfigureAwait(false);
        try
        {
            if (version < Volatile.Read(ref _saveVersion))
            {
                return;
            }

            await Task.Run(() =>
            {
                _settingsStore.UpdateGeneral(settings);
                _appDomainConfigWriter.Write();
            }).ConfigureAwait(false);

            await _binManager.SyncStackrootBinAsync().ConfigureAwait(false);

            if (version == Volatile.Read(ref _saveVersion))
            {
                await RunOnUiAsync(() =>
                {
                    StatusMessage = "Saved";
                    _activity.LogInfo("Settings", SessionActivityMessages.GeneralSettingsSaved());
                    _shell.ApplyHeaderMetricsFromSettings();
                }).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            await RunOnUiAsync(() =>
            {
                StatusMessage = $"Save failed: {ex.Message}";
                _activity.LogError("Settings", StatusMessage);
            }).ConfigureAwait(false);
        }
        finally
        {
            _saveSync.Release();
        }
    }

    private async Task RestoreFromBackupAsync()
    {
        if (!ShowRestoreBackupButton)
        {
            return;
        }

        await RunOnUiAsync(() => StatusMessage = "Restoring settings from backup…").ConfigureAwait(false);
        var restored = await Task.Run(() =>
            _settingsStore.TryRestoreFromLatestBackup(out var error) ? null : error).ConfigureAwait(false);
        await RunOnUiAsync(() =>
        {
            if (restored is not null)
            {
                StatusMessage = $"Restore failed: {restored}";
                _activity.LogError("Settings", StatusMessage);
                return;
            }

            _settingsLoadState.MarkRestoredSuccessfully();
            ShowCorruptedSettingsBanner = false;
            ShowRestoreBackupButton = false;
            CorruptedSettingsBannerText = string.Empty;
            _suppressAutoSave = true;
            try
            {
                Reload();
            }
            finally
            {
                _suppressAutoSave = false;
            }

            StatusMessage = "Settings restored from backup.";
            _activity.LogSuccess("Settings", StatusMessage);
            _shell.ApplyHeaderMetricsFromSettings();
        }).ConfigureAwait(false);
    }

    private void BrowseWww()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Select WWW folder",
            UseDescriptionForTitle = true,
            SelectedPath = string.IsNullOrWhiteSpace(WwwPath) ? DefaultWwwPath : WwwPath
        };

        if (dialog.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            WwwPath = dialog.SelectedPath;
        }
    }

    private void BrowseBackupsPath()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Select site backups folder",
            UseDescriptionForTitle = true,
            SelectedPath = string.IsNullOrWhiteSpace(BackupsPath) ? DefaultBackupsPath : BackupsPath
        };

        if (dialog.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            BackupsPath = dialog.SelectedPath;
        }
    }

    private void BrowseEditor()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Select editor executable",
            Filter = "Executables (*.exe)|*.exe|All files (*.*)|*.*",
            FileName = string.IsNullOrWhiteSpace(CustomEditorPath) ? string.Empty : Path.GetFileName(CustomEditorPath),
            InitialDirectory = string.IsNullOrWhiteSpace(CustomEditorPath)
                ? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
                : Path.GetDirectoryName(CustomEditorPath)
        };

        if (dialog.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.FileName))
        {
            CustomEditorPath = dialog.FileName;
        }
    }

    private async Task TrustSslAsync()
    {
        await RunSslTrustActionAsync(_siteManager.TrustDevSslCertificate).ConfigureAwait(false);
    }

    private async Task CleanupSslTrustAsync()
    {
        await RunSslTrustActionAsync(_siteManager.CleanupStaleLocalCaTrust).ConfigureAwait(false);
    }

    private async Task RunSslTrustActionAsync(Func<DevSslTrustResult> action)
    {
        if (IsTrustingSsl)
        {
            return;
        }

        IsTrustingSsl = true;
        try
        {
            var result = await Task.Run(action).ConfigureAwait(false);
            await RunOnUiAsync(() =>
            {
                StatusMessage = SessionActivityMessages.SslCertificateTrust(result.Ok, result.Message);
                if (result.Ok)
                {
                    _activity.LogSuccess("Settings", StatusMessage);
                }
                else
                {
                    _activity.LogError("Settings", StatusMessage);
                }
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await RunOnUiAsync(() =>
            {
                StatusMessage = ex.Message;
                _activity.LogError("Settings", StatusMessage);
            }).ConfigureAwait(false);
        }
        finally
        {
            await RunOnUiAsync(() => IsTrustingSsl = false).ConfigureAwait(false);
        }
    }

    private static Task RunOnUiAsync(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return dispatcher.InvokeAsync(action, DispatcherPriority.Background).Task;
    }

    private static void ApplyStartupSetting(bool enable)
    {
        var startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        var shortcutPath = Path.Combine(startupDir, "Stackroot.lnk");

        if (enable)
        {
            var exePath = ResolveStartupLauncherExecutable();
            if (exePath is not null)
            {
                try { CreateShortcut(exePath, shortcutPath); } catch { }
            }
        }
        else
        {
            try { File.Delete(shortcutPath); } catch { }
        }
    }

    private static string? ResolveStartupLauncherExecutable()
    {
        // In versioned installs (%LOCALAPPDATA%\Programs\Stackroot\app\<ver>\Stackroot.exe),
        // point the startup shortcut at the root pinned Stackroot.exe so updates don't break it.
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            var versionDir = Path.GetDirectoryName(processPath);
            var appDir = versionDir is not null ? Path.GetDirectoryName(versionDir) : null;
            var installRoot = appDir is not null ? Path.GetDirectoryName(appDir) : null;
            if (!string.IsNullOrWhiteSpace(installRoot)
                && string.Equals(Path.GetFileName(appDir), "app", StringComparison.OrdinalIgnoreCase))
            {
                var pinnedLauncher = Path.Combine(installRoot, "Stackroot.exe");
                var currentVersionFile = Path.Combine(installRoot, "current.txt");
                if (File.Exists(pinnedLauncher) && File.Exists(currentVersionFile))
                {
                    return pinnedLauncher;
                }
            }
        }

        return processPath;
    }

    private static void CreateShortcut(string targetPath, string shortcutPath)
    {
        var escapedShortcut = shortcutPath.Replace("'", "''", StringComparison.Ordinal);
        var escapedTarget = targetPath.Replace("'", "''", StringComparison.Ordinal);
        var script = $"$WshShell = New-Object -ComObject WScript.Shell; $Shortcut = $WshShell.CreateShortcut('{escapedShortcut}'); $Shortcut.TargetPath = '{escapedTarget}'; $Shortcut.Save()";
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(script);
        using var process = System.Diagnostics.Process.Start(psi);
        process?.WaitForExit(3000);
    }

    public void Dispose()
    {
        if (_autoSaveTimer.IsEnabled)
        {
            _autoSaveTimer.Stop();
            Save();
        }
    }
}

public sealed record EditorOptionViewModel(PreferredEditor Id, string Label);
