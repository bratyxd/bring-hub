using System.Collections.ObjectModel;
using Avalonia.Threading;
using BringHub.Core;

namespace BringHub.ViewModels;

public enum HubTab
{
    Projects,
    Installs,
    Settings,
}

public sealed class MainWindowViewModel : ViewModelBase
{
    private readonly BringPaths _paths;
    private readonly HubStateStore _stateStore;
    private readonly SdkInstallService _sdkService;
    private readonly EditorLauncherService _launcher;
    private readonly List<ProjectCardViewModel> _allProjects = [];

    private HubState _state;
    private HubTab _activeTab = HubTab.Projects;
    private string _searchQuery = string.Empty;
    private string _statusMessage = string.Empty;
    private bool _isStatusError;
    private bool _isBprojRegistered;
    private string _registeredCommand = string.Empty;

    private LaunchResult? _pendingLaunch;
    private string? _fallbackEditorTag;

    private bool _isLoadingReleases;
    private bool _hasLoadedReleasesOnce;
    private string _releasesError = string.Empty;

    private bool _isBusy;
    private string _progressStage = string.Empty;
    private string _progressDetail = string.Empty;
    private double _progressValue;
    private bool _isProgressIndeterminate;
    private CancellationTokenSource? _activeOpCts;

    private string _defaultProjectsDir = string.Empty;
    private string _engineRepo = HubState.DefaultEngineRepo;

    public ObservableCollection<ProjectCardViewModel> FilteredProjects { get; } = [];
    public ObservableCollection<InstalledSdkViewModel> InstalledSdks { get; } = [];
    public ObservableCollection<RemoteReleaseViewModel> RemoteReleases { get; } = [];

    public string HubVersionDisplay => $"v{HubVersion.Version}";
    public string CurrentRid => _paths.CurrentRid;
    public string SdkRootDir => _paths.SdkRootDir;
    public string HubInstallDir => _paths.HubInstallDir;

    public HubTab ActiveTab
    {
        get => _activeTab;
        set
        {
            if (SetProperty(ref _activeTab, value))
            {
                OnPropertyChanged(nameof(IsProjectsTab));
                OnPropertyChanged(nameof(IsInstallsTab));
                OnPropertyChanged(nameof(IsSettingsTab));
                if (value == HubTab.Installs && !_hasLoadedReleasesOnce && !_isLoadingReleases)
                {
                    _ = RefreshRemoteReleasesAsync();
                }
            }
        }
    }

