using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;

using System.Windows.Input;
using System.Windows.Threading;

using Microsoft.Extensions.DependencyInjection;

using Stackroot.App.Commands;

using Stackroot.App.Helpers;

using Stackroot.App.Localization;

using Stackroot.App.Scheduling;

using Stackroot.App.Services;

using StackrootPaths = Stackroot.Core.Abstractions.StackrootPaths;

using Stackroot.App.Views;

using IDiagnosticsReporter = Stackroot.Core.Abstractions.IDiagnosticsReporter;

using Stackroot.Core.Catalog;

using Stackroot.Core.Databases;

using Stackroot.Core.Node;

using SqlEngine = Stackroot.Core.Abstractions.SqlEngine;

using Stackroot.Core.Settings;

using Stackroot.Core.Sites;

using Stackroot.Core.Sites.Management;

using Stackroot.Core.Sites.Models;

using Stackroot.Core.Sites.Persistence;

using Stackroot.Core.Supervisor;

using Stackroot.Core.IO;

using Stackroot.Core.Windows;

using PackageType = Stackroot.Core.Abstractions.PackageType;



namespace Stackroot.App.ViewModels;



public sealed class SitesViewModel : ViewModelBase, IDisposable

{

    private readonly SiteManager _siteManager;

    private readonly SettingsStore _settingsStore;

    private readonly HostsFileEditor _hostsFileEditor;

    private readonly PackageCatalogStore _catalogStore;

    private readonly InstallRegistryStore _registryStore;

    private readonly DatabaseManager _databaseManager;

    private readonly IReadOnlyList<SiteTemplateDefinition> _templates;

    private readonly IServiceProvider _services;

    private readonly NginxWebStackRebuilder _nginxWebStackRebuilder;

    private readonly GlobalProcessManager _processManager;

    private readonly TaskSchedulerService _scheduler;

    private readonly SiteBackupService _backupService;

    private readonly SiteRestoreService _restoreService;

    private readonly Services.SiteBackupTracker _backupTracker;

    private readonly StackrootPaths _paths;

    private readonly IDiagnosticsReporter _diagnostics;

    private readonly SessionActivityReporter _activity;

    private readonly BackgroundAlertService _alertService;

    private readonly SiteStore _siteStore;

    private readonly SitesLoadState _sitesLoadState;

    private bool _isRebuildingNginx;
    private bool _isInitialLoading = true;
    private int _reloadVersion;
    private string? _lastSnapshotFingerprint;
    private DateTimeOffset _lastNodeVersionsSyncAt = DateTimeOffset.MinValue;
    private int _nodeSyncInFlight;
    private EventHandler<CriticalOperationEventArgs>? _operationStartedHandler;
    private EventHandler<CriticalOperationEventArgs>? _operationEndedHandler;

    private string _wwwPath = string.Empty;

    private string _errorMessage = string.Empty;

    private string _warningMessage = string.Empty;



    public SitesViewModel(

        SiteManager siteManager,

        SettingsStore settingsStore,

        HostsFileEditor hostsFileEditor,

        PackageCatalogStore catalogStore,

        InstallRegistryStore registryStore,

        DatabaseManager databaseManager,

        IReadOnlyList<SiteTemplateDefinition> templates,

        IServiceProvider services,

        NginxWebStackRebuilder nginxWebStackRebuilder,

        GlobalProcessManager processManager,

        TaskSchedulerService scheduler,

        SiteBackupService backupService,

        SiteRestoreService restoreService,

        Services.SiteBackupTracker backupTracker,

        StackrootPaths paths,

        IDiagnosticsReporter diagnostics,

        SessionActivityReporter activity,

        BackgroundAlertService alertService,

        SiteStore siteStore,

        SitesLoadState sitesLoadState)

    {

        _siteManager = siteManager;

        _settingsStore = settingsStore;

        _hostsFileEditor = hostsFileEditor;

        _catalogStore = catalogStore;

        _registryStore = registryStore;

        _databaseManager = databaseManager;

        _templates = templates;

        _services = services;

        _nginxWebStackRebuilder = nginxWebStackRebuilder;

        _processManager = processManager;

        _scheduler = scheduler;

        _backupService = backupService;

        _restoreService = restoreService;

        _backupTracker = backupTracker;

        _paths = paths;

        _diagnostics = diagnostics;
        _activity = activity;
        _alertService = alertService;
        _siteStore = siteStore;
        _sitesLoadState = sitesLoadState;

        SyncCorruptedSitesBannerState();
        RestoreSitesFromBackupCommand = new RelayCommand(_ => _ = RestoreSitesFromBackupAsync(), _ => ShowRestoreSitesBackupButton);



        PhpVersions = new ObservableCollection<PhpVersionOptionViewModel>();
        NodeVersions = new ObservableCollection<NodeVersionOptionViewModel>();

        Groups = new ObservableCollection<SiteGroupViewModel>();



        OpenAddSiteCommand = new RelayCommand(_ => OpenAddSiteDialog());

        ImportSiteCommand = new RelayCommand(_ => ImportSite());

        OpenSettingsCommand = new RelayCommand(_ => OpenSitesSettingsDialog());

        OpenHostsCommand = new RelayCommand(_ => OpenHostsFile());

        RefreshCommand = new RelayCommand(_ => Reload(force: true));

        RebuildNginxCommand = new RelayCommand(_ => _ = RebuildNginxAsync(), _ => !IsRebuildingNginx);

        DismissErrorCommand = new RelayCommand(_ => ErrorMessage = string.Empty);

        DismissWarningCommand = new RelayCommand(_ => WarningMessage = string.Empty);

        _operationStartedHandler = (_, args) =>
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
                FindRow(args.SiteId)?.SetBackingUp(true);
            else
                dispatcher.BeginInvoke(() => FindRow(args.SiteId)?.SetBackingUp(true));
        };