    public bool IsProjectsTab => _activeTab == HubTab.Projects;
    public bool IsInstallsTab => _activeTab == HubTab.Installs;
    public bool IsSettingsTab => _activeTab == HubTab.Settings;

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
            {
                ApplyProjectFilter();
            }
        }
    }

    public bool HasNoProjects => FilteredProjects.Count == 0;
    public string ProjectCountLabel => _allProjects.Count == 1
        ? "1 project tracked"
        : $"{_allProjects.Count} projects tracked";

    public int InstalledSdkCount => InstalledSdks.Count;
    public string InstalledSdksSummary => $"Installed SDKs: {InstalledSdks.Count}";
    public bool HasNoInstalledSdks => InstalledSdks.Count == 0;

    public bool IsBprojRegistered
    {
        get => _isBprojRegistered;
        private set
        {
            if (SetProperty(ref _isBprojRegistered, value))
            {
                OnPropertyChanged(nameof(BprojStatusText));
                OnPropertyChanged(nameof(BprojSidebarText));
            }
        }
    }

    public string RegisteredCommand
    {
        get => _registeredCommand;
        private set
        {
            if (SetProperty(ref _registeredCommand, value))
            {
                OnPropertyChanged(nameof(HasRegisteredCommand));
            }
        }
    }

    public bool HasRegisteredCommand => !string.IsNullOrWhiteSpace(_registeredCommand);
    public string BprojStatusText => _isBprojRegistered ? "Registered" : "Not Registered";
    public string BprojSidebarText => _isBprojRegistered ? ".bproj: Registered" : ".bproj: Not Registered";

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(_statusMessage);
    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatusMessage));
            }
        }
    }

    public bool IsStatusError
    {
        get => _isStatusError;
        private set => SetProperty(ref _isStatusError, value);
    }

    public bool HasPendingLaunch => _pendingLaunch != null;
    public string PendingLaunchTitle => _pendingLaunch == null
        ? string.Empty
        : !string.IsNullOrWhiteSpace(_pendingLaunch.RequiredTag)
            ? $"Install Bring Engine {_pendingLaunch.RequiredTag} to open {_pendingLaunch.Manifest?.Name ?? "project"}"
            : $"Select a Bring Engine version to open {_pendingLaunch.Manifest?.Name ?? "project"}";

    public string PendingLaunchDetail => _pendingLaunch?.Message ?? string.Empty;

    public bool HasPendingRequiredTag => !string.IsNullOrWhiteSpace(_pendingLaunch?.RequiredTag);
    public string PendingPrimaryButtonText => _pendingLaunch?.Outcome == LaunchOutcome.MissingEditor
        ? $"Install / Build Editor & Open {_pendingLaunch.RequiredTag}"
        : $"Download & Open {_pendingLaunch?.RequiredTag}";

    public bool HasFallbackEditor => !string.IsNullOrWhiteSpace(_fallbackEditorTag);
    public string FallbackButtonText => HasFallbackEditor ? $"Open with {_fallbackEditorTag}" : string.Empty;

    public bool IsLoadingReleases
    {
        get => _isLoadingReleases;
        private set => SetProperty(ref _isLoadingReleases, value);
    }

    public string ReleasesError
    {
        get => _releasesError;
        private set
        {
            if (SetProperty(ref _releasesError, value))
            {
                OnPropertyChanged(nameof(HasReleasesError));
            }
        }
    }

    public bool HasReleasesError => !string.IsNullOrWhiteSpace(_releasesError);

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsNotBusy));
            }
        }
    }

    public bool IsNotBusy => !_isBusy;

    public string ProgressStage
    {
        get => _progressStage;
        private set => SetProperty(ref _progressStage, value);
    }

    public string ProgressDetail
    {
        get => _progressDetail;
        private set => SetProperty(ref _progressDetail, value);
    }

    public double ProgressValue
    {
        get => _progressValue;
        private set => SetProperty(ref _progressValue, value);
    }

    public bool IsProgressIndeterminate
    {
        get => _isProgressIndeterminate;
        private set => SetProperty(ref _isProgressIndeterminate, value);
    }

    public string DefaultProjectsDir
    {
        get => _defaultProjectsDir;
        set => SetProperty(ref _defaultProjectsDir, value);
    }

    public string EngineRepo
    {
        get => _engineRepo;
        set => SetProperty(ref _engineRepo, value);
    }

    public MainWindowViewModel(
        BringPaths? paths = null,
        LaunchResult? startupLaunchContext = null,
        string? startupTargetPath = null)
    {
        _paths = paths ?? BringPaths.Default;
        _stateStore = new HubStateStore(_paths);
        _sdkService = new SdkInstallService(_paths);
        _launcher = new EditorLauncherService(_paths);

        _state = _stateStore.Load();
        _defaultProjectsDir = _state.DefaultProjectsDir;
        _engineRepo = _state.EngineRepo;

        RefreshOsIntegrationStatus();
        RefreshInstalledSdks();

        if (!string.IsNullOrWhiteSpace(startupTargetPath))
        {
            TryRegisterProjectPath(startupTargetPath, touchLastOpened: false, showStatus: false);
        }

        if (startupLaunchContext != null)
        {
            if (!string.IsNullOrWhiteSpace(startupLaunchContext.ProjectDir) && startupLaunchContext.Manifest != null)
            {
                HubStateStore.UpsertProject(
                    _state,
                    startupLaunchContext.ProjectDir,
                    startupLaunchContext.Manifest,
                    startupLaunchContext.BprojPath,
                    touchLastOpened: false);
                _stateStore.Save(_state);
            }

            SetPendingLaunch(startupLaunchContext);
        }

        RebuildProjectCards();
    }

    public IReadOnlyList<InstalledSdkInfo> GetInstalledSdksSnapshot()
    {
        return InstalledSdks.Select(static x => x.Info).ToList();
    }

    public void SelectTab(HubTab tab)
    {
        ActiveTab = tab;
    }

    public void DismissStatus()
    {
        StatusMessage = string.Empty;
        IsStatusError = false;
    }

    public void DismissPendingLaunch()
    {
        SetPendingLaunch(null);
    }

    public void RefreshAll()
    {
        RefreshOsIntegrationStatus();
        RefreshInstalledSdks();
        RebuildProjectCards();
        if (ActiveTab == HubTab.Installs)
        {
            _ = RefreshRemoteReleasesAsync();
        }
    }

    public void RefreshOsIntegrationStatus()
    {
        IsBprojRegistered = OsIntegrationService.IsBprojAssociationRegistered(out string cmd);
        RegisteredCommand = cmd;
    }

    public void RefreshInstalledSdks()
    {
        List<InstalledSdkInfo> list = _sdkService.ListInstalledSdks(computeSizes: true);
        InstalledSdks.Clear();
        foreach (InstalledSdkInfo info in list)
        {
            InstalledSdks.Add(new InstalledSdkViewModel(info));
        }

        OnPropertyChanged(nameof(InstalledSdkCount));
        OnPropertyChanged(nameof(InstalledSdksSummary));
        OnPropertyChanged(nameof(HasNoInstalledSdks));

        _fallbackEditorTag = list.FirstOrDefault(static x => x.HasEditor)?.Tag;
        OnPropertyChanged(nameof(HasFallbackEditor));
        OnPropertyChanged(nameof(FallbackButtonText));

        RefreshRemoteReleaseStatuses();
    }

    public void AddNewlyCreatedProject(ScaffoldResult created)
    {
        HubStateStore.UpsertProject(
            _state,
            created.ProjectDir,
            created.Manifest,
            created.BprojPath,
            touchLastOpened: true);
        _stateStore.Save(_state);
        RebuildProjectCards();
        SetStatus($"Created project '{created.Manifest.Name}' at {created.ProjectDir}.", isError: false);
    }

    public void AddProjectFromPath(string path)
    {
        TryRegisterProjectPath(path, touchLastOpened: false, showStatus: true);
        RebuildProjectCards();
    }

    public void ScanFolder(string rootDir)
    {
        List<DiscoveredProject> found = HubStateStore.ScanFolderForProjects(rootDir, maxDepth: 3);
        if (found.Count == 0)
        {
            SetStatus($"No Bring Engine projects (.bproj or legacy) found under {rootDir}.", isError: false);
            return;
        }

        foreach (DiscoveredProject proj in found)
        {
            HubStateStore.UpsertProject(
                _state,
                proj.ProjectDir,
                proj.Manifest,
                proj.BprojPath,
                touchLastOpened: false);
        }

        _stateStore.Save(_state);
        RebuildProjectCards();
        string noun = found.Count == 1 ? "project" : "projects";
        SetStatus($"Discovered and added {found.Count} {noun} from {rootDir}.", isError: false);
    }

    public void OpenEditor(ProjectCardViewModel card)
    {
        string target = !string.IsNullOrWhiteSpace(card.BprojPath) && File.Exists(card.BprojPath)
            ? card.BprojPath
            : card.ProjectDir;

        string? overrideTag = card.SelectedVersionTag != "Unset" ? card.SelectedVersionTag : null;
        LaunchResult result = _launcher.LaunchEditorForProject(target, overrideTag, out string error);

        if (result.Outcome == LaunchOutcome.Launched)
        {
            HubProjectEntry? entry = _state.Projects.FirstOrDefault(p =>
                string.Equals(p.ProjectDir, card.ProjectDir, BringPaths.PathComparison));
            if (entry != null)
            {
                entry.LastOpenedUtc = DateTimeOffset.UtcNow;
                _stateStore.Save(_state);
                card.LastOpenedUtc = entry.LastOpenedUtc;
                card.LastOpenedText = ProjectCardViewModel.FormatRelativeTime(entry.LastOpenedUtc);
            }

            SetPendingLaunch(null);
            SetStatus(result.Message, isError: false);
            return;
        }

        if (result.Outcome is LaunchOutcome.MissingSdk or LaunchOutcome.MissingEditor)
        {
            SetPendingLaunch(result);
            SetStatus(error, isError: true);
            return;
        }

        SetStatus(error, isError: true);
    }

    public void PlayGame(ProjectCardViewModel card)
    {
        card.RefreshGameExe();
        if (_launcher.LaunchGame(card.ProjectDir, card.Manifest, out string error))
        {
            SetStatus($"Launched game '{card.Name}'.", isError: false);
        }
        else
        {
            SetStatus(error, isError: true);
        }
    }

    public void OpenProjectFolder(ProjectCardViewModel card)
    {
        if (!EditorLauncherService.OpenInFileExplorer(card.ProjectDir))
        {
            SetStatus($"Could not open folder: {card.ProjectDir}", isError: true);
        }
    }

    public void OpenSdkFolder(InstalledSdkViewModel sdk)
    {
        if (!EditorLauncherService.OpenInFileExplorer(sdk.SdkPath))
        {
            SetStatus($"Could not open folder: {sdk.SdkPath}", isError: true);
        }
    }

    public void OpenSdkRootFolder()
    {
        Directory.CreateDirectory(_paths.SdkRootDir);
        if (!EditorLauncherService.OpenInFileExplorer(_paths.SdkRootDir))
        {
            SetStatus($"Could not open folder: {_paths.SdkRootDir}", isError: true);
        }
    }

    public void CreateBprojForLegacy(ProjectCardViewModel card)
    {
        try
        {
            string pascal = ProjectScaffoldService.ToPascalIdentifier(card.Name);
            string bprojPath = Path.Combine(card.ProjectDir, $"{pascal}.bproj");
            if (string.IsNullOrWhiteSpace(card.Manifest.EngineVersion) && card.SelectedVersionTag != "Unset")
            {
                card.Manifest.EngineVersion = BringProjectManifest.NormalizeVersion(card.SelectedVersionTag);
            }

            BringProjectManifest.SaveAtomic(bprojPath, card.Manifest);
            card.UpdateBprojCreated(bprojPath);

            HubProjectEntry? entry = _state.Projects.FirstOrDefault(p =>
                string.Equals(p.ProjectDir, card.ProjectDir, BringPaths.PathComparison));
            if (entry != null)
            {
                entry.BprojPath = bprojPath;
                entry.EngineVersion = card.Manifest.EngineVersion;
                _stateStore.Save(_state);
            }

            SetStatus($"Created {Path.GetFileName(bprojPath)} for '{card.Name}'.", isError: false);
        }
        catch (Exception ex)
        {
            SetStatus($"Failed to create .bproj: {ex.Message}", isError: true);
        }
    }

    public void ToggleFavorite(ProjectCardViewModel card)
    {
        card.Favorite = !card.Favorite;
        HubProjectEntry? entry = _state.Projects.FirstOrDefault(p =>
            string.Equals(p.ProjectDir, card.ProjectDir, BringPaths.PathComparison));
        if (entry != null)
        {
            entry.Favorite = card.Favorite;
            _stateStore.Save(_state);
        }

        ApplyProjectFilter();
    }

    public void RemoveProject(ProjectCardViewModel card)
    {
        HubStateStore.RemoveProject(_state, card.ProjectDir);
        _stateStore.Save(_state);
        _allProjects.Remove(card);
        ApplyProjectFilter();
        OnPropertyChanged(nameof(ProjectCountLabel));
        SetStatus($"Removed '{card.Name}' from Bring Hub list (files on disk were not modified).", isError: false);
    }

    public async Task InstallAndOpenPendingAsync()
    {
        if (_pendingLaunch == null || string.IsNullOrWhiteSpace(_pendingLaunch.RequiredTag) || IsBusy)
        {
            return;
        }

        LaunchResult pending = _pendingLaunch;
        string targetTag = pending.RequiredTag!;
        string targetPath = !string.IsNullOrWhiteSpace(pending.BprojPath)
            ? pending.BprojPath!
            : pending.ProjectDir ?? string.Empty;

        if (pending.Outcome == LaunchOutcome.MissingEditor)
        {
            // Check if remote release has a prebuilt editor zip; otherwise build from installed SDK
            RemoteReleaseInfo? match = await TryFindRemoteReleaseAsync(targetTag);
            if (match != null && !string.IsNullOrWhiteSpace(match.EditorZipUrl))
            {
                bool installed = await RunInstallReleaseAsync(match);
                if (!installed)
                {
                    return;
                }
            }
            else
            {
                bool built = await BuildEditorForVersionAsync(targetTag);
                if (!built)
                {
                    return;
                }
            }
        }
        else
        {
            RemoteReleaseInfo? match = await TryFindRemoteReleaseAsync(targetTag);
            if (match == null)
            {
                SetStatus(
                    $"Release {targetTag} was not found on {_state.EngineRepo}. Check the Installs tab or your network connection.",
                    isError: true);
                ActiveTab = HubTab.Installs;
                return;
            }

            bool installed = await RunInstallReleaseAsync(match);
            if (!installed)
            {
                return;
            }
        }

        if (!string.IsNullOrWhiteSpace(targetPath))
        {
            LaunchResult retry = _launcher.LaunchEditorForProject(targetPath, targetTag, out string err);
            if (retry.Outcome == LaunchOutcome.Launched)
            {
                SetPendingLaunch(null);
                if (!string.IsNullOrWhiteSpace(retry.ProjectDir) && retry.Manifest != null)
                {
                    HubStateStore.UpsertProject(_state, retry.ProjectDir, retry.Manifest, retry.BprojPath, touchLastOpened: true);
                    _stateStore.Save(_state);
                    RebuildProjectCards();
                }

                SetStatus(retry.Message, isError: false);
            }
            else
            {
                SetStatus(err, isError: true);
            }
        }
    }

    public void OpenPendingWithFallback()
    {
        if (_pendingLaunch == null || string.IsNullOrWhiteSpace(_fallbackEditorTag))
        {
            return;
        }

        string target = !string.IsNullOrWhiteSpace(_pendingLaunch.BprojPath)
            ? _pendingLaunch.BprojPath!
            : _pendingLaunch.ProjectDir ?? string.Empty;

        LaunchResult result = _launcher.LaunchEditorForProject(target, _fallbackEditorTag, out string err);
        if (result.Outcome == LaunchOutcome.Launched)
        {
            SetPendingLaunch(null);
            SetStatus(result.Message, isError: false);
        }
        else
        {
            SetStatus(err, isError: true);
        }
    }

    public async Task RefreshRemoteReleasesAsync()
    {
        if (IsLoadingReleases)
        {
            return;
        }

        IsLoadingReleases = true;
        ReleasesError = string.Empty;

        try
        {
            List<RemoteReleaseInfo> releases = await _sdkService.FetchRemoteReleasesAsync(_state.EngineRepo);
            _hasLoadedReleasesOnce = true;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Dictionary<string, InstalledSdkInfo> installedByTag = InstalledSdks
                    .ToDictionary(static x => x.Tag, static x => x.Info, StringComparer.OrdinalIgnoreCase);

                RemoteReleases.Clear();
                foreach (RemoteReleaseInfo rel in releases)
                {
                    installedByTag.TryGetValue(BringProjectManifest.FormatTag(rel.Tag), out InstalledSdkInfo? local);
                    RemoteReleases.Add(new RemoteReleaseViewModel(rel, local));
                }
            });
        }
        catch (Exception ex)
        {
            ReleasesError = $"Unable to load GitHub releases for '{_state.EngineRepo}': {ex.Message}";
        }
        finally
        {
            IsLoadingReleases = false;
        }
    }

    public async Task InstallReleaseAsync(RemoteReleaseViewModel item)
    {
        await RunInstallReleaseAsync(item.Release);
    }

    public async Task BuildEditorAsync(InstalledSdkViewModel sdk)
    {
        await BuildEditorForVersionAsync(sdk.Tag);
    }

    public void RequestOrConfirmUninstall(InstalledSdkViewModel sdk)
    {
        if (IsBusy)
        {
            return;
        }

        if (!sdk.ConfirmingUninstall)
        {
            foreach (InstalledSdkViewModel other in InstalledSdks)
            {
                other.ConfirmingUninstall = false;
            }

            sdk.ConfirmingUninstall = true;
            return;
        }

        try
        {
            bool removed = _sdkService.UninstallVersion(sdk.Tag);
            RefreshInstalledSdks();
            RebuildProjectCards();
            SetStatus(
                removed ? $"Uninstalled Bring Engine {sdk.Tag}." : $"Bring Engine {sdk.Tag} was already removed.",
                isError: false);
        }
        catch (Exception ex)
        {
            sdk.ConfirmingUninstall = false;
            SetStatus($"Failed to uninstall {sdk.Tag}: {ex.Message}", isError: true);
        }
    }

    public void CancelActiveOperation()
    {
        try
        {
            _activeOpCts?.Cancel();
        }
        catch
        {
            // Ignore cancellation race
        }
    }

    public void SaveSettings()
    {
        string trimmedProjects = DefaultProjectsDir.Trim();
        string trimmedRepo = EngineRepo.Trim();

        if (!string.IsNullOrWhiteSpace(trimmedProjects))
        {
            _state.DefaultProjectsDir = BringPaths.NormalizeDirectoryPath(trimmedProjects);
            DefaultProjectsDir = _state.DefaultProjectsDir;
        }

        if (!string.IsNullOrWhiteSpace(trimmedRepo))
        {
            _state.EngineRepo = trimmedRepo;
        }

        _stateStore.Save(_state);
        _hasLoadedReleasesOnce = false;
        SetStatus("Saved Bring Hub settings.", isError: false);
    }

    public void RegisterBprojAssociation()
    {
        string exePath = OsIntegrationService.GetCurrentExecutablePath() ?? _paths.HubExePath;
        bool ok = OsIntegrationService.RegisterBprojAssociation(exePath, out string message);
        RefreshOsIntegrationStatus();
        SetStatus(message, isError: !ok);
    }

    public void InstallSelfToHubDir()
    {
        bool ok = OsIntegrationService.InstallSelfToBringHubDir(out _, out string message, _paths);
        RefreshOsIntegrationStatus();
        SetStatus(message, isError: !ok);
    }

    private void OnProjectVersionChanged(ProjectCardViewModel card, string newTag)
    {
        if (string.IsNullOrWhiteSpace(newTag) || newTag == "Unset")
        {
            return;
        }

        string normalizedVer = BringProjectManifest.NormalizeVersion(newTag);
        string formattedTag = BringProjectManifest.FormatTag(newTag);

        try
        {
            card.Manifest.EngineVersion = normalizedVer;

            if (!string.IsNullOrWhiteSpace(card.BprojPath) && File.Exists(card.BprojPath))
            {
                BringProjectManifest.SaveAtomic(card.BprojPath, card.Manifest);
            }

            string sdkDir = _paths.GetSdkDir(formattedTag);
            BringProjectManifest.WriteSdkPropsAtomic(card.ProjectDir, sdkDir);

            HubProjectEntry? entry = _state.Projects.FirstOrDefault(p =>
                string.Equals(p.ProjectDir, card.ProjectDir, BringPaths.PathComparison));
            if (entry != null)
            {
                entry.EngineVersion = normalizedVer;
                _stateStore.Save(_state);
            }

            string whatUpdated = card.HasBproj ? ".bproj and .bring-sdk.props" : ".bring-sdk.props";
            SetStatus($"Switched '{card.Name}' to {formattedTag} ({whatUpdated} updated).", isError: false);
        }
        catch (Exception ex)
        {
            SetStatus($"Failed to update engine version for '{card.Name}': {ex.Message}", isError: true);
        }
    }

    private void TryRegisterProjectPath(string path, bool touchLastOpened, bool showStatus)
    {
        if (!EditorLauncherService.TryResolveProject(
                path,
                out string projectDir,
                out string? bprojPath,
                out BringProjectManifest? manifest,
                out string error) ||
            manifest == null)
        {
            if (showStatus)
            {
                SetStatus(error, isError: true);
            }

            return;
        }

        HubStateStore.UpsertProject(_state, projectDir, manifest, bprojPath, touchLastOpened);
        _stateStore.Save(_state);

        if (showStatus)
        {
            SetStatus($"Added '{manifest.Name}' ({projectDir}).", isError: false);
        }
    }

    private void RebuildProjectCards()
    {
        _allProjects.Clear();
        List<string> installedTags = InstalledSdks.Select(static s => s.Tag).ToList();

        foreach (HubProjectEntry entry in _state.Projects)
        {
            if (!Directory.Exists(entry.ProjectDir))
            {
                continue;
            }

            string? bprojPath = !string.IsNullOrWhiteSpace(entry.BprojPath) && File.Exists(entry.BprojPath)
                ? entry.BprojPath
                : BringProjectManifest.FindInDirectory(entry.ProjectDir);

            BringProjectManifest? manifest = null;
            if (bprojPath != null)
            {
                BringProjectManifest.TryLoadFromFile(bprojPath, out manifest, out _);
            }

            if (manifest == null)
            {
                if (!BringProjectManifest.DetectLegacyProject(entry.ProjectDir, out manifest) || manifest == null)
                {
                    manifest = new BringProjectManifest
                    {
                        Name = entry.Name,
                        EngineVersion = entry.EngineVersion,
                    };
                }
            }

            entry.BprojPath = bprojPath;
            if (!string.IsNullOrWhiteSpace(manifest.EngineVersion))
            {
                entry.EngineVersion = manifest.EngineVersion;
            }

            var card = new ProjectCardViewModel(entry, manifest, installedTags, OnProjectVersionChanged);
            _allProjects.Add(card);
        }

        OnPropertyChanged(nameof(ProjectCountLabel));
        ApplyProjectFilter();
    }

    private void ApplyProjectFilter()
    {
        string query = _searchQuery.Trim();

        IEnumerable<ProjectCardViewModel> queryable = _allProjects;
        if (!string.IsNullOrWhiteSpace(query))
        {
            queryable = queryable.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.ProjectDir.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.SelectedVersionTag.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        List<ProjectCardViewModel> ordered = queryable
            .OrderByDescending(static p => p.Favorite)
            .ThenByDescending(static p => p.LastOpenedUtc ?? DateTimeOffset.MinValue)
            .ThenBy(static p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        FilteredProjects.Clear();
        foreach (ProjectCardViewModel card in ordered)
        {
            FilteredProjects.Add(card);
        }

        OnPropertyChanged(nameof(HasNoProjects));
    }

    private async Task<RemoteReleaseInfo?> TryFindRemoteReleaseAsync(string targetTag)
    {
        string formatted = BringProjectManifest.FormatTag(targetTag);
        RemoteReleaseViewModel? cached = RemoteReleases.FirstOrDefault(r =>
            string.Equals(BringProjectManifest.FormatTag(r.Tag), formatted, StringComparison.OrdinalIgnoreCase));
        if (cached != null)
        {
            return cached.Release;
        }

        await RefreshRemoteReleasesAsync();
        return RemoteReleases
            .FirstOrDefault(r => string.Equals(BringProjectManifest.FormatTag(r.Tag), formatted, StringComparison.OrdinalIgnoreCase))
            ?.Release;
    }

    private async Task<bool> RunInstallReleaseAsync(RemoteReleaseInfo release)
    {
        if (IsBusy)
        {
            return false;
        }

        _activeOpCts?.Dispose();
        _activeOpCts = new CancellationTokenSource();
        IsBusy = true;
        ProgressStage = $"Preparing {release.Tag}";
        ProgressDetail = "Starting download...";
        ProgressValue = 0;
        IsProgressIndeterminate = true;

        var progress = new Progress<InstallProgress>(p =>
        {
            ProgressStage = p.Stage;
            ProgressDetail = p.Detail;
            if (p.Fraction < 0)
            {
                IsProgressIndeterminate = true;
            }
            else
            {
                IsProgressIndeterminate = false;
                ProgressValue = Math.Clamp(p.Fraction * 100.0, 0.0, 100.0);
            }
        });

        try
        {
            await _sdkService.InstallVersionAsync(release, progress, _activeOpCts.Token);
            RefreshInstalledSdks();
            RebuildProjectCards();
            SetStatus($"Successfully installed Bring Engine {release.Tag}.", isError: false);
            return true;
        }
        catch (OperationCanceledException)
        {
            SetStatus($"Installation of {release.Tag} was cancelled.", isError: false);
            return false;
        }
        catch (Exception ex)
        {
            SetStatus($"Failed to install {release.Tag}: {ex.Message}", isError: true);
            return false;
        }
        finally
        {
            IsBusy = false;
            _activeOpCts?.Dispose();
            _activeOpCts = null;
        }
    }

    private async Task<bool> BuildEditorForVersionAsync(string tag)
    {
        if (IsBusy)
        {
            return false;
        }

        _activeOpCts?.Dispose();
        _activeOpCts = new CancellationTokenSource();
        IsBusy = true;
        ProgressStage = $"Building BringEditor {tag}";
        ProgressDetail = "Publishing self-contained BringEditor...";
        ProgressValue = 0;
        IsProgressIndeterminate = true;

        var progress = new Progress<InstallProgress>(p =>
        {
            ProgressStage = p.Stage;
            ProgressDetail = p.Detail;
            if (p.Fraction < 0)
            {
                IsProgressIndeterminate = true;
            }
            else
            {
                IsProgressIndeterminate = false;
                ProgressValue = Math.Clamp(p.Fraction * 100.0, 0.0, 100.0);
            }
        });

        try
        {
            await _sdkService.BuildEditorFromInstalledSdkAsync(tag, progress, _activeOpCts.Token);
            RefreshInstalledSdks();
            RebuildProjectCards();
            SetStatus($"Built BringEditor for {tag}.", isError: false);
            return true;
        }
        catch (OperationCanceledException)
        {
            SetStatus($"BringEditor build for {tag} was cancelled.", isError: false);
            return false;
        }
        catch (Exception ex)
        {
            SetStatus($"Failed to build BringEditor for {tag}: {ex.Message}", isError: true);
            return false;
        }
        finally
        {
            IsBusy = false;
            _activeOpCts?.Dispose();
            _activeOpCts = null;
        }
    }

    private void RefreshRemoteReleaseStatuses()
    {
        if (RemoteReleases.Count == 0)
        {
            return;
        }

        Dictionary<string, InstalledSdkInfo> installedByTag = InstalledSdks
            .ToDictionary(static x => x.Tag, static x => x.Info, StringComparer.OrdinalIgnoreCase);

        List<RemoteReleaseInfo> existing = RemoteReleases.Select(static r => r.Release).ToList();
        RemoteReleases.Clear();
        foreach (RemoteReleaseInfo rel in existing)
        {
            installedByTag.TryGetValue(BringProjectManifest.FormatTag(rel.Tag), out InstalledSdkInfo? local);
            RemoteReleases.Add(new RemoteReleaseViewModel(rel, local));
        }
    }

    private void SetPendingLaunch(LaunchResult? launch)
    {
        _pendingLaunch = launch;
        OnPropertyChanged(nameof(HasPendingLaunch));
        OnPropertyChanged(nameof(PendingLaunchTitle));
        OnPropertyChanged(nameof(PendingLaunchDetail));
        OnPropertyChanged(nameof(HasPendingRequiredTag));
        OnPropertyChanged(nameof(PendingPrimaryButtonText));
    }

    private void SetStatus(string message, bool isError)
    {
        IsStatusError = isError;
        StatusMessage = message;
    }
}