        _operationEndedHandler = (_, args) =>
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
                FindRow(args.SiteId)?.SetBackingUp(false);
            else
                dispatcher.BeginInvoke(() => FindRow(args.SiteId)?.SetBackingUp(false));
        };

        _backupTracker.OperationStarted += _operationStartedHandler;
        _backupTracker.OperationEnded += _operationEndedHandler;



        SyncPhpVersions();
        NodeVersions.Add(new NodeVersionOptionViewModel("none", "None"));
        _ = SyncNodeVersionsAsync(force: true);

        Reload(force: true);

    }

    public void SyncOnPageVisible()
    {
        SyncCorruptedSitesBannerState();
        SyncPhpVersions();
        _ = SyncNodeVersionsAsync(force: false);

        if (IsInitialLoading)
        {
            return;
        }

        _ = ReloadAsync(force: false);
    }

    private void SyncCorruptedSitesBannerState()
    {
        ShowCorruptedSitesBanner = _sitesLoadState.ShowCorruptedSitesBanner;
        CorruptedSitesBannerText = _sitesLoadState.CorruptedSitesBannerText;
        ShowRestoreSitesBackupButton = _sitesLoadState.ShowRestoreBackupButton;
        RestoreSitesFromBackupCommand?.RaiseCanExecuteChanged();
    }

    public void Dispose()
    {
        _backupTracker.OperationStarted -= _operationStartedHandler;
        _backupTracker.OperationEnded -= _operationEndedHandler;
    }


    public ObservableCollection<PhpVersionOptionViewModel> PhpVersions { get; }
    public ObservableCollection<NodeVersionOptionViewModel> NodeVersions { get; }

    public ObservableCollection<SiteGroupViewModel> Groups { get; }



    public ICommand OpenAddSiteCommand { get; }

    public ICommand ImportSiteCommand { get; }

    public ICommand OpenSettingsCommand { get; }

    public ICommand OpenHostsCommand { get; }

    public ICommand RefreshCommand { get; }

    public RelayCommand RebuildNginxCommand { get; }

    public ICommand DismissErrorCommand { get; }

    public ICommand DismissWarningCommand { get; }

    public RelayCommand RestoreSitesFromBackupCommand { get; }



    public bool ShowCorruptedSitesBanner
    {
        get => _showCorruptedSitesBanner;
        private set => SetProperty(ref _showCorruptedSitesBanner, value);
    }

    private bool _showCorruptedSitesBanner;

    public string CorruptedSitesBannerText
    {
        get => _corruptedSitesBannerText;
        private set => SetProperty(ref _corruptedSitesBannerText, value);
    }

    private string _corruptedSitesBannerText = string.Empty;

    public bool ShowRestoreSitesBackupButton
    {
        get => _showRestoreSitesBackupButton;
        private set => SetProperty(ref _showRestoreSitesBackupButton, value);
    }

    private bool _showRestoreSitesBackupButton;

    private async Task RestoreSitesFromBackupAsync()
    {
        if (!ShowRestoreSitesBackupButton)
        {
            return;
        }

        var restoreError = await Task.Run(() =>
            _siteStore.TryRestoreFromLatestBackup(out var error) ? null : error).ConfigureAwait(false);

        await RunOnUiAsync(() =>
        {
            if (restoreError is not null)
            {
                ErrorMessage = $"Restore failed: {restoreError}";
                _activity.LogError("Sites", ErrorMessage);
                return;
            }

            _sitesLoadState.MarkRestoredSuccessfully();
            ShowCorruptedSitesBanner = false;
            ShowRestoreSitesBackupButton = false;
            CorruptedSitesBannerText = string.Empty;
            Reload();
        }).ConfigureAwait(false);
    }



    public string WwwPath

    {

        get => _wwwPath;

        private set => SetProperty(ref _wwwPath, value);

    }



    public string ErrorMessage

    {

        get => _errorMessage;

        set

        {

            if (SetProperty(ref _errorMessage, value))

            {

                RaisePropertyChanged(nameof(HasError));

            }

        }

    }



    public string WarningMessage

    {

        get => _warningMessage;

        set

        {

            if (SetProperty(ref _warningMessage, value))

            {

                RaisePropertyChanged(nameof(HasWarning));

            }

        }

    }



    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool HasWarning => !string.IsNullOrWhiteSpace(WarningMessage);

    public bool HasSites => Groups.Sum(group => group.Sites.Count) > 0;

    public bool IsInitialLoading
    {
        get => _isInitialLoading;
        private set
        {
            if (SetProperty(ref _isInitialLoading, value))
            {
                RaisePropertyChanged(nameof(ShowEmptyState));
            }
        }
    }

    public bool ShowEmptyState => !IsInitialLoading && !HasSites;

    public bool IsRebuildingNginx
    {
        get => _isRebuildingNginx;
        private set
        {
            if (SetProperty(ref _isRebuildingNginx, value))
            {
                RebuildNginxCommand.RaiseCanExecuteChanged();
            }
        }
    }



    public void Reload() => Reload(force: true);

    public void Reload(bool force)
    {
        if (force)
        {
            SyncCorruptedSitesBannerState();
            SyncPhpVersions();
            _ = SyncNodeVersionsAsync(force: true);
        }

        _ = ReloadAsync(force);

        RefreshShellNav();
    }

    private void RefreshShellNav()
    {
        try
        {
            var shell = _services.GetRequiredService<ShellViewModel>();
            shell.RefreshSiteNavFromStore(_siteManager);
        }
        catch { /* non-critical */ }
    }

    private async Task ReloadAsync(bool force)
    {
        var version = Interlocked.Increment(ref _reloadVersion);
        var previousFingerprint = force ? null : Volatile.Read(ref _lastSnapshotFingerprint);
        try
        {
            var snapshot = await Task.Run(() => BuildReloadSnapshot(previousFingerprint, force)).ConfigureAwait(false);
            if (version != Volatile.Read(ref _reloadVersion))
            {
                return;
            }

            await RunOnUiAsync(() => ApplyReloadSnapshot(snapshot)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await RunOnUiAsync(() =>
            {
                IsInitialLoading = false;
                ErrorMessage = ex.Message;
            }).ConfigureAwait(false);
        }
    }

    private SitesReloadSnapshot BuildReloadSnapshot(string? previousFingerprint, bool force)
    {
        var settings = _settingsStore.Load();
        var wwwPath = SitePaths.EffectiveWwwPath(settings.General.WwwPath);
        var language = settings.General.Language ?? "en";
        var dashboard = _siteManager.GetDashboard();
        var fingerprint = ComputeSnapshotFingerprint(wwwPath, language, dashboard.Featured, dashboard.Active, dashboard.Disabled);

        if (!force && previousFingerprint is not null && string.Equals(fingerprint, previousFingerprint, StringComparison.Ordinal))
        {
            return SitesReloadSnapshot.Unchanged(fingerprint);
        }

        return new SitesReloadSnapshot(
            IsUnchanged: false,
            Fingerprint: fingerprint,
            WwwPath: wwwPath,
            Featured: BuildRows(dashboard.Featured),
            Active: BuildRows(dashboard.Active),
            Disabled: BuildRows(dashboard.Disabled));
    }

    private string ComputeSnapshotFingerprint(
        string wwwPath,
        string language,
        IReadOnlyList<Site> featured,
        IReadOnlyList<Site> active,
        IReadOnlyList<Site> disabled)
    {
        var sb = new StringBuilder(256);
        sb.Append(wwwPath).Append('|').Append(language).Append('\n');
        AppendSitesFingerprint(sb, "F", featured);
        AppendSitesFingerprint(sb, "A", active);
        AppendSitesFingerprint(sb, "D", disabled);
        return sb.ToString();
    }

    private void AppendSitesFingerprint(StringBuilder sb, string bucket, IReadOnlyList<Site> sites)
    {
        sb.Append(bucket).Append(':').Append(sites.Count).Append('\n');
        foreach (var site in sites.OrderBy(s => s.Domain, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(site.Id).Append('|')
              .Append(site.Domain).Append('|')
              .Append(site.Name).Append('|')
              .Append(site.Template).Append('|')
              .Append(site.Path).Append('|')
              .Append(site.DocumentRoot).Append('|')
              .Append(site.PhpVersionId).Append('|')
              .Append(site.NodeVersionId).Append('|')
              .Append(site.Enabled).Append('|')
              .Append(site.Featured).Append('|')
              .Append(site.ForceHttps).Append('|')
              .Append(site.UpdatedAt).Append('|')
              .Append(_backupTracker.IsActiveAny(site.Id));
            if (site.DomainAliases is { Count: > 0 })
            {
                sb.Append('|').Append(string.Join(',', site.DomainAliases));
            }

            sb.Append('\n');
        }
    }

    private void ApplyReloadSnapshot(SitesReloadSnapshot snapshot)
    {
        if (snapshot.IsUnchanged)
        {
            IsInitialLoading = false;
            return;
        }

        Volatile.Write(ref _lastSnapshotFingerprint, snapshot.Fingerprint);
        WwwPath = snapshot.WwwPath;
        Groups.Clear();

        if (snapshot.Featured.Count > 0)
        {
            Groups.Add(new SiteGroupViewModel("Featured", "Pinned to the top", snapshot.Featured));
        }

        if (snapshot.Active.Count > 0)
        {
            Groups.Add(new SiteGroupViewModel("Sites", null, snapshot.Active));
        }

        if (snapshot.Disabled.Count > 0)
        {
            Groups.Add(new SiteGroupViewModel("Disabled", "Not served by nginx", snapshot.Disabled));
        }

        IsInitialLoading = false;
        RaisePropertyChanged(nameof(HasSites));
        RaisePropertyChanged(nameof(ShowEmptyState));
    }

    private static Task RunOnUiAsync(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return dispatcher.InvokeAsync(action, DispatcherPriority.Normal).Task;
    }



    private async Task RebuildNginxAsync()
    {
        if (IsRebuildingNginx)
        {
            return;
        }

        IsRebuildingNginx = true;
        ErrorMessage = string.Empty;
        try
        {
            WarningMessage = await _nginxWebStackRebuilder.RebuildAsync();
            Reload();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRebuildingNginx = false;
        }
    }



    public void UpdateSitePhpVersion(SiteRowViewModel row, string? phpVersionId)

    {

        try

        {

            ErrorMessage = string.Empty;

            var value = phpVersionId == "no-php" ? string.Empty : phpVersionId ?? string.Empty;

            row.UpdateSite(_siteManager.Update(row.Site.Id, new UpdateSiteInput { PhpVersionId = value }));

            _ = RebuildNginxAsync();

        }

        catch (Exception ex)

        {

            ErrorMessage = ex.Message;

            Reload();

        }

    }



    private SiteRowViewModel? FindRow(string siteId) =>
        Groups.SelectMany(g => g.Sites)
            .FirstOrDefault(r => string.Equals(r.Site.Id, siteId, StringComparison.OrdinalIgnoreCase));

    private List<SiteRowViewModel> BuildRows(IReadOnlyList<Site> sites)

    {

        return sites

            .OrderBy(site => site.Domain, StringComparer.OrdinalIgnoreCase)

            .Select(site =>
            {
                var row = new SiteRowViewModel(

                    site,

                    _siteManager,

                    Reload,

                    OpenManage,

                    OpenEditDialog,

                    DeleteSite,

                    UpdateSitePhpVersion,

                    OpenCreateDatabaseDialog,

                    BackupSite,

                    site => OnSiteRuntimeChanged(site));

                if (_backupTracker.IsActiveAny(site.Id))
                    row.SetBackingUp(true);

                return row;
            })

            .ToList();

    }



    private void OnSiteRuntimeChanged(Site site)
    {
        _activity.LogSuccess("Sites", SessionActivityMessages.SiteEnabled(site.Domain, site.Enabled));
        _ = RebuildNginxAsync();
    }

    private void OpenManage(Site site)

    {

        _services.GetRequiredService<ShellViewModel>().NavigateToSiteManage(site.Id);

    }



    private void OpenAddSiteDialog()

    {

        var settings = _settingsStore.Load();

        var dialogVm = new AddSiteDialogViewModel(_templates, PhpVersions, NodeVersions, settings.General.WwwPath);

        var owner = Application.Current?.MainWindow;

        var dialog = new AddSiteDialog

        {

            DataContext = dialogVm,

            Owner = owner

        };



        dialogVm.RequestClose += (_, _) => dialog.Close();

        dialogVm.SiteCreated += (_, input) =>

        {

            try

            {

                ErrorMessage = string.Empty;

                WarningMessage = string.Empty;

                var site = _siteManager.Create(input);

                _activity.LogSuccess("Sites", SessionActivityMessages.SiteCreated(input.Domain));

                _ = RebuildNginxAsync();

                if (_settingsStore.Load().Sites.AutoHosts &&

                    !string.IsNullOrWhiteSpace(_hostsFileEditor.LastError))

                {

                    WarningMessage = _hostsFileEditor.LastError;

                }



                dialog.Close();

                Reload();

                if (dialogVm.GoToSiteDashboard)
                {
                    _services.GetRequiredService<ShellViewModel>().NavigateToSiteManage(site.Id);
                }
            }

            catch (Exception ex)

            {

                dialogVm.ErrorMessage = ex.Message;

            }

        };



        dialog.ShowDialog();

    }



    private void OpenCreateDatabaseDialog(Site site)

    {

        var siteOptions = new List<SiteLinkOptionViewModel>

        {

            new() { SiteId = null, Label = "No site link" }

        };

        foreach (var linkedSite in _siteManager.List().OrderBy(s => s.Domain, StringComparer.OrdinalIgnoreCase))

        {

            siteOptions.Add(new SiteLinkOptionViewModel

            {

                SiteId = linkedSite.Id,

                Label = linkedSite.Domain

            });

        }



        var dialogVm = new CreateDatabaseDialogViewModel(

            [SqlEngine.Mysql, SqlEngine.Mariadb],

            siteOptions,

            _databaseManager,

            _activity,

            site.Id);

        var owner = Application.Current?.MainWindow;

        var dialog = new CreateDatabaseDialog

        {

            DataContext = dialogVm,

            Owner = owner

        };



        dialogVm.RequestClose += (_, _) => dialog.Close();

        dialogVm.DatabaseCreated += (_, record) =>

        {

            ErrorMessage = string.Empty;

            dialog.Close();

            WarningMessage = $"Database '{record.Name}' created. Open Databases to copy the .env snippet.";

        };



        dialog.ShowDialog();

    }



    private void OpenEditDialog(Site site)

    {

        var settings = _settingsStore.Load();

        var dialogVm = new EditSiteDialogViewModel(site, _templates, PhpVersions, settings.General.WwwPath, settings.NginxHttp);

        var owner = Application.Current?.MainWindow;

        var dialog = new EditSiteDialog

        {

            DataContext = dialogVm,

            Owner = owner

        };



        dialogVm.RequestClose += (_, _) => dialog.Close();

        dialogVm.SiteSaved += (_, patch) =>

        {

            try

            {

                ErrorMessage = string.Empty;

                _siteManager.Update(site.Id, patch);

                _activity.LogSuccess("Sites", SessionActivityMessages.SiteUpdated(site.Domain));

                dialog.Close();

                _ = RebuildNginxAsync();

            }

            catch (Exception ex)

            {

                dialogVm.ErrorMessage = ex.Message;

            }

        };



        dialog.ShowDialog();

    }



    private void DeleteSite(Site site)

    {

        if (site.Enabled)
        {
            ErrorMessage = $"Disable {site.Domain} before removing it.";
            return;
        }

        var hasDatabases = _databaseManager.List().Any(db => string.Equals(db.SiteId, site.Id, StringComparison.OrdinalIgnoreCase));
        var hasScheduledTasks = _scheduler.List().Any(t => string.Equals(t.SiteId, site.Id, StringComparison.OrdinalIgnoreCase));
        var hasProcesses = _processManager.List(site.Id).Count > 0;

        var title = "Remove domain?";
        var message = $"Remove {site.Domain} from Stackroot? The nginx config and hosts entry will be removed.";

        var result = DeleteSiteDialog.Show(
            Application.Current?.MainWindow,
            title,
            message,
            hasDatabases,
            hasScheduledTasks,
            hasProcesses);

        if (!result.Confirmed)

        {

            return;

        }



        try

        {

            ErrorMessage = string.Empty;

            if (result.DeleteProcesses)
            {
                RemoveSiteProcesses(site.Id);
            }

            if (result.DeleteScheduledTasks)
            {
                _scheduler.DeleteBySiteId(site.Id);
            }

            _siteManager.Delete(site.Id, forceDeleteFiles: result.DeleteFiles, deleteDatabases: result.DeleteDatabases);

            _activity.LogSuccess("Sites", SessionActivityMessages.SiteDeleted(site.Domain));

            _ = RebuildNginxAsync();

        }

        catch (Exception ex)

        {

            ErrorMessage = ex.Message;

        }

    }



    private void RemoveSiteProcesses(string siteId)

    {

        foreach (var process in _processManager.List(siteId))

        {

            _processManager.Remove(process.Id);

        }

    }

    private void BackupSite(Site site)
    {
        var dialogVm = new BackupSiteDialogViewModel(
            site,
            _databaseManager,
            _processManager,
            _scheduler);

        var owner = Application.Current?.MainWindow;
        var dialog = new Views.BackupSiteDialog { DataContext = dialogVm, Owner = owner };

        bool confirmed = false;
        dialogVm.RequestClose += (_, result) => { confirmed = result; dialog.Close(); };
        dialog.ShowDialog();

        if (!confirmed) return;

        var options = dialogVm.BuildOptions();

        _ = Task.Run(async () =>
        {
            var result = await SiteBackupHelper.RunBackupAsync(
                site, options,
                _backupService, _backupTracker, _activity,
                _siteManager, _processManager, _scheduler,
                _settingsStore, _paths);

            await RunOnUiAsync(() =>
            {
                if (result.Success)
                {
                    _alertService.Raise(new BackgroundAlert(
                        BackgroundAlertKind.Success,
                        LocalizationManager.Get("Loc.BackgroundAlert.BackupComplete", "Backup Complete"),
                        string.Format(LocalizationManager.Get("Loc.BackgroundAlert.BackupComplete.Body", "{0} backed up successfully."), site.Domain),
                        Detail: result.ResultPath,
                        Actions: [new BackgroundAlertAction(
                            LocalizationManager.Get("Loc.BackgroundAlert.RestoreComplete.OpenFolder", "Open Folder"),
                            () => OpenBackupFolder(result.ResultPath!))]));

                    if (result.SiteDeleted)
                    {
                        Reload();
                        _ = RebuildNginxAsync();
                    }
                }
                else
                {
                    _alertService.Raise(new BackgroundAlert(
                        BackgroundAlertKind.Error,
                        LocalizationManager.Get("Loc.BackgroundAlert.BackupFailed", "Backup Failed"),
                        string.Format(LocalizationManager.Get("Loc.BackgroundAlert.BackupFailed.Body", "Could not back up {0}."), site.Domain),
                        result.Exception));
                }
            });
        });

        BackupStartedDialog.Show(Application.Current?.MainWindow, site.Domain);
    }

    private static void OpenBackupFolder(string filePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(filePath);
            if (dir is not null && Directory.Exists(dir))
                System.Diagnostics.Process.Start("explorer.exe", dir);
        }
        catch { /* best effort */ }
    }

    private void ImportSite()
    {
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select site backup",
            Filter = "Site backups (*.zip)|*.zip",
            CheckFileExists = true
        };
        if (picker.ShowDialog() != true) return;

        BackupManifest manifest;
        try
        {
            manifest = _restoreService.ReadManifest(picker.FileName);
        }
        catch (Exception ex)
        {
            _activity.LogError("Sites", $"Failed to read backup: {ex.Message}", ex);
            return;
        }

        var conflict = _restoreService.CheckConflicts(manifest, picker.FileName);
        // Provide all domain names (primary + aliases) so the live domain-conflict check in the ViewModel is accurate
        var allExistingDomains = _siteManager.List()
            .SelectMany(s => new[] { s.Domain }.Concat(s.DomainAliases ?? []));
        var dialogVm = new ImportSiteDialogViewModel(manifest, conflict, allExistingDomains);
        var owner = Application.Current?.MainWindow;
        var dialog = new Views.ImportSiteDialog { DataContext = dialogVm, Owner = owner };
        bool confirmed = false;
        dialogVm.RequestClose += (_, result) => { confirmed = result; dialog.Close(); };
        dialog.ShowDialog();
        if (!confirmed) return;

        var options = dialogVm.BuildOptions();
        var newDomain = dialogVm.NewDomain;
        var zipPath = picker.FileName;
        var importDisplayDomain = !string.IsNullOrWhiteSpace(newDomain) ? newDomain : manifest.SiteDomain;
        var importTrackingId = Guid.NewGuid().ToString("N");
        _backupTracker.Begin(importTrackingId, importDisplayDomain, SiteOperationType.Import);
        var progressId = _activity.Begin("Import", "Importing site…");

        _ = Task.Run(async () =>
        {
            try
            {
                var progress = new Progress<string>(msg => _activity.UpdateProgress(progressId, "Import", msg));
                var newSite = await _restoreService.ImportSiteAsync(zipPath, newDomain, options, progress);
                await RunOnUiAsync(() =>
                {
                    _backupTracker.End(importTrackingId, SiteOperationType.Import);
                    _activity.Complete(progressId, "Import", $"Site imported as {newSite.Domain}");
                    Reload();
                    _ = RebuildNginxAsync();
                    var importedId = newSite.Id;
                    _alertService.Raise(new BackgroundAlert(
                        BackgroundAlertKind.Success,
                        LocalizationManager.Get("Loc.BackgroundAlert.ImportComplete", "Import Complete"),
                        string.Format(LocalizationManager.Get("Loc.BackgroundAlert.ImportComplete.Body", "{0} imported successfully."), newSite.Domain),
                        Actions: [new BackgroundAlertAction(
                            LocalizationManager.Get("Loc.BackgroundAlert.ImportComplete.ManageSite", "Manage Site"),
                            () => _services.GetRequiredService<ShellViewModel>().NavigateToSiteManage(importedId))]));
                });
            }
            catch (Exception ex)
            {
                await RunOnUiAsync(() =>
                {
                    _backupTracker.End(importTrackingId, SiteOperationType.Import);
                    _activity.Fail(progressId, "Import", $"Import failed: {ex.Message}", ex);
                    _alertService.Raise(new BackgroundAlert(
                        BackgroundAlertKind.Error,
                        LocalizationManager.Get("Loc.BackgroundAlert.ImportFailed", "Import Failed"),
                        LocalizationManager.Get("Loc.BackgroundAlert.ImportFailed.Body", "Could not import the site backup."),
                        ex));
                });
            }
        });
    }

    private void OpenSitesSettingsDialog()

    {

        var dialogVm = new SitesSettingsDialogViewModel(_settingsStore);

        var owner = Application.Current?.MainWindow;

        var dialog = new SitesSettingsDialog

        {

            DataContext = dialogVm,

            Owner = owner

        };



        dialogVm.RequestClose += (_, _) => dialog.Close();

        SettingsSaveFeedback.DeferredSettingsSave? deferred = null;
        dialogVm.SettingsSaved += (_, _) =>
        {
            deferred = new SettingsSaveFeedback.DeferredSettingsSave(
                "Saving site settings…",
                dialogVm.StatusMessage);
        };

        dialog.ShowDialog();

        if (deferred is { } save)
        {
            _ = SettingsSaveFeedback.RunDeferredOnSessionActivityAsync(_activity, save);
        }

    }

    private void SyncPhpVersions()
    {
        var desired = new List<(string Id, string Label)> { ("no-php", "no-php") };
        foreach (var entry in InstalledPhpPackages.List(_catalogStore, _registryStore))
        {
            desired.Add((entry.Id, entry.Label));
        }

        if (PhpVersions.Count == desired.Count
            && PhpVersions.Select(x => (x.Id, x.Label)).SequenceEqual(desired))
        {
            return;
        }

        for (var i = PhpVersions.Count - 1; i >= 0; i--)
        {
            if (!desired.Any(d => string.Equals(d.Id, PhpVersions[i].Id, StringComparison.Ordinal)))
            {
                PhpVersions.RemoveAt(i);
            }
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var (id, label) = desired[i];
            var existingIndex = -1;
            for (var j = i; j < PhpVersions.Count; j++)
            {
                if (string.Equals(PhpVersions[j].Id, id, StringComparison.Ordinal))
                {
                    existingIndex = j;
                    break;
                }
            }

            if (existingIndex == i)
            {
                if (!string.Equals(PhpVersions[i].Label, label, StringComparison.Ordinal))
                {
                    PhpVersions[i] = new PhpVersionOptionViewModel(id, label);
                }
            }
            else if (existingIndex > i)
            {
                PhpVersions.Move(existingIndex, i);
                if (!string.Equals(PhpVersions[i].Label, label, StringComparison.Ordinal))
                {
                    PhpVersions[i] = new PhpVersionOptionViewModel(id, label);
                }
            }
            else
            {
                PhpVersions.Insert(i, new PhpVersionOptionViewModel(id, label));
            }
        }
    }

    private async Task SyncNodeVersionsAsync(bool force)
    {
        var now = DateTimeOffset.UtcNow;
        if (!force && now - _lastNodeVersionsSyncAt < TimeSpan.FromSeconds(30))
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _nodeSyncInFlight, 1, 0) != 0)
        {
            return;
        }

        try
        {
            var nodeManager = _services.GetRequiredService<NodeManager>();
            var versions = await Task.Run(() => nodeManager.ListInstalledVersionsAsync()).ConfigureAwait(false);
            _lastNodeVersionsSyncAt = DateTimeOffset.UtcNow;

            var desired = new List<(string Id, string Label)> { ("none", "None") };
            foreach (var v in versions)
            {
                desired.Add((v, $"Node.js {v}"));
            }

            await RunOnUiAsync(() =>
            {
                if (NodeVersions.Count == desired.Count
                    && NodeVersions.Select(x => (x.Id, x.Label)).SequenceEqual(desired))
                {
                    return;
                }

                for (var i = NodeVersions.Count - 1; i >= 0; i--)
                {
                    if (!desired.Any(d => string.Equals(d.Id, NodeVersions[i].Id, StringComparison.Ordinal)))
                    {
                        NodeVersions.RemoveAt(i);
                    }
                }

                for (var i = 0; i < desired.Count; i++)
                {
                    var (id, label) = desired[i];
                    var existingIndex = -1;
                    for (var j = i; j < NodeVersions.Count; j++)
                    {
                        if (string.Equals(NodeVersions[j].Id, id, StringComparison.Ordinal))
                        {
                            existingIndex = j;
                            break;
                        }
                    }

                    if (existingIndex == i)
                    {
                        if (!string.Equals(NodeVersions[i].Label, label, StringComparison.Ordinal))
                        {
                            NodeVersions[i] = new NodeVersionOptionViewModel(id, label);
                        }
                    }
                    else if (existingIndex > i)
                    {
                        NodeVersions.Move(existingIndex, i);
                        if (!string.Equals(NodeVersions[i].Label, label, StringComparison.Ordinal))
                        {
                            NodeVersions[i] = new NodeVersionOptionViewModel(id, label);
                        }
                    }
                    else
                    {
                        NodeVersions.Insert(i, new NodeVersionOptionViewModel(id, label));
                    }
                }
            }).ConfigureAwait(false);
        }
        catch
        {
            // Node not installed yet
        }
        finally
        {
            Interlocked.Exchange(ref _nodeSyncInFlight, 0);
        }
    }

    private void OpenHostsFile()
    {
        var hostsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "drivers", "etc", "hosts");

        if (!File.Exists(hostsPath))
        {
            MessageBox.Show("Hosts file not found at:\n" + hostsPath,
                "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "notepad.exe",
                Arguments = hostsPath,
                UseShellExecute = true,
                Verb = "runas"
            };
            System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not open hosts file:\n" + ex.Message,
                "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

}



public sealed record TemplateOptionViewModel(string Id, string Label);

internal sealed record SitesReloadSnapshot(
    bool IsUnchanged,
    string Fingerprint,
    string WwwPath,
    List<SiteRowViewModel> Featured,
    List<SiteRowViewModel> Active,
    List<SiteRowViewModel> Disabled)
{
    public static SitesReloadSnapshot Unchanged(string fingerprint) =>
        new(true, fingerprint, string.Empty, [], [], []);
}

