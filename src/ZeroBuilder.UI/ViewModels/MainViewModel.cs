using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ZeroBuilder.Application.Services;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;
using ZeroBuilder.Infrastructure.Catalog;
using ZeroBuilder.Infrastructure.Logging;
using ZeroBuilder.Infrastructure.Paths;
using ZeroBuilder.Infrastructure.Servicing;
using ZeroBuilder.Infrastructure.System;
using ZeroBuilder.UI.Helpers;

namespace ZeroBuilder.UI.ViewModels;

public sealed class IconPreviewItem(ImageSource image, string label) : ObservableObject
{
    private ImageSource _image = image;
    public ImageSource Image { get => _image; set => SetProperty(ref _image, value); }
    public string Label { get; } = label;
}

public sealed class StarterAppItemViewModel(WingetAppDefinition def, Action onChanged) : ObservableObject
{
    private bool _isSelected;
    private string _pinnedVersion = string.Empty;
    public string Id => def.Id;
    public string Name => def.Name;
    public string Summary => def.Summary;
    public string Category => def.Category;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                onChanged();
            }
        }
    }

    public string PinnedVersion
    {
        get => _pinnedVersion;
        set
        {
            var trimmed = WingetAppCatalog.SanitizeVersion(value) ?? (string.IsNullOrWhiteSpace(value) ? string.Empty : _pinnedVersion);
            if (SetProperty(ref _pinnedVersion, trimmed))
            {
                onChanged();
            }
        }
    }
}

public sealed class WallpaperGalleryItem(
    string filePath,
    string displayName,
    string sourceLabel,
    WallpaperChoice? builtInChoice,
    bool isSelected,
    RemoteWallpaperEntry? remoteEntry = null) : ObservableObject
{
    private ImageSource? _thumbnail;
    private bool _isSelected = isSelected;
    private string _filePath = filePath;

    public string FilePath { get => _filePath; set => SetProperty(ref _filePath, value); }
    public string DisplayName { get; } = displayName;
    public string SourceLabel { get; } = sourceLabel;
    public WallpaperChoice? BuiltInChoice { get; } = builtInChoice;
    public RemoteWallpaperEntry? RemoteEntry { get; } = remoteEntry;
    public bool IsOnline => RemoteEntry is not null;
    public ImageSource? Thumbnail { get => _thumbnail; set => SetProperty(ref _thumbnail, value); }
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
}

public sealed class MainViewModel : ObservableObject
{
    private readonly PortablePathResolver _paths;
    private readonly StructuredLogger _logger;
    private readonly InspectionOrchestrator _orchestrator;
    private readonly ReportAndConfigExporter _exporter;
    private readonly OfflineOptimizationEngine _engine;
    private readonly ModificationMatcher _matcher = new();
    private readonly ReleaseEvaluator _releaseEvaluator = new();
    private readonly DependencyChecker _dependencyChecker = new();
    private readonly ProfilePresetService _presetService = new();
    private readonly GitHubWallpaperCatalogService _remoteWallpaperService = new();
    private readonly DismRunner _dismRunner;
    private readonly DriverInspectorService _driverInspector;

    private readonly ReleaseCatalog _releaseCatalog;
    private readonly IReadOnlyList<ModificationDefinition> _baseCatalog;

    private int _selectedNavIndex;
    private string _selectedIsoPath = string.Empty;
    private string _workDirectory;
    private bool _computeSha256 = true;
    private OutputPathMode _outputPathMode = OutputPathMode.SameAsSourceIso;
    private WallpaperChoice _wallpaperChoice = WallpaperChoice.Wallpaper1;
    private bool _applyCustomStyle = true;
    private ThemeModeChoice _themeMode = ThemeModeChoice.Dark;
    private TaskbarAlignmentChoice _taskbarAlignment = TaskbarAlignmentChoice.Center;
    private bool _hideTaskbarSearch;
    private bool _hideTaskViewButton = true;
    private bool _hideWidgetsButton = true;
    private bool _hideChatButton = true;
    private string _accentColorHex = "Default";
    private string _customWallpaperPath = string.Empty;
    private ImageSource? _wallpaperPreviewImage;
    private bool _showFileExtensions = true;
    private bool _showHiddenFiles;
    private bool _openExplorerToThisPc = true;
    private bool _useCompactExplorerView;
    private bool _useClassicContextMenu;
    private bool _enableTaskbarEndTask = true;
    private SystemIconPackChoice _iconPack = SystemIconPackChoice.WindowsDefault;
    private string _iconTintHex = "Default";
    private double _iconTintHue = 217.0;
    private double _iconTintSaturation = 75.0;
    private bool _updatingTintControls;
    private readonly List<CachedIconSource> _previewIconSources = [];
    private readonly List<CachedIconSource> _allIconSources = [];
    private byte[] _tintScratchBuffer = [];
    private string _lastAppliedAllIconsTintHex = "Default";
    private readonly List<WallpaperGalleryItem> _allWallpaperItems = [];
    private bool _isWallpaperGalleryOpen;
    private string _wallpaperSearch = string.Empty;
    private string _wallpaperSourceFilter = "All";
    private string _customWallpaperFolderPath = string.Empty;
    private int _wallpaperThumbLoadVersion;
    private bool _wallpaperThumbsStartedForCurrentVersion;
    private bool _isLoadingOnlineWallpapers;
    private bool _hasOnlineWallpapersLoaded;
    private string _onlineWallpaperStatusText = string.Empty;
    private CancellationTokenSource? _onlineThumbCts;
    private IsoBuildMode _isoBuildMode = IsoBuildMode.FastLightIso;
    private AccountSetupMode _accountMode = AccountSetupMode.ProjectZeroFirstBootSetup;
    private string _computerName = "ProjectZero";
    private bool _enableClipboardHistory = true;
    private bool _enableStorageSenseDaily = true;
    private bool _bypassHardwareRequirements;
    private bool _trimOtherEditions;
    private bool _enableCompactOs = true;
    private bool _disableReservedStorage = true;
    private bool _splitInstallWimForFat32;
    private string _driverFolderPath = string.Empty;
    private bool _injectDriversToWinPe = true;
    private DriverFolderAuditResult? _driverAudit;
    private CancellationTokenSource? _driverAuditCts;
    private bool _isPreBuildDiffExpanded;
    private ServicingExecutionReport? _lastServicingReport;
    private string _lastServicingSummary = string.Empty;
    private DependencyCheckResult _dependencyCheck = new(true, []);

    private PreflightReport? _preflightReport;
    private IsoInspectionSummary? _isoSummary;
    private WindowsEditionInfo? _selectedEdition;
    private ServicingCheckResult? _servicingResult;
    private ImageInventory? _imageInventory;

    private string _statusMessage = "Ready — select an official Windows 11 ISO to begin.";
    private double _progressValue;
    private bool _isBusy;
    private bool _isCanceling;
    private AsyncRelayCommand? _activeAsyncCommand;
    private bool _isIconGalleryOpen;
    private readonly AsyncRelayCommand _cleanWorkCacheCommand;

    private string _inventorySearch = string.Empty;
    private string _modSearch = string.Empty;
    private string _modFilter = "All";
    private ModificationItemViewModel? _selectedModification;
    private string _logLevelFilter = "All";
    private string _lastExportResult = string.Empty;

    public MainViewModel(
        PortablePathResolver paths,
        StructuredLogger logger,
        JsonCatalogLoader catalogLoader,
        InspectionOrchestrator orchestrator,
        ReportAndConfigExporter exporter,
        OfflineOptimizationEngine engine,
        DismRunner dismRunner,
        string? initialIsoPath)
    {
        _paths = paths;
        _logger = logger;
        _orchestrator = orchestrator;
        _exporter = exporter;
        _engine = engine;
        _dismRunner = dismRunner;
        _driverInspector = new DriverInspectorService(logger);
        _workDirectory = OfflineOptimizationEngine.ResolveWorkDirectory(paths.DefaultWorkDirectory);

        _releaseCatalog = catalogLoader.LoadReleaseCatalog(paths.CatalogDirectory);
        _baseCatalog = catalogLoader.LoadModifications(paths.CatalogDirectory);

        foreach (var entry in _logger.GetSnapshot())
        {
            AllLogEntries.Add(entry);
        }
        _logger.EntryLogged += OnLoggerEntryLogged;

        BrowseIsoCommand = new RelayCommand(BrowseIso, () => !IsBusy);
        ClearIsoCommand = new RelayCommand(ClearIso, () => !IsBusy && HasSelectedIso);
        BrowseWorkDirCommand = new RelayCommand(BrowseWorkDirectory, () => !IsBusy);
        BrowseCustomWallpaperCommand = new RelayCommand(BrowseCustomWallpaper, () => !IsBusy);
        RestartAsAdminCommand = new RelayCommand(RestartAsAdministrator);
        OpenLogsFolderCommand = new RelayCommand(OpenLogsFolder);
        OpenOutputFolderCommand = new RelayCommand(OpenOutputFolder);
        OpenGitHubCommand = new RelayCommand(OpenGitHub);
        OpenShellWallpapersRepoCommand = new RelayCommand(OpenShellWallpapersRepo);
        OpenDocsUrlCommand = new RelayCommand(OpenSelectedModificationDocs, () => !string.IsNullOrWhiteSpace(SelectedModification?.Def.MicrosoftDocsUrl));

        ContinueToCustomizeCommand = new RelayCommand(() => SelectedNavIndex = 1);
        ContinueToPrivacyCommand = new RelayCommand(() => SelectedNavIndex = 2);
        ContinueToStyleCommand = new RelayCommand(() => SelectedNavIndex = 3);
        ContinueToExportCommand = new RelayCommand(() => SelectedNavIndex = 4);
        BackToSourceCommand = new RelayCommand(() => SelectedNavIndex = 0);
        BackToCustomizeCommand = new RelayCommand(() => SelectedNavIndex = 1);
        BackToPrivacyCommand = new RelayCommand(() => SelectedNavIndex = 2);
        BackToStyleCommand = new RelayCommand(() => SelectedNavIndex = 3);
        PrivacyRecommendedCommand = new RelayCommand(() => SetPrivacy(recommended: true), () => !IsBusy);
        PrivacyAllOffCommand = new RelayCommand(() => SetPrivacy(recommended: false), () => !IsBusy);

        ApplySafeDefaultsCommand = new RelayCommand(ApplySafeDefaults, () => !IsBusy);
        ApplyBalancedPrivacyCommand = new RelayCommand(() => ApplyProfile(ConfigurationProfileKind.BalancedPrivacy, "Balanced privacy"), () => !IsBusy);
        ApplyGamingCleanCommand = new RelayCommand(() => ApplyProfile(ConfigurationProfileKind.GamingClean, "Gaming clean"), () => !IsBusy);
        ApplyMaximumCleanCommand = new RelayCommand(() => ApplyProfile(ConfigurationProfileKind.MaximumClean, "Max clean (safe)"), () => !IsBusy);
        RejectAllCommand = new RelayCommand(RejectAllModifications, () => !IsBusy);
        CancelOperationCommand = new RelayCommand(CancelActiveOperation, () => IsBusy && !_isCanceling);

        RefreshPreflightCommand = new AsyncRelayCommand(RunPreflightInternalAsync, () => !IsBusy);
        InspectIsoCommand = new AsyncRelayCommand(InspectIsoInternalAsync, () => !IsBusy && File.Exists(SelectedIsoPath));
        RunDeepInventoryCommand = new AsyncRelayCommand(RunDeepInventoryInternalAsync, () => !IsBusy && SelectedEdition is not null && IsElevated);
        ExportConfigCommand = new AsyncRelayCommand(ExportConfigInternalAsync, () => !IsBusy && IsoSummary is not null && SelectedEdition is not null);
        ExportReportCommand = new AsyncRelayCommand(ExportReportInternalAsync, () => !IsBusy && IsoSummary is not null && SelectedEdition is not null && ServicingResult is not null);
        ExportAllCommand = new AsyncRelayCommand(ExportAllInternalAsync, () => !IsBusy && IsoSummary is not null && SelectedEdition is not null && ServicingResult is not null);
        RunDryRunCommand = new AsyncRelayCommand(RunDryRunInternalAsync, () => !IsBusy && IsoSummary is not null && SelectedEdition is not null);
        RunOptimizationEngineCommand = new AsyncRelayCommand(RunOptimizationEngineInternalAsync, () => !IsBusy && IsoSummary is not null && SelectedEdition is not null && IsElevated && DependencyCheck.CanProceed);
        BuildIsoCommand = new AsyncRelayCommand(BuildBootableIsoInternalAsync, () => !IsBusy && IsoSummary is not null && SelectedEdition is not null && DependencyCheck.CanProceed && (IsFastIsoMode || IsElevated));
        _cleanWorkCacheCommand = new AsyncRelayCommand(CleanWorkCacheInternalAsync, () => !IsBusy);
        CleanWorkCacheCommand = _cleanWorkCacheCommand;
        OpenIconGalleryCommand = new RelayCommand(() => IsIconGalleryOpen = true, () => AllProjectZeroIcons.Count > 0);
        CloseIconGalleryCommand = new RelayCommand(() => IsIconGalleryOpen = false);
        SelectIconTintPresetCommand = new RelayCommand<string>(SelectIconTintPreset);
        OpenWallpaperGalleryCommand = new RelayCommand(OpenWallpaperGallery);
        CloseWallpaperGalleryCommand = new RelayCommand(() => IsWallpaperGalleryOpen = false);
        BrowseWallpaperFolderCommand = new RelayCommand(BrowseWallpaperFolder, () => !IsBusy);
        SelectWallpaperItemCommand = new RelayCommand<WallpaperGalleryItem>(SelectWallpaperGalleryItem);
        LoadOnlineWallpapersCommand = new AsyncRelayCommand(ct => LoadOnlineWallpapersInternalAsync(forceRefresh: false, ct), () => !IsBusy && !IsLoadingOnlineWallpapers);
        LoadConfigCommand = new AsyncRelayCommand(ct => LoadConfigInternalAsync(ct, LoadConfigCommand), () => !IsBusy);
        ImportPresetCommand = new AsyncRelayCommand(ct => LoadConfigInternalAsync(ct, ImportPresetCommand), () => !IsBusy);
        ExportPresetCommand = new AsyncRelayCommand(ExportPresetInternalAsync, () => !IsBusy);
        CopyPreBuildDiffCommand = new RelayCommand(CopyPreBuildDiff);
        ExportPreBuildDiffCommand = new AsyncRelayCommand(ExportPreBuildDiffInternalAsync, () => !IsBusy);
        TogglePreBuildDiffCommand = new RelayCommand(() => IsPreBuildDiffExpanded = !IsPreBuildDiffExpanded);
        CheckOrphanedMountsCommand = new AsyncRelayCommand(CheckOrphanedMountsInternalAsync, () => !IsBusy);
        BrowseDriverFolderCommand = new RelayCommand(BrowseDriverFolder, () => !IsBusy);
        ClearDriverFolderCommand = new RelayCommand(() => DriverFolderPath = string.Empty, () => !IsBusy && HasDriverFolder);
        ExportHostDriversCommand = new AsyncRelayCommand(ExportHostDriversInternalAsync, () => !IsBusy);
        ClearStarterAppsCommand = new RelayCommand(ClearStarterApps, () => !IsBusy && HasSelectedStarterApps);
        ToggleVersionPinsCommand = new RelayCommand(() => IsVersionPinsExpanded = !IsVersionPinsExpanded);

        foreach (var app in WingetAppCatalog.All)
        {
            StarterApps.Add(new StarterAppItemViewModel(app, NotifyStarterAppsChanged));
        }

        RebuildEvaluatedModifications(null);
        RefreshFilteredLogs();
        LoadWallpaperGalleryItems();
        RefreshWallpaperPreview();
        LoadIconPreviews();
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(StyleAndAccountSummaryText) or nameof(WallpaperChoice))
            {
                OnPropertyChanged(nameof(LookSummaryText));
                OnPropertyChanged(nameof(AccountSummaryText));
            }
            if (e.PropertyName is nameof(StyleAndAccountSummaryText) or nameof(LookSummaryText) or nameof(AccountSummaryText)
                or nameof(SelectedEdition) or nameof(IsoSummary) or nameof(IsFastIsoMode) or nameof(IsFullWimMode)
                or nameof(TrimOtherEditions) or nameof(BypassHardwareRequirements) or nameof(EnableCompactOs)
                or nameof(DisableReservedStorage) or nameof(SplitInstallWimForFat32) or nameof(DriverFolderPath)
                or nameof(InjectDriversToWinPe) or nameof(DriverAudit) or nameof(IconPack) or nameof(IconTintHex)
                or nameof(StarterAppsSummaryText) or nameof(AppsRemovedCount) or nameof(PrivacyEnabledCount))
            {
                OnPropertyChanged(nameof(PreBuildDiffText));
                OnPropertyChanged(nameof(PreBuildDiffCompactSummary));
            }
        };

        if (!string.IsNullOrWhiteSpace(initialIsoPath) && File.Exists(initialIsoPath))
        {
            SelectedIsoPath = initialIsoPath;
            TriggerAutoInspect();
        }

        _ = RunPreflightInternalAsync(CancellationToken.None);
    }

    // Navigation: 0=Source, 1=Customize, 2=Style & Account, 3=Review & Export, 4=Image Inventory, 5=Settings & Logs
    public int SelectedNavIndex
    {
        get => _selectedNavIndex;
        set => SetProperty(ref _selectedNavIndex, value);
    }

    private bool _demoElevated;
    private bool _demoHasSelectedIso;
    public string AppRootDisplay => _paths.AppRoot;
    public string AppVersionDisplay => $"v{ReportAndConfigExporter.BuilderVersion}";
    public bool IsElevated => _demoElevated || HostPreflightInspector.IsProcessElevated();
    public string ElevationPillText => IsElevated ? "Administrator" : "Run as Admin";
    public bool ShowRestartAsAdminButton => !IsElevated;

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public double ProgressValue
    {
        get => _progressValue;
        set => SetProperty(ref _progressValue, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RaiseCommandStates();
            }
        }
    }

    // Source / ISO State
    public string SelectedIsoPath
    {
        get => _selectedIsoPath;
        set
        {
            if (SetProperty(ref _selectedIsoPath, value))
            {
                OnPropertyChanged(nameof(HasSelectedIso));
                OnPropertyChanged(nameof(IsEmptyIsoState));
                OnPropertyChanged(nameof(SelectedIsoFileName));
                OnPropertyChanged(nameof(SelectedIsoFolder));
                OnPropertyChanged(nameof(SelectedIsoSizeText));
                OnPropertyChanged(nameof(ResolvedOutputDirectoryPreview));
                OnPropertyChanged(nameof(PlannedOutputIsoPreview));
                RaiseCommandStates();
            }
        }
    }

    public bool HasSelectedIso => _demoHasSelectedIso || (!string.IsNullOrWhiteSpace(SelectedIsoPath) && File.Exists(SelectedIsoPath));
    public bool IsEmptyIsoState => !HasSelectedIso;
    public string SelectedIsoFileName => HasSelectedIso ? Path.GetFileName(SelectedIsoPath) : string.Empty;
    public string SelectedIsoFolder => HasSelectedIso ? (Path.GetDirectoryName(SelectedIsoPath) ?? string.Empty) : string.Empty;
    public string SelectedIsoSizeText
    {
        get
        {
            if (!HasSelectedIso) return string.Empty;
            if (_demoHasSelectedIso && IsoSummary is not null) return $"{IsoSummary.IsoSizeGb:N2} GB";
            if (!File.Exists(SelectedIsoPath)) return string.Empty;
            var gb = new FileInfo(SelectedIsoPath).Length / (1024d * 1024d * 1024d);
            return $"{gb:N2} GB";
        }
    }

    public string WorkDirectory
    {
        get => _workDirectory;
        set => SetProperty(ref _workDirectory, value);
    }

    public bool ComputeSha256
    {
        get => _computeSha256;
        set => SetProperty(ref _computeSha256, value);
    }

    public bool OutputSameAsSourceIso
    {
        get => _outputPathMode == OutputPathMode.SameAsSourceIso;
        set
        {
            if (value)
            {
                _outputPathMode = OutputPathMode.SameAsSourceIso;
                OnPropertyChanged();
                OnPropertyChanged(nameof(OutputPortableFolder));
                OnPropertyChanged(nameof(ResolvedOutputDirectoryPreview));
                OnPropertyChanged(nameof(PlannedOutputIsoPreview));
            }
        }
    }

    public bool OutputPortableFolder
    {
        get => _outputPathMode == OutputPathMode.PortableOutputFolder;
        set
        {
            if (value)
            {
                _outputPathMode = OutputPathMode.PortableOutputFolder;
                OnPropertyChanged();
                OnPropertyChanged(nameof(OutputSameAsSourceIso));
                OnPropertyChanged(nameof(ResolvedOutputDirectoryPreview));
                OnPropertyChanged(nameof(PlannedOutputIsoPreview));
            }
        }
    }

    public string ResolvedOutputDirectoryPreview =>
        _paths.ResolveOutputDirectory(_outputPathMode, HasSelectedIso ? SelectedIsoPath : null);

    public string PlannedOutputIsoPreview
    {
        get
        {
            var isoName = HasSelectedIso ? Path.GetFileName(SelectedIsoPath) : "Win11_26H2_x64.iso";
            return Path.Combine(ResolvedOutputDirectoryPreview, ReportAndConfigExporter.BuildPlannedOutputIsoFileName(isoName, SelectedEdition, ServicingResult));
        }
    }

    public ObservableCollection<PreflightCheckItem> PreflightChecks { get; } = [];
    public PreflightReport? PreflightReport
    {
        get => _preflightReport;
        private set
        {
            if (SetProperty(ref _preflightReport, value))
            {
                OnPropertyChanged(nameof(AdkStatusText));
            }
        }
    }

    public string AdkStatusText => PreflightReport?.HasAdkOscdimg == true
        ? "Windows ADK oscdimg.exe is installed (dual BIOS + UEFI). Built-in IMAPI2 is also ready for Fast ISO builds."
        : "Built-in Windows IMAPI2 ISO engine is ready (dual BIOS + UEFI boot, zero Windows ADK needed).";

    public void SeedDemoCaptureState()
    {
        _demoElevated = true;
        _demoHasSelectedIso = true;
        _selectedIsoPath = @"C:\ISO\Win11_24H2_English_x64.iso";

        var editions = new List<WindowsEditionInfo>
        {
            new(1, "Windows 11 Home", "Windows 11 Home", "x64", "10.0.26100", 26100, 1742, 17_380_000_000L, "Client", ["en-US"]),
            new(4, "Windows 11 Education", "Windows 11 Education", "x64", "10.0.26100", 26100, 1742, 17_820_000_000L, "Client", ["en-US"]),
            new(6, "Windows 11 Pro", "Windows 11 Pro", "x64", "10.0.26100", 26100, 1742, 18_040_000_000L, "Client", ["en-US"])
        };

        Editions.Clear();
        foreach (var ed in editions)
        {
            Editions.Add(ed);
        }

        IsoSummary = new IsoInspectionSummary(
            IsoPath: _selectedIsoPath,
            IsoFileName: "Win11_24H2_English_x64.iso",
            IsoSizeBytes: 5_819_596_800L,
            Sha256Hash: "b56b911418a263f712a1c42f8b0c9d3f4a8e7c10d2b6f3e9a54c1e8b7d20a9c4",
            ImageSourceKind: ImageSourceKind.Wim,
            ImageRelativePath: @"sources\install.wim",
            HasBiosBoot: true,
            HasUefiBoot: true,
            Editions: editions,
            RequiresElevation: false,
            Warnings: []);

        SelectedEdition = editions[2];
        ApplyBalancedPrivacyCommand.Execute(null);
        IconPack = SystemIconPackChoice.ProjectZeroMinimal;
        IconTintHex = "Default";
        ComputerName = "Workstation";

        OnPropertyChanged(nameof(IsElevated));
        OnPropertyChanged(nameof(ElevationPillText));
        OnPropertyChanged(nameof(ShowRestartAsAdminButton));
        OnPropertyChanged(nameof(HasSelectedIso));
        OnPropertyChanged(nameof(IsEmptyIsoState));
        OnPropertyChanged(nameof(SelectedIsoFileName));
        OnPropertyChanged(nameof(SelectedIsoFolder));
        OnPropertyChanged(nameof(SelectedIsoSizeText));
        OnPropertyChanged(nameof(HasEditions));
        OnPropertyChanged(nameof(NeedsElevationBanner));
        StatusMessage = "Win11_24H2_English_x64.iso verified — Windows 11 Pro (x64, Build 26100) ready to build.";
    }

    public IsoInspectionSummary? IsoSummary
    {
        get => _isoSummary;
        private set
        {
            if (SetProperty(ref _isoSummary, value))
            {
                OnPropertyChanged(nameof(HasIsoSummary));
                OnPropertyChanged(nameof(NeedsInspection));
                OnPropertyChanged(nameof(NeedsElevationBanner));
                OnPropertyChanged(nameof(HasEditions));
                OnPropertyChanged(nameof(IsoMetaLine));
                OnPropertyChanged(nameof(IsoShaShort));
                RaiseCommandStates();
            }
        }
    }

    public bool HasIsoSummary => IsoSummary is not null;
    public bool NeedsInspection => HasSelectedIso && IsoSummary is null;
    public bool NeedsElevationBanner => IsoSummary?.RequiresElevation == true || (HasSelectedIso && !IsElevated);
    public bool HasEditions => Editions.Count > 0;

    public string IsoMetaLine => IsoSummary is null
        ? SelectedIsoSizeText
        : $"{IsoSummary.IsoSizeGb:N2} GB · {IsoSummary.ImageRelativePath ?? "No WIM/ESD"} · {(IsoSummary.HasUefiBoot ? "UEFI Boot" : "No UEFI")}";

    public string IsoShaShort => IsoSummary?.Sha256Hash is { Length: >= 12 } h
        ? $"SHA-256 {h[..12]}…"
        : "Checksum skipped";

    public ObservableCollection<WindowsEditionInfo> Editions { get; } = [];

    public WindowsEditionInfo? SelectedEdition
    {
        get => _selectedEdition;
        set
        {
            if (SetProperty(ref _selectedEdition, value))
            {
                ServicingResult = value is not null ? _releaseEvaluator.Evaluate(value, _releaseCatalog) : null;
                OnPropertyChanged(nameof(HasSelectedEdition));
                OnPropertyChanged(nameof(PlannedOutputIsoPreview));
                RaiseCommandStates();
            }
        }
    }

    public bool HasSelectedEdition => SelectedEdition is not null;

    public ServicingCheckResult? ServicingResult
    {
        get => _servicingResult;
        private set
        {
            if (SetProperty(ref _servicingResult, value))
            {
                OnPropertyChanged(nameof(HasServicingWarnings));
                OnPropertyChanged(nameof(ServicingWarningsText));
                RaiseCommandStates();
            }
        }
    }

    public bool HasServicingWarnings => ServicingResult is { Warnings.Count: > 0 };

    public string ServicingWarningsText =>
        ServicingResult is { Warnings.Count: > 0 }
            ? string.Join(Environment.NewLine, ServicingResult.Warnings)
            : string.Empty;

    // Inventory View
    public string InventorySearch
    {
        get => _inventorySearch;
        set
        {
            if (SetProperty(ref _inventorySearch, value))
            {
                RefreshFilteredInventory();
            }
        }
    }

    public ImageInventory? ImageInventory
    {
        get => _imageInventory;
        private set
        {
            if (SetProperty(ref _imageInventory, value))
            {
                OnPropertyChanged(nameof(HasInventory));
                OnPropertyChanged(nameof(InventorySummaryText));
                OnPropertyChanged(nameof(AppxTabHeader));
                OnPropertyChanged(nameof(FeaturesTabHeader));
                OnPropertyChanged(nameof(CapabilitiesTabHeader));
                OnPropertyChanged(nameof(PackagesTabHeader));
                RefreshFilteredInventory();
            }
        }
    }

    public bool HasInventory => ImageInventory is not null;

    public string InventorySummaryText => ImageInventory is null
        ? "Run a deep read-only scan on the Source step to inspect every provisioned app, feature, capability, and package inside your image."
        : $"Read-only scan of {ImageInventory.EditionName} · {ImageInventory.CapturedUtc.ToLocalTime():HH:mm:ss}";

    public string AppxTabHeader => ImageInventory is null ? "Provisioned apps" : $"Provisioned apps ({ImageInventory.ProvisionedApps.Count})";
    public string FeaturesTabHeader => ImageInventory is null ? "Optional features" : $"Optional features ({ImageInventory.Features.Count})";
    public string CapabilitiesTabHeader => ImageInventory is null ? "Capabilities" : $"Capabilities ({ImageInventory.Capabilities.Count})";
    public string PackagesTabHeader => ImageInventory is null || ImageInventory.Packages.Count == 0 ? "Packages (not scanned)" : $"Packages ({ImageInventory.Packages.Count})";

    public ObservableCollection<ProvisionedAppxItem> FilteredAppx { get; } = [];
    public ObservableCollection<WindowsFeatureItem> FilteredFeatures { get; } = [];
    public ObservableCollection<WindowsCapabilityItem> FilteredCapabilities { get; } = [];
    public ObservableCollection<WindowsPackageItem> FilteredPackages { get; } = [];

    // Customize View
    private readonly List<ModificationItemViewModel> _allModifications = [];
    public ObservableCollection<ModificationItemViewModel> FilteredModifications { get; } = [];

    public string ModSearch
    {
        get => _modSearch;
        set
        {
            if (SetProperty(ref _modSearch, value))
            {
                RefreshFilteredModifications();
            }
        }
    }

    public string ModFilter
    {
        get => _modFilter;
        set
        {
            if (SetProperty(ref _modFilter, value))
            {
                OnPropertyChanged(nameof(IsFilterAll));
                OnPropertyChanged(nameof(IsFilterSafe));
                OnPropertyChanged(nameof(IsFilterOptional));
                OnPropertyChanged(nameof(IsFilterProtected));
                OnPropertyChanged(nameof(IsFilterDetected));
                RefreshFilteredModifications();
            }
        }
    }

    public bool IsFilterAll { get => ModFilter == "All"; set { if (value) ModFilter = "All"; } }
    public bool IsFilterSafe { get => ModFilter == "Safe"; set { if (value) ModFilter = "Safe"; } }
    public bool IsFilterOptional { get => ModFilter == "Optional"; set { if (value) ModFilter = "Optional"; } }
    public bool IsFilterProtected { get => ModFilter == "Protected"; set { if (value) ModFilter = "Protected"; } }
    public bool IsFilterDetected { get => ModFilter == "Detected"; set { if (value) ModFilter = "Detected"; } }

    public ModificationItemViewModel? SelectedModification
    {
        get => _selectedModification;
        set
        {
            if (SetProperty(ref _selectedModification, value))
            {
                OpenDocsUrlCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public int ApprovedCount => _allModifications.Count(m => m.IsApproved && !m.IsLocked);
    public int ProtectedCount => _allModifications.Count(m => m.IsLocked);
    public int KeptCount => _allModifications.Count(m => !m.IsApproved && !m.IsLocked);
    public int ExperimentalApprovedCount => _allModifications.Count(m => m.IsApproved && m.Def.Experimental);

    public string LastExportResult
    {
        get => _lastExportResult;
        set
        {
            if (SetProperty(ref _lastExportResult, value))
            {
                OnPropertyChanged(nameof(HasLastExport));
            }
        }
    }

    public bool HasLastExport => !string.IsNullOrWhiteSpace(LastExportResult);

    public WallpaperChoice WallpaperChoice
    {
        get => _wallpaperChoice;
        set
        {
            if (SetProperty(ref _wallpaperChoice, value))
            {
                OnPropertyChanged(nameof(IsWallpaperNone));
                OnPropertyChanged(nameof(IsWallpaper1));
                OnPropertyChanged(nameof(IsWallpaper2));
                OnPropertyChanged(nameof(IsWallpaperCustom));
                OnPropertyChanged(nameof(SelectedWallpaperDisplayName));
                OnPropertyChanged(nameof(SelectedWallpaperSourceText));
                UpdateWallpaperSelectionFlags();
                RefreshWallpaperPreview();
                RefreshDependencyChecks();
            }
        }
    }

    public bool IsWallpaperNone { get => WallpaperChoice == WallpaperChoice.None; set { if (value) WallpaperChoice = WallpaperChoice.None; } }
    public bool IsWallpaper1 { get => WallpaperChoice == WallpaperChoice.Wallpaper1; set { if (value) WallpaperChoice = WallpaperChoice.Wallpaper1; } }
    public bool IsWallpaper2 { get => WallpaperChoice == WallpaperChoice.Wallpaper2; set { if (value) WallpaperChoice = WallpaperChoice.Wallpaper2; } }
    public bool IsWallpaperCustom { get => WallpaperChoice == WallpaperChoice.Custom; set { if (value) WallpaperChoice = WallpaperChoice.Custom; } }

    public string CustomWallpaperPath
    {
        get => _customWallpaperPath;
        set
        {
            if (SetProperty(ref _customWallpaperPath, value))
            {
                RefreshWallpaperPreview();
                OnPropertyChanged(nameof(SelectedWallpaperDisplayName));
                OnPropertyChanged(nameof(SelectedWallpaperSourceText));
                OnPropertyChanged(nameof(LookSummaryText));
                UpdateWallpaperSelectionFlags();
                RefreshDependencyChecks();
            }
        }
    }

    public ObservableCollection<WallpaperGalleryItem> FilteredWallpapers { get; } = [];

    public bool IsWallpaperGalleryOpen
    {
        get => _isWallpaperGalleryOpen;
        set
        {
            if (SetProperty(ref _isWallpaperGalleryOpen, value))
            {
                if (value)
                {
                    StartWallpaperThumbnailDecodeIfNeeded();
                    if (WallpaperSourceFilter == "Online")
                    {
                        StartOnlineWallpaperThumbnailsIfNeeded();
                    }
                }
                else
                {
                    CancelOnlineThumbnailDownloads();
                }
            }
        }
    }

    public string WallpaperSearch
    {
        get => _wallpaperSearch;
        set { if (SetProperty(ref _wallpaperSearch, value)) RefreshFilteredWallpapers(); }
    }

    public string WallpaperSourceFilter
    {
        get => _wallpaperSourceFilter;
        set
        {
            if (SetProperty(ref _wallpaperSourceFilter, value))
            {
                OnPropertyChanged(nameof(IsWallpaperFilterAll));
                OnPropertyChanged(nameof(IsWallpaperFilterBuiltIn));
                OnPropertyChanged(nameof(IsWallpaperFilterFolder));
                OnPropertyChanged(nameof(IsWallpaperFilterOnline));
                RefreshFilteredWallpapers();

                if (value == "Online")
                {
                    if (!_hasOnlineWallpapersLoaded && !_isLoadingOnlineWallpapers)
                    {
                        _ = EnsureOnlineWallpapersLoadedAsync();
                    }
                    else
                    {
                        StartOnlineWallpaperThumbnailsIfNeeded();
                    }
                }
            }
        }
    }

    public bool IsWallpaperFilterAll { get => WallpaperSourceFilter == "All"; set { if (value) WallpaperSourceFilter = "All"; } }
    public bool IsWallpaperFilterBuiltIn { get => WallpaperSourceFilter == "Built-in"; set { if (value) WallpaperSourceFilter = "Built-in"; } }
    public bool IsWallpaperFilterFolder { get => WallpaperSourceFilter == "Folder"; set { if (value) WallpaperSourceFilter = "Folder"; } }
    public bool IsWallpaperFilterOnline { get => WallpaperSourceFilter == "Online"; set { if (value) WallpaperSourceFilter = "Online"; } }

    public bool IsLoadingOnlineWallpapers
    {
        get => _isLoadingOnlineWallpapers;
        private set
        {
            if (SetProperty(ref _isLoadingOnlineWallpapers, value))
            {
                LoadOnlineWallpapersCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasOnlineWallpapersLoaded
    {
        get => _hasOnlineWallpapersLoaded;
        private set => SetProperty(ref _hasOnlineWallpapersLoaded, value);
    }

    public string OnlineWallpaperStatusText
    {
        get => _onlineWallpaperStatusText;
        private set
        {
            if (SetProperty(ref _onlineWallpaperStatusText, value))
            {
                OnPropertyChanged(nameof(HasOnlineWallpaperStatus));
            }
        }
    }

    public bool HasOnlineWallpaperStatus => !string.IsNullOrWhiteSpace(OnlineWallpaperStatusText);

    public string CustomWallpaperFolderPath => _customWallpaperFolderPath;
    public bool HasCustomWallpaperFolder => !string.IsNullOrWhiteSpace(_customWallpaperFolderPath) && Directory.Exists(_customWallpaperFolderPath);
    public string CustomWallpaperFolderName => HasCustomWallpaperFolder
        ? (Path.GetFileName(_customWallpaperFolderPath).Equals("images", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileName(Path.GetDirectoryName(_customWallpaperFolderPath) ?? _customWallpaperFolderPath)
            : Path.GetFileName(_customWallpaperFolderPath))
        : "Folder";

    public string SelectedWallpaperDisplayName => WallpaperChoice switch
    {
        WallpaperChoice.None => "Windows 11 Bloom (Default)",
        WallpaperChoice.Wallpaper1 => "Obsidian Bloom (4K)",
        WallpaperChoice.Wallpaper2 => "Graphite Wave (4K)",
        WallpaperChoice.Custom when !string.IsNullOrWhiteSpace(CustomWallpaperPath) => WallpaperAssetResolver.FormatDisplayName(CustomWallpaperPath),
        _ => "Custom wallpaper"
    };

    public string SelectedWallpaperSourceText => WallpaperChoice switch
    {
        WallpaperChoice.None => "Inbox Windows default",
        WallpaperChoice.Wallpaper1 or WallpaperChoice.Wallpaper2 => "Bundled 4K Project Zero wallpaper",
        WallpaperChoice.Custom when !string.IsNullOrWhiteSpace(CustomWallpaperPath) => Path.GetFileName(CustomWallpaperPath),
        _ => "Select an image or browse gallery"
    };

    public ImageSource? WallpaperPreviewImage
    {
        get => _wallpaperPreviewImage;
        private set
        {
            if (SetProperty(ref _wallpaperPreviewImage, value))
            {
                OnPropertyChanged(nameof(HasWallpaperPreview));
            }
        }
    }

    public bool HasWallpaperPreview => WallpaperPreviewImage is not null;

    public bool ApplyCustomStyle
    {
        get => _applyCustomStyle;
        set
        {
            if (SetProperty(ref _applyCustomStyle, value))
            {
                OnPropertyChanged(nameof(LookSummaryText));
                OnPropertyChanged(nameof(StyleAndAccountSummaryText));
                RefreshDependencyChecks();
            }
        }
    }

    public bool IsDarkTheme
    {
        get => _themeMode == ThemeModeChoice.Dark;
        set
        {
            if (value)
            {
                _themeMode = ThemeModeChoice.Dark;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsLightTheme));
                OnPropertyChanged(nameof(StyleAndAccountSummaryText));
            }
        }
    }

    public bool IsLightTheme
    {
        get => _themeMode == ThemeModeChoice.Light;
        set
        {
            if (value)
            {
                _themeMode = ThemeModeChoice.Light;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsDarkTheme));
                OnPropertyChanged(nameof(StyleAndAccountSummaryText));
            }
        }
    }

    public bool IsTaskbarCenter
    {
        get => _taskbarAlignment == TaskbarAlignmentChoice.Center;
        set
        {
            if (value)
            {
                _taskbarAlignment = TaskbarAlignmentChoice.Center;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsTaskbarLeft));
                OnPropertyChanged(nameof(StyleAndAccountSummaryText));
            }
        }
    }

    public bool IsTaskbarLeft
    {
        get => _taskbarAlignment == TaskbarAlignmentChoice.Left;
        set
        {
            if (value)
            {
                _taskbarAlignment = TaskbarAlignmentChoice.Left;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsTaskbarCenter));
                OnPropertyChanged(nameof(StyleAndAccountSummaryText));
            }
        }
    }

    public bool HideTaskbarSearch { get => _hideTaskbarSearch; set => SetProperty(ref _hideTaskbarSearch, value); }
    public bool HideTaskViewButton { get => _hideTaskViewButton; set => SetProperty(ref _hideTaskViewButton, value); }
    public bool HideWidgetsButton { get => _hideWidgetsButton; set => SetProperty(ref _hideWidgetsButton, value); }
    public bool HideChatButton { get => _hideChatButton; set => SetProperty(ref _hideChatButton, value); }

    public bool ShowFileExtensions
    {
        get => _showFileExtensions;
        set { if (SetProperty(ref _showFileExtensions, value)) OnPropertyChanged(nameof(LookSummaryText)); }
    }
    public bool ShowHiddenFiles
    {
        get => _showHiddenFiles;
        set { if (SetProperty(ref _showHiddenFiles, value)) OnPropertyChanged(nameof(LookSummaryText)); }
    }
    public bool OpenExplorerToThisPc
    {
        get => _openExplorerToThisPc;
        set { if (SetProperty(ref _openExplorerToThisPc, value)) OnPropertyChanged(nameof(LookSummaryText)); }
    }
    public bool UseCompactExplorerView { get => _useCompactExplorerView; set => SetProperty(ref _useCompactExplorerView, value); }
    public bool EnableTaskbarEndTask
    {
        get => _enableTaskbarEndTask;
        set { if (SetProperty(ref _enableTaskbarEndTask, value)) OnPropertyChanged(nameof(LookSummaryText)); }
    }
    public bool UseClassicContextMenu
    {
        get => _useClassicContextMenu;
        set
        {
            if (SetProperty(ref _useClassicContextMenu, value))
            {
                OnPropertyChanged(nameof(LookSummaryText));
            }
        }
    }

    public SystemIconPackChoice IconPack
    {
        get => _iconPack;
        set
        {
            if (SetProperty(ref _iconPack, value))
            {
                OnPropertyChanged(nameof(IsIconPackDefault));
                OnPropertyChanged(nameof(IsIconPackProjectZero));
                OnPropertyChanged(nameof(ActiveIconPreviews));
                OnPropertyChanged(nameof(IconPackDescriptionText));
                OnPropertyChanged(nameof(LookSummaryText));
            }
        }
    }

    public bool IsIconPackDefault { get => IconPack == SystemIconPackChoice.WindowsDefault; set { if (value) IconPack = SystemIconPackChoice.WindowsDefault; } }
    public bool IsIconPackProjectZero { get => IconPack == SystemIconPackChoice.ProjectZeroMinimal; set { if (value) IconPack = SystemIconPackChoice.ProjectZeroMinimal; } }

    public ObservableCollection<IconPreviewItem> WindowsDefaultIconPreviews { get; } = [];
    public ObservableCollection<IconPreviewItem> ProjectZeroIconPreviews { get; } = [];
    public ObservableCollection<IconPreviewItem> AllProjectZeroIcons { get; } = [];
    public IEnumerable<IconPreviewItem> ActiveIconPreviews => IsIconPackProjectZero ? ProjectZeroIconPreviews : WindowsDefaultIconPreviews;
    public bool IsIconGalleryOpen
    {
        get => _isIconGalleryOpen;
        set
        {
            if (SetProperty(ref _isIconGalleryOpen, value) && value)
            {
                if (!string.Equals(_lastAppliedAllIconsTintHex, IconTintHex, StringComparison.OrdinalIgnoreCase))
                {
                    RefreshAllGalleryIconPreviews();
                }
            }
        }
    }
    public bool HasAllProjectZeroIcons => AllProjectZeroIcons.Count > 0;
    public string IconPackDescriptionText => IsIconPackProjectZero
        ? "Applies all 46 Project Zero Titanium-Slate icons across Taskbar File Explorer, Edge shortcuts, Desktop, Explorer sidebar, Drives, Overlays, and common file types — zero system DLLs modified."
        : "Keeps standard Windows 11 Fluent system icons untouched.";

    public string IconTintHex
    {
        get => _iconTintHex;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? "Default" : value.Trim();
            if (!SetProperty(ref _iconTintHex, normalized))
            {
                return;
            }

            if (!_updatingTintControls)
            {
                _updatingTintControls = true;
                try
                {
                    if (IconTintEngine.TryParseTintHex(normalized, out var h, out var s, out _, out _, out _))
                    {
                        _iconTintHue = Math.Round(h);
                        _iconTintSaturation = Math.Round(s * 100.0);
                        OnPropertyChanged(nameof(IconTintHue));
                        OnPropertyChanged(nameof(IconTintSaturation));
                    }
                    else
                    {
                        _iconTintHue = 217.0;
                        _iconTintSaturation = 75.0;
                        OnPropertyChanged(nameof(IconTintHue));
                        OnPropertyChanged(nameof(IconTintSaturation));
                    }
                }
                finally
                {
                    _updatingTintControls = false;
                }
            }

            OnPropertyChanged(nameof(IsIconTintDefault));
            OnPropertyChanged(nameof(IsIconTintCustom));
            OnPropertyChanged(nameof(IconTintDisplayLabel));
            OnPropertyChanged(nameof(IconTintSwatchBrush));
            OnPropertyChanged(nameof(LookSummaryText));
            RefreshTintedIconPreviews();
        }
    }

    public bool IsIconTintDefault => string.IsNullOrWhiteSpace(IconTintHex) || IconTintHex.Equals("Default", StringComparison.OrdinalIgnoreCase);
    public bool IsIconTintCustom => !IsIconTintDefault;

    public double IconTintHue
    {
        get => _iconTintHue;
        set
        {
            var clamped = Math.Clamp(Math.Round(value), 0.0, 360.0);
            if (!SetProperty(ref _iconTintHue, clamped) || _updatingTintControls)
            {
                return;
            }

            _updatingTintControls = true;
            try
            {
                IconTintHex = IconTintEngine.FormatHexFromHueSat(clamped, Math.Clamp(_iconTintSaturation / 100.0, 0.05, 1.0));
            }
            finally
            {
                _updatingTintControls = false;
            }
        }
    }

    public double IconTintSaturation
    {
        get => _iconTintSaturation;
        set
        {
            var clamped = Math.Clamp(Math.Round(value), 0.0, 100.0);
            if (!SetProperty(ref _iconTintSaturation, clamped) || _updatingTintControls)
            {
                return;
            }

            _updatingTintControls = true;
            try
            {
                IconTintHex = IconTintEngine.FormatHexFromHueSat(_iconTintHue, clamped / 100.0);
            }
            finally
            {
                _updatingTintControls = false;
            }
        }
    }

    public string IconTintDisplayLabel => IsIconTintDefault ? "Original Titanium-Slate" : $"Custom anodized {IconTintHex.ToUpperInvariant()}";

    public SolidColorBrush IconTintSwatchBrush
    {
        get
        {
            if (IconTintEngine.TryParseTintHex(IconTintHex, out _, out _, out var r, out var g, out var b))
            {
                var br = new SolidColorBrush(Color.FromRgb(r, g, b));
                br.Freeze();
                return br;
            }
            var def = new SolidColorBrush(Color.FromRgb(92, 106, 140));
            def.Freeze();
            return def;
        }
    }

    public bool IsFastIsoMode
    {
        get => _isoBuildMode == IsoBuildMode.FastLightIso;
        set
        {
            if (value)
            {
                _isoBuildMode = IsoBuildMode.FastLightIso;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsFullWimMode));
                OnPropertyChanged(nameof(IsoBuildHintText));
                RaiseCommandStates();
            }
        }
    }

    public bool IsFullWimMode
    {
        get => _isoBuildMode == IsoBuildMode.FullOfflineWim;
        set
        {
            if (value)
            {
                _isoBuildMode = IsoBuildMode.FullOfflineWim;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsFastIsoMode));
                OnPropertyChanged(nameof(IsoBuildHintText));
                RaiseCommandStates();
            }
        }
    }

    public bool HasOscdimg => !string.IsNullOrWhiteSpace(IsoGeneratorService.FindOscdimgPath(_paths.AppRoot));
    public string IsoBuildHintText => IsFastIsoMode
        ? "Recommended — builds a bootable Windows 11 UEFI ISO in ~1–2 min with ~15 MB temp space (no 25 GB WIM mount, no Windows ADK required). Your choices apply cleanly during Windows Setup."
        : HasOscdimg
            ? "Edits install.wim offline via DISM (~18–25 GB temp space, requires Admin), then writes the bootable ISO with Windows ADK oscdimg."
            : "Edits install.wim offline via DISM (~18–25 GB temp space, requires Admin), then writes the bootable UEFI ISO using built-in Windows IMAPI2 (no ADK required).";

    public string AccentColorHex
    {
        get => _accentColorHex;
        set
        {
            if (SetProperty(ref _accentColorHex, value))
            {
                OnPropertyChanged(nameof(IsAccentDefault));
                OnPropertyChanged(nameof(IsAccentSapphire));
                OnPropertyChanged(nameof(IsAccentSlate));
                OnPropertyChanged(nameof(IsAccentEmerald));
                OnPropertyChanged(nameof(IsAccentViolet));
                OnPropertyChanged(nameof(IsAccentAmber));
                OnPropertyChanged(nameof(IsAccentCrimson));
                OnPropertyChanged(nameof(StyleAndAccountSummaryText));
            }
        }
    }

    public bool IsAccentDefault { get => AccentColorHex == "Default"; set { if (value) AccentColorHex = "Default"; } }
    public bool IsAccentSapphire { get => AccentColorHex == "#3B82F6"; set { if (value) AccentColorHex = "#3B82F6"; } }
    public bool IsAccentSlate { get => AccentColorHex == "#64748B"; set { if (value) AccentColorHex = "#64748B"; } }
    public bool IsAccentEmerald { get => AccentColorHex == "#10B981"; set { if (value) AccentColorHex = "#10B981"; } }
    public bool IsAccentViolet { get => AccentColorHex == "#8B5CF6"; set { if (value) AccentColorHex = "#8B5CF6"; } }
    public bool IsAccentAmber { get => AccentColorHex == "#F59E0B"; set { if (value) AccentColorHex = "#F59E0B"; } }
    public bool IsAccentCrimson { get => AccentColorHex == "#EF4444"; set { if (value) AccentColorHex = "#EF4444"; } }

    public bool IsProjectZeroFirstBoot
    {
        get => _accountMode == AccountSetupMode.ProjectZeroFirstBootSetup;
        set
        {
            if (value)
            {
                _accountMode = AccountSetupMode.ProjectZeroFirstBootSetup;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsOnlineAccount));
                OnPropertyChanged(nameof(StyleAndAccountSummaryText));
                OnPropertyChanged(nameof(AccountSummaryText));
                RefreshDependencyChecks();
            }
        }
    }

    public bool IsOnlineAccount
    {
        get => _accountMode == AccountSetupMode.OnlineMicrosoftAccount;
        set
        {
            if (value)
            {
                _accountMode = AccountSetupMode.OnlineMicrosoftAccount;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsProjectZeroFirstBoot));
                OnPropertyChanged(nameof(StyleAndAccountSummaryText));
                OnPropertyChanged(nameof(AccountSummaryText));
                RefreshDependencyChecks();
            }
        }
    }

    public string ComputerName
    {
        get => _computerName;
        set
        {
            if (SetProperty(ref _computerName, value))
            {
                OnPropertyChanged(nameof(LookSummaryText));
                OnPropertyChanged(nameof(AccountSummaryText));
                RefreshDependencyChecks();
            }
        }
    }

    public bool EnableClipboardHistory
    {
        get => _enableClipboardHistory;
        set { if (SetProperty(ref _enableClipboardHistory, value)) OnPropertyChanged(nameof(LookSummaryText)); }
    }

    public bool EnableStorageSenseDaily
    {
        get => _enableStorageSenseDaily;
        set { if (SetProperty(ref _enableStorageSenseDaily, value)) OnPropertyChanged(nameof(LookSummaryText)); }
    }

    public bool BypassHardwareRequirements
    {
        get => _bypassHardwareRequirements;
        set
        {
            if (SetProperty(ref _bypassHardwareRequirements, value))
            {
                RefreshDependencyChecks();
            }
        }
    }

    public bool TrimOtherEditions
    {
        get => _trimOtherEditions;
        set => SetProperty(ref _trimOtherEditions, value);
    }

    public bool EnableCompactOs
    {
        get => _enableCompactOs;
        set => SetProperty(ref _enableCompactOs, value);
    }

    public bool DisableReservedStorage
    {
        get => _disableReservedStorage;
        set => SetProperty(ref _disableReservedStorage, value);
    }

    public bool SplitInstallWimForFat32
    {
        get => _splitInstallWimForFat32;
        set => SetProperty(ref _splitInstallWimForFat32, value);
    }

    public DriverFolderAuditResult? DriverAudit
    {
        get => _driverAudit;
        private set
        {
            if (SetProperty(ref _driverAudit, value))
            {
                OnPropertyChanged(nameof(HasDriverAuditWarnings));
                OnPropertyChanged(nameof(DriverAuditSummaryText));
                OnPropertyChanged(nameof(DriverAuditDetailsText));
                OnPropertyChanged(nameof(PreBuildDiffText));
                OnPropertyChanged(nameof(PreBuildDiffCompactSummary));
            }
        }
    }

    public bool HasDriverAuditWarnings => DriverAudit is { HasWarnings: true };
    public string DriverAuditSummaryText => DriverAudit?.Summary ?? string.Empty;
    public string DriverAuditDetailsText => DriverAudit is { FlaggedEntries.Count: > 0 }
        ? string.Join(Environment.NewLine, DriverAudit.FlaggedEntries.Select(f => $"• {f.RelativePath}: {f.Warning}"))
        : string.Empty;

    public string PreBuildDiffText => PreBuildDiffGenerator.GeneratePlainDiff(
        IsoSummary,
        SelectedEdition,
        _allModifications.Select(m => m.Model).ToList(),
        CurrentStyleAndOobeSettings,
        DriverAudit,
        _isoBuildMode);

    public bool IsPreBuildDiffExpanded
    {
        get => _isPreBuildDiffExpanded;
        set
        {
            if (SetProperty(ref _isPreBuildDiffExpanded, value))
            {
                OnPropertyChanged(nameof(PreBuildDiffToggleLabel));
            }
        }
    }

    public string PreBuildDiffToggleLabel => IsPreBuildDiffExpanded ? "Collapse" : "Expand";

    public string PreBuildDiffCompactSummary
    {
        get
        {
            int lines = PreBuildDiffText.Split('\n').Length;
            return $"Collapsed · {lines} lines · Click Expand to inspect full diff";
        }
    }

    public ObservableCollection<StarterAppItemViewModel> StarterApps { get; } = [];

    private bool _isVersionPinsExpanded;

    public bool HasSelectedStarterApps => StarterApps.Any(a => a.IsSelected);

    public bool IsVersionPinsExpanded
    {
        get => _isVersionPinsExpanded;
        set
        {
            if (SetProperty(ref _isVersionPinsExpanded, value))
            {
                OnPropertyChanged(nameof(ShowVersionPinsPanel));
                OnPropertyChanged(nameof(VersionPinsToggleLabel));
            }
        }
    }

    public bool ShowVersionPinsPanel => _isVersionPinsExpanded && HasSelectedStarterApps;
    public string VersionPinsToggleLabel => _isVersionPinsExpanded ? "Hide versions" : "Pin versions";
    public IEnumerable<StarterAppItemViewModel> SelectedStarterApps => StarterApps.Where(a => a.IsSelected);

    public string StarterAppsSummaryText
    {
        get
        {
            int count = StarterApps.Count(a => a.IsSelected);
            return count == 0
                ? "0 selected — nothing installs automatically unless chosen here or during first-boot setup."
                : $"{count} selected — installs quietly via Microsoft Winget after first sign-in.";
        }
    }

    public string DriverFolderPath
    {
        get => _driverFolderPath;
        set
        {
            if (SetProperty(ref _driverFolderPath, value))
            {
                OnPropertyChanged(nameof(HasDriverFolder));
                OnPropertyChanged(nameof(DriverSummaryText));
                ClearDriverFolderCommand.RaiseCanExecuteChanged();
                StartDriverAudit(value);
            }
        }
    }

    public bool HasDriverFolder => !string.IsNullOrWhiteSpace(DriverFolderPath) && Directory.Exists(DriverFolderPath);

    public string DriverSummaryText
    {
        get
        {
            if (!HasDriverFolder)
            {
                return "Optional — pick a folder of extracted .inf drivers (Wi-Fi, Intel VMD/RST, Chipset) or export drivers from this PC.";
            }

            try
            {
                int infCount = Directory.EnumerateFiles(DriverFolderPath, "*.inf", SearchOption.AllDirectories).Count();
                return infCount == 0
                    ? "Selected folder contains no .inf driver files."
                    : $"{infCount} driver .inf package(s) ready for DISM /Add-Driver.";
            }
            catch
            {
                return "Driver folder ready.";
            }
        }
    }

    public bool InjectDriversToWinPe
    {
        get => _injectDriversToWinPe;
        set => SetProperty(ref _injectDriversToWinPe, value);
    }

    public string StyleAndAccountSummaryText
    {
        get
        {
            var stylePart = ApplyCustomStyle
                ? $"{_themeMode} theme · {_taskbarAlignment} taskbar · Accent {AccentColorHex} · Wallpaper {WallpaperChoice}"
                : "Windows default visual style";
            var acctPart = _accountMode == AccountSetupMode.OnlineMicrosoftAccount
                ? "Microsoft Online OOBE (updates & starter apps after sign-in)"
                : "Project Zero Setup (auto local, no Microsoft login)";
            return $"{stylePart}  |  {acctPart}";
        }
    }

    public StyleAndOobeSettings CurrentStyleAndOobeSettings => new(
        ApplyCustomStyle: ApplyCustomStyle,
        ThemeMode: _themeMode,
        TaskbarAlignment: _taskbarAlignment,
        HideTaskbarSearch: HideTaskbarSearch,
        HideTaskViewButton: HideTaskViewButton,
        HideWidgetsButton: HideWidgetsButton,
        HideChatButton: HideChatButton,
        AccentColorHex: AccentColorHex,
        WallpaperChoice: WallpaperChoice,
        CustomWallpaperPath: string.IsNullOrWhiteSpace(CustomWallpaperPath) ? null : CustomWallpaperPath,
        AccountMode: _accountMode,
        ShowFileExtensions: ShowFileExtensions,
        OpenExplorerToThisPc: OpenExplorerToThisPc,
        UseCompactExplorerView: UseCompactExplorerView,
        UseClassicContextMenu: UseClassicContextMenu,
        IconPack: IconPack,
        ShowHiddenFiles: ShowHiddenFiles,
        EnableTaskbarEndTask: EnableTaskbarEndTask,
        ComputerName: string.IsNullOrWhiteSpace(ComputerName) ? "ProjectZero" : ComputerName.Trim(),
        EnableClipboardHistory: EnableClipboardHistory,
        EnableStorageSenseDaily: EnableStorageSenseDaily,
        BypassHardwareRequirements: BypassHardwareRequirements,
        TrimOtherEditions: TrimOtherEditions,
        IconTintHex: IconTintHex,
        EnableCompactOs: EnableCompactOs,
        DisableReservedStorage: DisableReservedStorage,
        DriverFolderPath: HasDriverFolder ? DriverFolderPath.Trim() : null,
        InjectDriversToWinPe: InjectDriversToWinPe,
        PreselectedWingetApps: StarterApps.Where(a => a.IsSelected).Select(a => a.Id).ToList(),
        SplitInstallWimForFat32: SplitInstallWimForFat32,
        PinnedWingetVersions: BuildPinnedWingetDictionary());

    private Dictionary<string, string>? BuildPinnedWingetDictionary()
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in StarterApps)
        {
            if (app.IsSelected && !string.IsNullOrWhiteSpace(app.PinnedVersion))
            {
                dict[app.Id] = app.PinnedVersion.Trim();
            }
        }
        return dict.Count > 0 ? dict : null;
    }

    public DependencyCheckResult DependencyCheck
    {
        get => _dependencyCheck;
        private set
        {
            if (SetProperty(ref _dependencyCheck, value))
            {
                OnPropertyChanged(nameof(DependencySummaryText));
                OnPropertyChanged(nameof(HasDependencyIssues));
                OnPropertyChanged(nameof(HasBlockingIssues));
                OnPropertyChanged(nameof(BlockingIssuesText));
                OnPropertyChanged(nameof(HasNotices));
                OnPropertyChanged(nameof(NoticeText));
                RaiseCommandStates();
            }
        }
    }

    public bool HasDependencyIssues => DependencyCheck.Issues.Count > 0;
    public string DependencySummaryText => DependencyCheck.Issues.Count == 0
        ? "Dependency check passed — no conflicts detected."
        : string.Join(Environment.NewLine, DependencyCheck.Issues.Select(i => $"[{i.Severity}] {i.Message}"));

    public ServicingExecutionReport? LastServicingReport
    {
        get => _lastServicingReport;
        private set => SetProperty(ref _lastServicingReport, value);
    }

    public string LastServicingSummary
    {
        get => _lastServicingSummary;
        private set
        {
            if (SetProperty(ref _lastServicingSummary, value))
            {
                OnPropertyChanged(nameof(HasLastServicing));
            }
        }
    }

    public bool HasLastServicing => !string.IsNullOrWhiteSpace(LastServicingSummary);

    // Plain-language Review summaries
    public ObservableCollection<ModificationItemViewModel> PrivacyModifications { get; } = [];
    public int AppsRemovedCount => _allModifications.Count(m => m.IsApproved && !m.IsLocked && m.Def.TargetType == ModificationTargetType.ProvisionedAppx);
    public int PrivacyEnabledCount => _allModifications.Count(m => m.IsApproved && !m.IsLocked && m.Def.TargetType != ModificationTargetType.ProvisionedAppx);

    public bool HasBlockingIssues => DependencyCheck.Issues.Any(i => i.Severity == DependencyIssueSeverity.Error);
    public string BlockingIssuesText => string.Join(Environment.NewLine, DependencyCheck.Issues.Where(i => i.Severity == DependencyIssueSeverity.Error).Select(i => i.Message));
    public bool HasNotices => DependencyCheck.Issues.Any(i => i.Severity != DependencyIssueSeverity.Error);
    public string NoticeText => string.Join(Environment.NewLine, DependencyCheck.Issues.Where(i => i.Severity != DependencyIssueSeverity.Error).Select(i => "• " + i.Message));

    public string LookSummaryText => !ApplyCustomStyle
        ? "Windows default look"
        : $"{(_themeMode == ThemeModeChoice.Dark ? "Dark" : "Light")} mode, {(_taskbarAlignment == TaskbarAlignmentChoice.Center ? "centered" : "left-aligned")} taskbar, " +
          $"{(AccentColorHex == "Default" ? "default accent" : $"accent {AccentColorHex}")}, " +
          (WallpaperChoice switch
          {
              WallpaperChoice.Wallpaper1 => "Obsidian Bloom",
              WallpaperChoice.Wallpaper2 => "Graphite Wave",
              WallpaperChoice.Custom => WallpaperAssetResolver.FormatDisplayName(CustomWallpaperPath),
              _ => "Windows wallpaper"
          }) +
          (IconPack == SystemIconPackChoice.ProjectZeroMinimal
              ? (IsIconTintDefault ? ", Project Zero icons" : $", Project Zero icons ({IconTintHex})")
              : string.Empty) +
          (UseClassicContextMenu ? ", classic menu" : string.Empty) +
          (EnableClipboardHistory ? ", Clipboard History" : string.Empty) +
          (EnableStorageSenseDaily ? ", Storage Sense (1d)" : string.Empty);

    public string AccountSummaryText => _accountMode == AccountSetupMode.OnlineMicrosoftAccount
        ? $"Microsoft Online OOBE · PC name \"{(string.IsNullOrWhiteSpace(ComputerName) ? "ProjectZero" : ComputerName.Trim())}\""
        : $"Project Zero Setup (no Microsoft login required) · PC name \"{(string.IsNullOrWhiteSpace(ComputerName) ? "ProjectZero" : ComputerName.Trim())}\"";

    // Logs View
    public ObservableCollection<LogEntry> AllLogEntries { get; } = [];
    public ObservableCollection<LogEntry> FilteredLogEntries { get; } = [];

    public string LogLevelFilter
    {
        get => _logLevelFilter;
        set
        {
            if (SetProperty(ref _logLevelFilter, value))
            {
                OnPropertyChanged(nameof(IsLogAll));
                OnPropertyChanged(nameof(IsLogInfo));
                OnPropertyChanged(nameof(IsLogWarning));
                OnPropertyChanged(nameof(IsLogError));
                RefreshFilteredLogs();
            }
        }
    }

    public bool IsLogAll { get => LogLevelFilter == "All"; set { if (value) LogLevelFilter = "All"; } }
    public bool IsLogInfo { get => LogLevelFilter == "Info"; set { if (value) LogLevelFilter = "Info"; } }
    public bool IsLogWarning { get => LogLevelFilter == "Warning"; set { if (value) LogLevelFilter = "Warning"; } }
    public bool IsLogError { get => LogLevelFilter == "Error"; set { if (value) LogLevelFilter = "Error"; } }

    // Commands
    public RelayCommand BrowseIsoCommand { get; }
    public RelayCommand ClearIsoCommand { get; }
    public RelayCommand BrowseWorkDirCommand { get; }
    public RelayCommand BrowseCustomWallpaperCommand { get; }
    public RelayCommand RestartAsAdminCommand { get; }
    public RelayCommand OpenLogsFolderCommand { get; }
    public RelayCommand OpenOutputFolderCommand { get; }
    public RelayCommand OpenGitHubCommand { get; }
    public RelayCommand OpenShellWallpapersRepoCommand { get; }
    public RelayCommand OpenDocsUrlCommand { get; }
    public RelayCommand ContinueToCustomizeCommand { get; }
    public RelayCommand ContinueToStyleCommand { get; }
    public RelayCommand ContinueToExportCommand { get; }
    public RelayCommand BackToSourceCommand { get; }
    public RelayCommand BackToCustomizeCommand { get; }
    public RelayCommand BackToStyleCommand { get; }
    public RelayCommand ContinueToPrivacyCommand { get; }
    public RelayCommand BackToPrivacyCommand { get; }
    public RelayCommand PrivacyRecommendedCommand { get; }
    public RelayCommand PrivacyAllOffCommand { get; }
    public RelayCommand ApplySafeDefaultsCommand { get; }
    public RelayCommand ApplyBalancedPrivacyCommand { get; }
    public RelayCommand ApplyGamingCleanCommand { get; }
    public RelayCommand ApplyMaximumCleanCommand { get; }
    public RelayCommand RejectAllCommand { get; }
    public RelayCommand CancelOperationCommand { get; }

    public AsyncRelayCommand RefreshPreflightCommand { get; }
    public AsyncRelayCommand InspectIsoCommand { get; }
    public AsyncRelayCommand RunDeepInventoryCommand { get; }
    public AsyncRelayCommand ExportConfigCommand { get; }
    public AsyncRelayCommand ExportReportCommand { get; }
    public AsyncRelayCommand ExportAllCommand { get; }
    public AsyncRelayCommand RunDryRunCommand { get; }
    public AsyncRelayCommand RunOptimizationEngineCommand { get; }
    public AsyncRelayCommand BuildIsoCommand { get; }
    public AsyncRelayCommand CleanWorkCacheCommand { get; }
    public RelayCommand OpenIconGalleryCommand { get; }
    public RelayCommand CloseIconGalleryCommand { get; }
    public RelayCommand<string> SelectIconTintPresetCommand { get; }
    public RelayCommand OpenWallpaperGalleryCommand { get; }
    public RelayCommand CloseWallpaperGalleryCommand { get; }
    public RelayCommand BrowseWallpaperFolderCommand { get; }
    public RelayCommand<WallpaperGalleryItem> SelectWallpaperItemCommand { get; }
    public AsyncRelayCommand LoadOnlineWallpapersCommand { get; }
    public AsyncRelayCommand LoadConfigCommand { get; }
    public AsyncRelayCommand ImportPresetCommand { get; }
    public AsyncRelayCommand ExportPresetCommand { get; }
    public RelayCommand CopyPreBuildDiffCommand { get; }
    public AsyncRelayCommand ExportPreBuildDiffCommand { get; }
    public RelayCommand TogglePreBuildDiffCommand { get; }
    public AsyncRelayCommand CheckOrphanedMountsCommand { get; }
    public RelayCommand BrowseDriverFolderCommand { get; }
    public RelayCommand ClearDriverFolderCommand { get; }
    public AsyncRelayCommand ExportHostDriversCommand { get; }
    public RelayCommand ClearStarterAppsCommand { get; }
    public RelayCommand ToggleVersionPinsCommand { get; }

    public void SetIsoFromDrop(string path)
    {
        if (IsBusy) return;
        if (File.Exists(path) && path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
        {
            SelectNewIso(path);
            _logger.Info("UI", $"ISO selected via drag-and-drop: {path}");
        }
    }

    private void SelectNewIso(string path)
    {
        SelectedIsoPath = path;
        IsoSummary = null;
        Editions.Clear();
        SelectedEdition = null;
        ImageInventory = null;
        LastExportResult = string.Empty;
        LastServicingReport = null;
        LastServicingSummary = string.Empty;
        RebuildEvaluatedModifications(null);
        StatusMessage = $"Inspecting {Path.GetFileName(path)}...";
        TriggerAutoInspect();
    }

    private void TriggerAutoInspect()
    {
        if (!IsBusy && File.Exists(SelectedIsoPath) && InspectIsoCommand.CanExecute(null))
        {
            InspectIsoCommand.Execute(null);
        }
    }

    private void ClearIso()
    {
        SelectedIsoPath = string.Empty;
        IsoSummary = null;
        Editions.Clear();
        SelectedEdition = null;
        ImageInventory = null;
        LastExportResult = string.Empty;
        LastServicingReport = null;
        LastServicingSummary = string.Empty;
        RebuildEvaluatedModifications(null);
        StatusMessage = "Ready — select an official Windows 11 ISO to begin.";
    }

    private void BrowseIso()
    {
        var userDownloads = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userDownloads))
            userDownloads = Path.Combine(userDownloads, "Downloads");

        var initialDir = Directory.Exists(Path.Combine(_paths.AppRoot, "sources")) ? Path.Combine(_paths.AppRoot, "sources")
            : !string.IsNullOrWhiteSpace(userDownloads) && Directory.Exists(userDownloads) ? userDownloads
            : _paths.AppRoot;

        var dlg = new OpenFileDialog
        {
            Title = "Select Official Windows 11 ISO",
            Filter = "ISO Disk Images (*.iso)|*.iso|All files (*.*)|*.*",
            InitialDirectory = initialDir,
            CheckFileExists = true
        };
        if (dlg.ShowDialog() == true)
        {
            SelectNewIso(dlg.FileName);
        }
    }

    private void BrowseCustomWallpaper()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select Custom Wallpaper Image",
            Filter = "Image Files (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp|All files (*.*)|*.*",
            InitialDirectory = Directory.Exists(Path.Combine(_paths.AppRoot, "wallpapers"))
                ? Path.Combine(_paths.AppRoot, "wallpapers")
                : _paths.AppRoot,
            CheckFileExists = true
        };
        if (dlg.ShowDialog() == true)
        {
            CustomWallpaperPath = dlg.FileName;
            WallpaperChoice = WallpaperChoice.Custom;
        }
    }

    private void RefreshWallpaperPreview()
    {
        var path = WallpaperAssetResolver.Resolve(
            Path.Combine(_paths.AppRoot, "wallpapers"),
            WallpaperChoice,
            CustomWallpaperPath);

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            WallpaperPreviewImage = null;
            return;
        }

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 480;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            WallpaperPreviewImage = bmp;
        }
        catch
        {
            WallpaperPreviewImage = null;
        }
    }

    private void BrowseWorkDirectory()
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Select Temporary Work Directory (SSD with >= 25 GB free recommended)",
            InitialDirectory = Directory.Exists(WorkDirectory) ? WorkDirectory : _paths.AppRoot
        };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            WorkDirectory = OfflineOptimizationEngine.ResolveWorkDirectory(dlg.FolderName);
            _ = RunPreflightInternalAsync(CancellationToken.None);
        }
    }

    private void BrowseDriverFolder()
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Select Hardware Drivers Folder (.inf packages)",
            InitialDirectory = HasDriverFolder ? DriverFolderPath : _paths.AppRoot
        };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            DriverFolderPath = dlg.FolderName;
            _logger.Info("Drivers", $"Selected driver folder: {dlg.FolderName}");
        }
    }

    private async Task ExportHostDriversInternalAsync(CancellationToken ct)
    {
        await RunBusyAsync(ExportHostDriversCommand, ct, async token =>
        {
            if (!IsElevated)
            {
                StatusMessage = "Exporting this PC's drivers requires Administrator privileges (click Run as Administrator).";
                return;
            }

            var exportDir = Path.Combine(OfflineOptimizationEngine.EnsureWorkDirectory(WorkDirectory), "exported-drivers");
            Directory.CreateDirectory(exportDir);
            StatusMessage = "Exporting third-party hardware drivers from this PC...";
            ProgressValue = 35;

            var res = await _dismRunner.ExportOnlineDriversAsync(exportDir, token);
            ProgressValue = 100;
            if (!res.Succeeded)
            {
                StatusMessage = $"Driver export returned exit {res.ExitCode}: {res.StdErr}".Trim();
                _logger.Warning("Drivers", StatusMessage);
                return;
            }

            DriverFolderPath = exportDir;
            StatusMessage = DriverSummaryText;
            _logger.Info("Drivers", $"Exported host drivers to '{exportDir}': {DriverSummaryText}");
        });
    }

    private void ClearStarterApps()
    {
        foreach (var app in StarterApps)
        {
            app.IsSelected = false;
            app.PinnedVersion = string.Empty;
        }
        IsVersionPinsExpanded = false;
    }

    private void NotifyStarterAppsChanged()
    {
        if (!HasSelectedStarterApps && _isVersionPinsExpanded)
        {
            IsVersionPinsExpanded = false;
        }
        OnPropertyChanged(nameof(HasSelectedStarterApps));
        OnPropertyChanged(nameof(ShowVersionPinsPanel));
        OnPropertyChanged(nameof(SelectedStarterApps));
        OnPropertyChanged(nameof(StarterAppsSummaryText));
        OnPropertyChanged(nameof(PreBuildDiffText));
        OnPropertyChanged(nameof(PreBuildDiffCompactSummary));
        ClearStarterAppsCommand.RaiseCanExecuteChanged();
    }

    private void StartDriverAudit(string folderPath)
    {
        try { _driverAuditCts?.Cancel(); } catch { }
        _driverAuditCts = null;

        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            DriverAudit = null;
            return;
        }

        var cts = new CancellationTokenSource();
        _driverAuditCts = cts;
        var captured = folderPath.Trim();
        _ = Task.Run(async () =>
        {
            try
            {
                var audit = await _driverInspector.InspectFolderAsync(captured, cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested)
                {
                    await (System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
                    {
                        if (!cts.IsCancellationRequested &&
                            ReferenceEquals(_driverAuditCts, cts) &&
                            string.Equals(DriverFolderPath.Trim(), captured, StringComparison.OrdinalIgnoreCase))
                        {
                            DriverAudit = audit;
                        }
                    }).Task ?? Task.CompletedTask);
                }
            }
            catch
            {
                // Ignored on cancel
            }
            finally
            {
                if (ReferenceEquals(_driverAuditCts, cts)) _driverAuditCts = null;
                try { cts.Dispose(); } catch { }
            }
        });
    }

    private void CopyPreBuildDiff()
    {
        try
        {
            Clipboard.SetText(PreBuildDiffText);
            StatusMessage = "Copied plain-text pre-build diff to clipboard.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not copy diff: {ex.Message}";
        }
    }

    private async Task ExportPreBuildDiffInternalAsync(CancellationToken ct)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Export Pre-Build Diff",
            Filter = "Text file (*.txt)|*.txt|All files (*.*)|*.*",
            FileName = "project-zero-prebuild-diff.txt"
        };
        if (dlg.ShowDialog() != true) return;
        await RunBusyAsync(ExportPreBuildDiffCommand, ct, async token =>
        {
            await System.IO.File.WriteAllTextAsync(dlg.FileName, PreBuildDiffText, new System.Text.UTF8Encoding(false), token);
            StatusMessage = $"Saved pre-build diff to {dlg.FileName}";
        });
    }

    private async Task ExportPresetInternalAsync(CancellationToken ct)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Export Shareable Project Zero Preset (JSON)",
            Filter = "Project Zero Preset (*.json)|*.json|All files (*.*)|*.*",
            FileName = "project-zero-preset.json"
        };
        if (dlg.ShowDialog() != true) return;

        await RunBusyAsync(ExportPresetCommand, ct, async _ =>
        {
            var evaluated = _allModifications.Select(m => m.Model).ToList();
            var presetName = Path.GetFileNameWithoutExtension(dlg.FileName);
            var preset = _exporter.CreateShareablePreset(
                presetName,
                "Shareable Project Zero v1.5 preset (local driver/wallpaper paths stripped).",
                evaluated,
                CurrentStyleAndOobeSettings);
            await _exporter.ExportPresetJsonAsync(preset, dlg.FileName);
            LastExportResult = $"Exported shareable preset to {dlg.FileName}";
            StatusMessage = $"Exported preset '{presetName}' cleanly (protected items excluded).";
        });
    }

    private void RestartAsAdministrator()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return;

            var args = HasSelectedIso ? $"--iso \"{SelectedIsoPath}\"" : string.Empty;
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                UseShellExecute = true,
                Verb = "runas"
            });

            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            _logger.Warning("Elevation", $"Elevation canceled or failed: {ex.Message}");
            StatusMessage = "Administrator elevation was canceled.";
        }
    }

    private void OpenLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(_logger.LogsDirectory);
            Process.Start(new ProcessStartInfo { FileName = _logger.LogsDirectory, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open logs folder: {ex.Message}";
        }
    }

    private void OpenOutputFolder()
    {
        try
        {
            var dir = ResolvedOutputDirectoryPreview;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open output folder: {ex.Message}";
        }
    }

    private void OpenSelectedModificationDocs()
    {
        var url = SelectedModification?.Def.MicrosoftDocsUrl;
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            _logger.Warning("Security", $"Blocked non-HTTPS docs URL: {url}");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open documentation link: {ex.Message}";
        }
    }

    private void OpenGitHub()
    {
        OpenHttpsUrl("https://github.com/SoimulAuriu2/project-zero");
    }

    private void OpenShellWallpapersRepo()
    {
        OpenHttpsUrl(GitHubWallpaperCatalogService.RepositoryWebUrl);
    }

    private static void OpenHttpsUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void CancelActiveOperation()
    {
        if (_isCanceling) return;
        _isCanceling = true;
        _activeAsyncCommand?.Cancel();
        StatusMessage = "Canceling current operation...";
        CancelOperationCommand.RaiseCanExecuteChanged();
    }

    private void ReportStatus(string msg)
    {
        if (!_isCanceling || msg.StartsWith("Canceling", StringComparison.OrdinalIgnoreCase))
        {
            StatusMessage = msg;
        }
    }

    private void ReportProgress(double pct)
    {
        if (!_isCanceling)
        {
            ProgressValue = pct;
        }
    }

    private async Task RunPreflightInternalAsync(CancellationToken ct)
    {
        try
        {
            var report = await _orchestrator.RunPreflightAsync(WorkDirectory, ct);
            PreflightReport = report;
            PreflightChecks.Clear();
            foreach (var c in report.Checks)
            {
                PreflightChecks.Add(c);
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Preflight", ex.Message);
        }
    }

    private async Task InspectIsoInternalAsync(CancellationToken ct)
    {
        await RunBusyAsync(InspectIsoCommand, ct, async token =>
        {
            var statusProgress = new Progress<string>(ReportStatus);
            var hashProgress = new Progress<double>(ReportProgress);

            var summary = await _orchestrator.InspectIsoMetadataAsync(
                SelectedIsoPath, ComputeSha256, statusProgress, hashProgress, token);

            IsoSummary = summary;
            Editions.Clear();
            foreach (var ed in summary.Editions)
            {
                Editions.Add(ed);
            }
            OnPropertyChanged(nameof(HasEditions));

            SelectedEdition = summary.Editions.FirstOrDefault(e => e.IsWindows11ProX64)
                ?? summary.Editions.FirstOrDefault(e => e.IsProEdition)
                ?? summary.Editions.FirstOrDefault();

            ImageInventory = null;
            RebuildEvaluatedModifications(null);

            StatusMessage = summary.RequiresElevation
                ? "Administrator privileges are needed to read editions from this ISO."
                : $"Found {summary.Editions.Count} Windows edition(s). Choose an edition or run a deep scan.";
        });
    }

    private async Task RunDeepInventoryInternalAsync(CancellationToken ct)
    {
        if (SelectedEdition is null) return;

        await RunBusyAsync(RunDeepInventoryCommand, ct, async token =>
        {
            var statusProgress = new Progress<string>(ReportStatus);
            var inventory = await _orchestrator.RunDeepReadOnlyInventoryAsync(
                SelectedIsoPath,
                IsoSummary?.Sha256Hash,
                SelectedEdition,
                OfflineOptimizationEngine.EnsureWorkDirectory(WorkDirectory),
                statusProgress,
                token,
                new Progress<double>(ReportProgress));

            ImageInventory = inventory;
            RebuildEvaluatedModifications(inventory);
            StatusMessage = $"Deep scan complete for {SelectedEdition.Name} — {inventory.ProvisionedApps.Count} apps cataloged.";
        });
    }

    private async Task ExportConfigInternalAsync(CancellationToken ct)
    {
        if (IsoSummary is null || SelectedEdition is null) return;

        await RunBusyAsync(ExportConfigCommand, ct, async _ =>
        {
            var outputDir = _paths.ResolveOutputDirectory(_outputPathMode, SelectedIsoPath);
            var evaluated = _allModifications.Select(m => m.Model).ToList();
            var cfg = _exporter.CreateConfig(
                IsoSummary, SelectedEdition, evaluated, _outputPathMode, WorkDirectory, _releaseCatalog.CatalogVersion, CurrentStyleAndOobeSettings);

            var path = await _exporter.ExportConfigJsonAsync(cfg, outputDir, SelectedIsoPath);
            LastExportResult = $"Saved build config to {path}";
            StatusMessage = LastExportResult;
        });
    }

    private async Task ExportReportInternalAsync(CancellationToken ct)
    {
        if (IsoSummary is null || SelectedEdition is null || ServicingResult is null) return;

        await RunBusyAsync(ExportReportCommand, ct, async _ =>
        {
            var outputDir = _paths.ResolveOutputDirectory(_outputPathMode, SelectedIsoPath);
            var evaluated = _allModifications.Select(m => m.Model).ToList();
            var (mdPath, jsonPath) = await _exporter.ExportModificationReportAsync(
                IsoSummary, SelectedEdition, ServicingResult, ImageInventory, evaluated, _outputPathMode, outputDir);

            LastExportResult = $"Saved reports: {Path.GetFileName(mdPath)} and {Path.GetFileName(jsonPath)} in {outputDir}";
            StatusMessage = LastExportResult;
        });
    }

    private async Task ExportAllInternalAsync(CancellationToken ct)
    {
        if (IsoSummary is null || SelectedEdition is null || ServicingResult is null) return;

        await RunBusyAsync(ExportAllCommand, ct, async _ =>
        {
            var outputDir = _paths.ResolveOutputDirectory(_outputPathMode, SelectedIsoPath);
            var evaluated = _allModifications.Select(m => m.Model).ToList();

            var cfg = _exporter.CreateConfig(
                IsoSummary, SelectedEdition, evaluated, _outputPathMode, WorkDirectory, _releaseCatalog.CatalogVersion, CurrentStyleAndOobeSettings);
            var cfgPath = await _exporter.ExportConfigJsonAsync(cfg, outputDir, SelectedIsoPath);
            var (mdPath, jsonPath) = await _exporter.ExportModificationReportAsync(
                IsoSummary, SelectedEdition, ServicingResult, ImageInventory, evaluated, _outputPathMode, outputDir);

            LastExportResult =
                $"Exported to {outputDir}\n• {Path.GetFileName(cfgPath)}\n• {Path.GetFileName(mdPath)}\n• {Path.GetFileName(jsonPath)}";
            StatusMessage = $"Exported config and reports to {outputDir}";
        });
    }

    private async Task RunDryRunInternalAsync(CancellationToken ct)
    {
        if (IsoSummary is null || SelectedEdition is null) return;

        await RunBusyAsync(RunDryRunCommand, ct, async token =>
        {
            var outputDir = _paths.ResolveOutputDirectory(_outputPathMode, SelectedIsoPath);
            var wallpapersDir = Path.Combine(_paths.AppRoot, "wallpapers");
            var evaluated = _allModifications.Select(m => m.Model).ToList();

            var report = await _engine.ExecuteAsync(
                IsoSummary,
                SelectedEdition,
                evaluated,
                OfflineOptimizationEngine.EnsureWorkDirectory(WorkDirectory),
                outputDir,
                WallpaperChoice,
                wallpapersDir,
                dryRun: true,
                new Progress<string>(ReportStatus),
                new Progress<double>(ReportProgress),
                token,
                CurrentStyleAndOobeSettings);

            LastServicingReport = report;
            var unattendMsg = string.IsNullOrWhiteSpace(report.GeneratedUnattendPath) ? string.Empty : $" + {Path.GetFileName(report.GeneratedUnattendPath)}";
            LastServicingSummary = $"Dry-run complete ({report.Items.Count} planned/protected items, {report.TotalDurationMs} ms). Saved to {outputDir}{unattendMsg}";
            StatusMessage = LastServicingSummary;
        });
    }

    private async Task RunOptimizationEngineInternalAsync(CancellationToken ct)
    {
        if (IsoSummary is null || SelectedEdition is null) return;

        var confirm = MessageBox.Show(
            $"Build an optimized working install.wim for '{SelectedEdition.Name}'?\n\n" +
            $"• Approved modifications: {ApprovedCount}\n" +
            $"• Protected (untouched): {ProtectedCount}\n" +
            $"• Original ISO will NEVER be modified.\n\n" +
            $"This exports a clean WIM into '{OfflineOptimizationEngine.ResolveWorkDirectory(WorkDirectory)}' and verifies Store & Defender integrity before committing.",
            "Confirm Milestone 2 Offline Servicing",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        await RunBusyAsync(RunOptimizationEngineCommand, ct, async token =>
        {
            var outputDir = _paths.ResolveOutputDirectory(_outputPathMode, SelectedIsoPath);
            var wallpapersDir = Path.Combine(_paths.AppRoot, "wallpapers");
            var iconsPackDir = Path.Combine(_paths.AppRoot, "CustomIcons", "pack");
            var evaluated = _allModifications.Select(m => m.Model).ToList();

            var report = await _engine.ExecuteAsync(
                IsoSummary,
                SelectedEdition,
                evaluated,
                OfflineOptimizationEngine.EnsureWorkDirectory(WorkDirectory),
                outputDir,
                WallpaperChoice,
                wallpapersDir,
                dryRun: false,
                new Progress<string>(ReportStatus),
                new Progress<double>(ReportProgress),
                token,
                CurrentStyleAndOobeSettings,
                buildBootableIso: false,
                customIconsPackDirectory: iconsPackDir);

            LastServicingReport = report;
            var applied = report.Items.Count(i => i.Status == ModificationExecutionStatus.AppliedAndVerified);
            var unattendLine = string.IsNullOrWhiteSpace(report.GeneratedUnattendPath) ? string.Empty : $"\nautounattend.xml: {report.GeneratedUnattendPath}";
            LastServicingSummary =
                $"Serviced WIM built in {report.TotalDurationMs / 1000.0:N1}s ({applied} applied, Store/Defender verified: {report.ProtectedIntegrityVerified}).\n" +
                $"WIM: {report.ServicedWimPath}{unattendLine}";
            StatusMessage = "Serviced install.wim build complete.";
        });
    }

    private async Task BuildBootableIsoInternalAsync(CancellationToken ct)
    {
        if (IsoSummary is null || SelectedEdition is null) return;

        var modeLabel = IsFastIsoMode ? "Fast ISO (zero 25 GB mount)" : "Full Offline WIM + ISO";
        var confirm = MessageBox.Show(
            $"Create your new bootable Windows 11 ISO for '{SelectedEdition.Name}'?\n\n" +
            $"• Build mode: {modeLabel}\n" +
            $"• Apps removed: {AppsRemovedCount}\n" +
            $"• Privacy & features: {PrivacyEnabledCount}\n" +
            $"• Original ISO will NEVER be modified.",
            "Confirm Bootable ISO Build",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        await RunBusyAsync(BuildIsoCommand, ct, async token =>
        {
            var outputDir = _paths.ResolveOutputDirectory(_outputPathMode, SelectedIsoPath);
            var wallpapersDir = Path.Combine(_paths.AppRoot, "wallpapers");
            var iconsPackDir = Path.Combine(_paths.AppRoot, "CustomIcons", "pack");
            var evaluated = _allModifications.Select(m => m.Model).ToList();

            var report = await _engine.ExecuteAsync(
                IsoSummary,
                SelectedEdition,
                evaluated,
                OfflineOptimizationEngine.EnsureWorkDirectory(WorkDirectory),
                outputDir,
                WallpaperChoice,
                wallpapersDir,
                dryRun: false,
                new Progress<string>(ReportStatus),
                new Progress<double>(ReportProgress),
                token,
                CurrentStyleAndOobeSettings,
                buildBootableIso: true,
                customIconsPackDirectory: iconsPackDir,
                buildMode: _isoBuildMode);

            LastServicingReport = report;
            var unchangedCount = report.Items.Count(i => i.Status == ModificationExecutionStatus.UnchangedByDependency);
            var unchangedNote = unchangedCount > 0 ? $"\nNote: {unchangedCount} capability/feature item(s) remained unchanged due to OS dependencies (see report)." : string.Empty;
            LastServicingSummary =
                $"Bootable ISO created in {report.TotalDurationMs / 1000.0:N1}s via {report.IsoEngineUsed ?? "ISO engine"} (Store/Defender protected: {report.ProtectedIntegrityVerified}).\n" +
                $"ISO: {report.OutputIsoPath}\n" +
                $"SHA-256: {report.OutputIsoSha256}{unchangedNote}";
            StatusMessage = $"Bootable ISO ready: {Path.GetFileName(report.OutputIsoPath)}";
        });
    }

    private async Task CleanWorkCacheInternalAsync(CancellationToken ct)
    {
        await RunBusyAsync(_cleanWorkCacheCommand, ct, async token =>
        {
            var statusProgress = new Progress<string>(ReportStatus);
            var workDir = OfflineOptimizationEngine.EnsureWorkDirectory(WorkDirectory);
            if (!OfflineOptimizationEngine.IsOwnedWorkDirectory(workDir))
            {
                StatusMessage = $"Nothing deleted: '{workDir}' was not created by Project Zero.";
                return;
            }
            var (freed, hasLockedOrphanMount) = await OfflineOptimizationEngine.CleanupTemporaryWorkFilesAsync(
                workDir, _dismRunner, statusProgress, token);
            var mb = freed / (1024d * 1024d);

            StatusMessage = hasLockedOrphanMount
                ? "Orphaned WIM mount detected in work\\mount — click 'Run as Administrator', then 'Clean cache' to discard and remove it."
                : mb > 0
                    ? $"Cleaned temporary work cache — freed {mb:N1} MB."
                    : "Temporary work folder is already clean.";
            await RunPreflightInternalAsync(CancellationToken.None);
        });
    }

    private async Task LoadConfigInternalAsync(CancellationToken ct, AsyncRelayCommand? sourceCommand = null)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Import Project Zero Preset or Saved Configuration",
            Filter = "Project Zero Preset / Config (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() != true) return;

        await RunBusyAsync(sourceCommand ?? LoadConfigCommand, ct, async _ =>
        {
            var (decisionMap, loadedStyle, outputMode, displayName, blockedProtected) =
                await _exporter.LoadPresetOrConfigJsonAsync(dlg.FileName, _baseCatalog);

            foreach (var vm in _allModifications)
            {
                if (!vm.IsLocked && decisionMap.TryGetValue(vm.Id, out var approved))
                {
                    vm.SetApprovedSilently(approved);
                }
            }

            if (outputMode is { } om)
            {
                OutputSameAsSourceIso = om == OutputPathMode.SameAsSourceIso;
                OutputPortableFolder = om == OutputPathMode.PortableOutputFolder;
            }
            if (loadedStyle is { } s)
            {
                ApplyCustomStyle = s.ApplyCustomStyle;
                IsDarkTheme = s.ThemeMode == ThemeModeChoice.Dark;
                IsLightTheme = s.ThemeMode == ThemeModeChoice.Light;
                IsTaskbarCenter = s.TaskbarAlignment == TaskbarAlignmentChoice.Center;
                IsTaskbarLeft = s.TaskbarAlignment == TaskbarAlignmentChoice.Left;
                HideTaskbarSearch = s.HideTaskbarSearch;
                HideTaskViewButton = s.HideTaskViewButton;
                HideWidgetsButton = s.HideWidgetsButton;
                HideChatButton = s.HideChatButton;
                AccentColorHex = s.AccentColorHex;
                CustomWallpaperPath = s.CustomWallpaperPath ?? string.Empty;
                WallpaperChoice = s.WallpaperChoice;
                ShowFileExtensions = s.ShowFileExtensions;
                ShowHiddenFiles = s.ShowHiddenFiles;
                OpenExplorerToThisPc = s.OpenExplorerToThisPc;
                UseCompactExplorerView = s.UseCompactExplorerView;
                UseClassicContextMenu = s.UseClassicContextMenu;
                EnableTaskbarEndTask = s.EnableTaskbarEndTask;
                IconPack = s.IconPack;
                IconTintHex = string.IsNullOrWhiteSpace(s.IconTintHex) ? "Default" : s.IconTintHex;
                ComputerName = string.IsNullOrWhiteSpace(s.ComputerName) ? "ProjectZero" : s.ComputerName;
                EnableClipboardHistory = s.EnableClipboardHistory;
                EnableStorageSenseDaily = s.EnableStorageSenseDaily;
                BypassHardwareRequirements = s.BypassHardwareRequirements;
                TrimOtherEditions = s.TrimOtherEditions;
                EnableCompactOs = s.EnableCompactOs;
                DisableReservedStorage = s.DisableReservedStorage;
                SplitInstallWimForFat32 = s.SplitInstallWimForFat32;
                DriverFolderPath = s.DriverFolderPath ?? string.Empty;
                InjectDriversToWinPe = s.InjectDriversToWinPe;
                var loadedApps = new HashSet<string>(s.PreselectedWingetApps ?? [], StringComparer.OrdinalIgnoreCase);
                var pins = s.PinnedWingetVersions;
                foreach (var app in StarterApps)
                {
                    app.IsSelected = loadedApps.Contains(app.Id);
                    app.PinnedVersion = (pins is not null && pins.TryGetValue(app.Id, out var ver)) ? (ver ?? string.Empty) : string.Empty;
                }
                IsOnlineAccount = s.AccountMode == AccountSetupMode.OnlineMicrosoftAccount;
                IsProjectZeroFirstBoot = s.AccountMode != AccountSetupMode.OnlineMicrosoftAccount;
            }
            NotifyApprovalCounters();
            OnPropertyChanged(nameof(PreBuildDiffText));
            OnPropertyChanged(nameof(PreBuildDiffCompactSummary));
            var blockedNote = blockedProtected > 0 ? $" ({blockedProtected} protected item(s) blocked)" : string.Empty;
            StatusMessage = $"Imported preset '{displayName}'{blockedNote}.";
        });
    }

    private async Task CheckOrphanedMountsInternalAsync(CancellationToken ct)
    {
        await RunBusyAsync(CheckOrphanedMountsCommand, ct, async token =>
        {
            if (!IsElevated)
            {
                StatusMessage = "Checking mounted WIMs requires Administrator privileges.";
                return;
            }

            var res = await _dismRunner.GetMountedWimInfoAsync(token);
            var mounts = res.Succeeded ? DismOutputParser.ParseMountedWimInfo(res.StdOut) : [];
            StatusMessage = mounts.Count == 0
                ? "No orphaned DISM WIM mounts found."
                : $"Found {mounts.Count} mounted WIM path(s): {string.Join(", ", mounts)}";
            _logger.Info("Diagnostics", StatusMessage);
        });
    }

    private async Task RunBusyAsync(AsyncRelayCommand command, CancellationToken ct, Func<CancellationToken, Task> work)
    {
        _activeAsyncCommand = command;
        _isCanceling = false;
        IsBusy = true;
        ProgressValue = 0;

        try
        {
            await work(ct);
        }
        catch (OperationCanceledException)
        {
            _logger.Warning("Operation", "Operation canceled by user.");
            StatusMessage = "Operation canceled.";
        }
        catch (Exception ex)
        {
            _logger.Error("Operation", ex.ToString());
            StatusMessage = $"Error: {ex.Message}";
            MessageBox.Show(ex.Message, "Zero Builder", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isCanceling = false;
            ProgressValue = 0;
            _activeAsyncCommand = null;
            IsBusy = false;
        }
    }

    private void RebuildEvaluatedModifications(ImageInventory? inventory)
    {
        var evaluated = _matcher.Evaluate(_baseCatalog, inventory);
        _allModifications.Clear();

        foreach (var item in evaluated)
        {
            _allModifications.Add(new ModificationItemViewModel(item, NotifyApprovalCounters));
        }

        PrivacyModifications.Clear();
        foreach (var vm in _allModifications.Where(IsPrivacyItem).OrderBy(v => v.GroupOrder))
        {
            PrivacyModifications.Add(vm);
        }

        RefreshFilteredModifications();
        SelectedModification = FilteredModifications.FirstOrDefault();
        NotifyApprovalCounters();
    }

    private void ApplySafeDefaults() => ApplyProfile(ConfigurationProfileKind.MinimalSafe, "Minimal");

    private void ApplyProfile(ConfigurationProfileKind profile, string label)
    {
        var models = _allModifications.Select(m => m.Model).ToList();
        _presetService.ApplyProfile(profile, models, ImageInventory is not null);
        foreach (var vm in _allModifications)
        {
            vm.RefreshApprovalState();
        }
        NotifyApprovalCounters();
        StatusMessage = $"Applied '{label}' profile — Category C protected items remain locked.";
    }

    private void RejectAllModifications()
    {
        foreach (var vm in _allModifications)
        {
            vm.SetApprovedSilently(false);
        }
        NotifyApprovalCounters();
        StatusMessage = "All modifications turned off (nothing will be removed).";
    }

    private void RefreshDependencyChecks()
    {
        var models = _allModifications.Select(m => m.Model).ToList();
        DependencyCheck = _dependencyChecker.Validate(models, WallpaperChoice, CurrentStyleAndOobeSettings);
    }

    private static readonly HashSet<string> RecommendedPrivacyIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "cat-b-privacy-diag-required",
        "cat-b-privacy-advertising-id",
        "cat-b-privacy-consumer-features",
        "cat-b-privacy-copilot-policy",
        "cat-b-privacy-widgets-policy",
        "cat-b-privacy-activity-history",
        "cat-b-privacy-start-websearch",
        "cat-b-privacy-lockscreen-tips",
        "cat-b-privacy-delivery-opt",
        "cat-b-privacy-remote-assist",
        "cat-b-edge-background-off",
        "cat-b-feat-recall"
    };

    private void LoadIconPreviews()
    {
        WindowsDefaultIconPreviews.Clear();
        foreach (var (img, label) in NativeWindowsIconsHelper.LoadNativePreviewIcons())
        {
            WindowsDefaultIconPreviews.Add(new IconPreviewItem(img, label));
        }

        ProjectZeroIconPreviews.Clear();
        AllProjectZeroIcons.Clear();
        _previewIconSources.Clear();
        _allIconSources.Clear();
        var packDir = Path.Combine(_paths.AppRoot, "CustomIcons", "pack");
        if (Directory.Exists(packDir))
        {
            (string File, string Label)[] previewFiles =
            [
                ("this-pc.ico", "This PC"),
                ("explorer.ico", "File Explorer"),
                ("home.ico", "Home"),
                ("gallery.ico", "Gallery"),
                ("folder.ico", "Folder"),
                ("drive-os.ico", "OS Drive"),
                ("drive-usb.ico", "USB Drive"),
                ("printer.ico", "Printer"),
                ("uac-shield.ico", "UAC Shield"),
                ("control-panel.ico", "Control Panel"),
                ("settings.ico", "Settings"),
                ("file-pdf.ico", "PDF Document")
            ];
            foreach (var (file, label) in previewFiles)
            {
                var cached = CacheIcoSource(Path.Combine(packDir, file), $"{label} (Project Zero)");
                if (cached is not null)
                {
                    _previewIconSources.Add(cached);
                    ProjectZeroIconPreviews.Add(new IconPreviewItem(cached.OriginalBitmap, cached.Label));
                }
            }

            (string File, string Label)[] allFiles =
            [
                ("this-pc.ico", "This PC"), ("network.ico", "Network"), ("control-panel.ico", "Control Panel"), ("settings.ico", "Settings"), ("explorer.ico", "File Explorer"),
                ("home.ico", "Home"), ("gallery.ico", "Gallery"), ("recycle-empty.ico", "Recycle Empty"), ("recycle-full.ico", "Recycle Full"), ("uac-shield.ico", "UAC Shield"),
                ("shortcut-overlay.ico", "Shortcut Badge"), ("printer.ico", "Printer"), ("app-default.ico", "Default App"), ("user-folder.ico", "User"), ("folder.ico", "Folder"),
                ("folder-open.ico", "Open Folder"), ("folder-desktop.ico", "Desktop"), ("folder-documents.ico", "Documents"), ("folder-downloads.ico", "Downloads"), ("folder-pictures.ico", "Pictures"),
                ("folder-music.ico", "Music"), ("folder-videos.ico", "Videos"), ("folder-favorites.ico", "Favorites"), ("drive-os.ico", "OS Drive"), ("drive-fixed.ico", "Local Disk"),
                ("drive-network.ico", "Net Drive"), ("drive-network-off.ico", "Net Offline"), ("drive-usb.ico", "USB Blade"), ("drive-optical.ico", "Optical Disc"), ("file-generic.ico", "Document"),
                ("file-text.ico", "Text"), ("file-image.ico", "Image"), ("file-audio.ico", "Audio"), ("file-video.ico", "Video"), ("file-archive.ico", "Archive"),
                ("file-code.ico", "Code"), ("file-iso.ico", "ISO Image"), ("file-dll.ico", "System DLL"), ("file-msi.ico", "Installer"), ("file-reg.ico", "Registry"),
                ("file-font.ico", "Font File"), ("file-config.ico", "Config"), ("file-ps1.ico", "PowerShell"), ("file-pdf.ico", "PDF Doc"), ("file-web.ico", "Web / URL"), ("edge.ico", "Edge Browser")
            ];
            foreach (var (file, label) in allFiles)
            {
                var cached = CacheIcoSource(Path.Combine(packDir, file), label);
                if (cached is not null)
                {
                    _allIconSources.Add(cached);
                    AllProjectZeroIcons.Add(new IconPreviewItem(cached.OriginalBitmap, cached.Label));
                }
            }
        }

        RefreshTintedIconPreviews();
        OnPropertyChanged(nameof(ActiveIconPreviews));
        OnPropertyChanged(nameof(HasAllProjectZeroIcons));
        OpenIconGalleryCommand.RaiseCanExecuteChanged();
    }

    private sealed record CachedIconSource(
        string FilePath,
        string Label,
        int Width,
        int Height,
        int Stride,
        byte[] OriginalBgra,
        BitmapSource OriginalBitmap);

    private static CachedIconSource? CacheIcoSource(string fullPath, string label)
    {
        if (!File.Exists(fullPath)) return null;
        try
        {
            var decoder = BitmapDecoder.Create(new Uri(fullPath, UriKind.Absolute), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames.FirstOrDefault(f => f.PixelWidth == 128)
                ?? decoder.Frames.FirstOrDefault(f => f.PixelWidth == 64)
                ?? decoder.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
            if (frame is null) return null;

            var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            if (bgra.CanFreeze) bgra.Freeze();

            int w = bgra.PixelWidth;
            int h = bgra.PixelHeight;
            int stride = w * 4;
            var pixels = new byte[stride * h];
            bgra.CopyPixels(pixels, stride, 0);
            return new CachedIconSource(fullPath, label, w, h, stride, pixels, bgra);
        }
        catch
        {
            return null;
        }
    }

    private void SelectIconTintPreset(string? hex)
    {
        IconTintHex = string.IsNullOrWhiteSpace(hex) ? "Default" : hex;
    }

    private void RefreshTintedIconPreviews()
    {
        if (_previewIconSources.Count == 0 && _allIconSources.Count == 0)
        {
            return;
        }

        ApplyTintToIconList(_previewIconSources, ProjectZeroIconPreviews);
        if (IsIconGalleryOpen)
        {
            RefreshAllGalleryIconPreviews();
        }
    }

    private void RefreshAllGalleryIconPreviews()
    {
        ApplyTintToIconList(_allIconSources, AllProjectZeroIcons);
        _lastAppliedAllIconsTintHex = IconTintHex;
    }

    private void ApplyTintToIconList(List<CachedIconSource> sources, ObservableCollection<IconPreviewItem> targets)
    {
        bool hasTint = IconTintEngine.TryParseTintHex(IconTintHex, out var hue, out var sat, out _, out _, out _);
        int count = Math.Min(sources.Count, targets.Count);
        for (int i = 0; i < count; i++)
        {
            var src = sources[i];
            if (!hasTint)
            {
                targets[i].Image = src.OriginalBitmap;
                continue;
            }

            if (_tintScratchBuffer.Length < src.OriginalBgra.Length)
            {
                _tintScratchBuffer = new byte[src.OriginalBgra.Length];
            }

            var dstSpan = _tintScratchBuffer.AsSpan(0, src.OriginalBgra.Length);
            IconTintEngine.TintBgra32Buffer(src.OriginalBgra, dstSpan, hue, sat);
            var bmp = BitmapSource.Create(src.Width, src.Height, 96, 96, PixelFormats.Bgra32, null, _tintScratchBuffer, src.Stride);
            if (bmp.CanFreeze) bmp.Freeze();
            targets[i].Image = bmp;
        }
    }

    private void OpenWallpaperGallery()
    {
        if (_allWallpaperItems.Count == 0)
        {
            LoadWallpaperGalleryItems();
        }
        IsWallpaperGalleryOpen = true;
    }

    private void BrowseWallpaperFolder()
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Choose a local wallpaper folder (e.g. cloned shell-wallpapers/images)",
            InitialDirectory = HasCustomWallpaperFolder
                ? _customWallpaperFolderPath
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            var chosen = dlg.FolderName;
            var subImages = Path.Combine(chosen, "images");
            if (Directory.Exists(subImages) && WallpaperAssetResolver.EnumerateImages(subImages).Count > 0)
            {
                chosen = subImages;
            }
            _customWallpaperFolderPath = chosen;
            OnPropertyChanged(nameof(CustomWallpaperFolderPath));
            OnPropertyChanged(nameof(HasCustomWallpaperFolder));
            OnPropertyChanged(nameof(CustomWallpaperFolderName));
            LoadWallpaperGalleryItems();
            WallpaperSourceFilter = "Folder";
        }
    }

    private void LoadWallpaperGalleryItems()
    {
        _wallpaperThumbLoadVersion++;
        _wallpaperThumbsStartedForCurrentVersion = false;
        CancelOnlineThumbnailDownloads();
        var preservedOnline = _allWallpaperItems.Where(i => i.IsOnline).ToList();
        _allWallpaperItems.Clear();

        var builtInDir = Path.Combine(_paths.AppRoot, "wallpapers");
        var w1 = WallpaperAssetResolver.Resolve(builtInDir, WallpaperChoice.Wallpaper1);
        var w2 = WallpaperAssetResolver.Resolve(builtInDir, WallpaperChoice.Wallpaper2);
        if (!string.IsNullOrWhiteSpace(w1))
        {
            _allWallpaperItems.Add(new WallpaperGalleryItem(
                w1,
                WallpaperAssetResolver.FormatDisplayName(w1),
                "Project Zero 4K",
                WallpaperChoice.Wallpaper1,
                WallpaperChoice == WallpaperChoice.Wallpaper1));
        }
        if (!string.IsNullOrWhiteSpace(w2))
        {
            _allWallpaperItems.Add(new WallpaperGalleryItem(
                w2,
                WallpaperAssetResolver.FormatDisplayName(w2),
                "Project Zero 4K",
                WallpaperChoice.Wallpaper2,
                WallpaperChoice == WallpaperChoice.Wallpaper2));
        }

        if (HasCustomWallpaperFolder)
        {
            var label = CustomWallpaperFolderName;
            foreach (var img in WallpaperAssetResolver.EnumerateImages(_customWallpaperFolderPath))
            {
                if (Path.GetFileName(img).Equals("preview.png", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                _allWallpaperItems.Add(new WallpaperGalleryItem(
                    img,
                    WallpaperAssetResolver.FormatDisplayName(img),
                    label,
                    null,
                    WallpaperChoice == WallpaperChoice.Custom &&
                    string.Equals(CustomWallpaperPath, img, StringComparison.OrdinalIgnoreCase)));
            }
        }

        foreach (var online in preservedOnline)
        {
            _allWallpaperItems.Add(online);
        }

        RefreshFilteredWallpapers();
        if (IsWallpaperGalleryOpen)
        {
            StartWallpaperThumbnailDecodeIfNeeded();
            if (WallpaperSourceFilter == "Online")
            {
                StartOnlineWallpaperThumbnailsIfNeeded();
            }
        }
    }

    private void StartWallpaperThumbnailDecodeIfNeeded()
    {
        if (_wallpaperThumbsStartedForCurrentVersion || _allWallpaperItems.Count == 0)
        {
            return;
        }

        _wallpaperThumbsStartedForCurrentVersion = true;
        int version = _wallpaperThumbLoadVersion;
        var snapshot = _allWallpaperItems.Where(i => !i.IsOnline).ToList();
        _ = Task.Run(() =>
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null) return;

            foreach (var item in snapshot)
            {
                if (_wallpaperThumbLoadVersion != version) break;
                if (item.Thumbnail is not null || string.IsNullOrWhiteSpace(item.FilePath) || !File.Exists(item.FilePath)) continue;
                var bmp = DecodeThumbnailBitmap(item.FilePath);
                if (bmp is not null)
                {
                    dispatcher.InvokeAsync(() =>
                    {
                        if (_wallpaperThumbLoadVersion == version)
                        {
                            item.Thumbnail = bmp;
                        }
                    }, System.Windows.Threading.DispatcherPriority.Background);
                }
            }
        });
    }

    private static BitmapImage? DecodeThumbnailBitmap(string filePath)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 280;
            bmp.UriSource = new Uri(filePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private async Task EnsureOnlineWallpapersLoadedAsync()
    {
        await LoadOnlineWallpapersInternalAsync(forceRefresh: false, CancellationToken.None);
    }

    private async Task LoadOnlineWallpapersInternalAsync(bool forceRefresh, CancellationToken ct)
    {
        if (IsLoadingOnlineWallpapers) return;
        IsLoadingOnlineWallpapers = true;
        OnlineWallpaperStatusText = "Loading wallpapers from ilyamiro/shell-wallpapers...";

        try
        {
            var workDir = OfflineOptimizationEngine.EnsureWorkDirectory(WorkDirectory);
            var entries = await _remoteWallpaperService.FetchCatalogAsync(workDir, forceRefresh, ct);
            _allWallpaperItems.RemoveAll(i => i.IsOnline);

            foreach (var entry in entries)
            {
                var localPath = GitHubWallpaperCatalogService.GetLocalCachePath(workDir, entry);
                var existingPath = File.Exists(localPath) ? localPath : string.Empty;
                var item = new WallpaperGalleryItem(
                    existingPath,
                    entry.DisplayName,
                    entry.CategoryLabel,
                    null,
                    WallpaperChoice == WallpaperChoice.Custom &&
                    !string.IsNullOrEmpty(existingPath) &&
                    string.Equals(CustomWallpaperPath, existingPath, StringComparison.OrdinalIgnoreCase),
                    entry);
                _allWallpaperItems.Add(item);
            }

            HasOnlineWallpapersLoaded = entries.Count > 0;
            OnlineWallpaperStatusText = entries.Count > 0
                ? $"Loaded {entries.Count} wallpapers from ilyamiro/shell-wallpapers (cached locally when selected)."
                : "No wallpapers found in repository.";

            RefreshFilteredWallpapers();
            if (IsWallpaperGalleryOpen && WallpaperSourceFilter is "Online" or "All")
            {
                StartOnlineWallpaperThumbnailsIfNeeded();
            }
        }
        catch (OperationCanceledException)
        {
            OnlineWallpaperStatusText = "Wallpaper catalog request canceled.";
        }
        catch (Exception ex)
        {
            _logger.Warning("Wallpaper", $"Online shell-wallpapers fetch failed: {ex.Message}");
            OnlineWallpaperStatusText = $"Could not load online wallpapers ({ex.Message}). You can also load a local folder.";
        }
        finally
        {
            IsLoadingOnlineWallpapers = false;
        }
    }

    private void CancelOnlineThumbnailDownloads()
    {
        var old = _onlineThumbCts;
        _onlineThumbCts = null;
        try { old?.Cancel(); } catch { }
    }

    private void StartOnlineWallpaperThumbnailsIfNeeded()
    {
        var pending = _allWallpaperItems
            .Where(i => i.IsOnline && i.Thumbnail is null)
            .ToList();
        if (pending.Count == 0) return;

        CancelOnlineThumbnailDownloads();
        var cts = new CancellationTokenSource();
        _onlineThumbCts = cts;
        var token = cts.Token;
        int version = _wallpaperThumbLoadVersion;
        string workDir = OfflineOptimizationEngine.EnsureWorkDirectory(WorkDirectory);

        _ = Task.Run(async () =>
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null) return;

            using var gate = new SemaphoreSlim(3, 3);
            var tasks = pending.Select(async item =>
            {
                if (token.IsCancellationRequested || _wallpaperThumbLoadVersion != version) return;
                await gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (token.IsCancellationRequested || _wallpaperThumbLoadVersion != version || item.RemoteEntry is null) return;
                    var localFile = !string.IsNullOrEmpty(item.FilePath) && File.Exists(item.FilePath)
                        ? item.FilePath
                        : await _remoteWallpaperService.EnsureImageCachedAsync(workDir, item.RemoteEntry, token).ConfigureAwait(false);

                    var bmp = DecodeThumbnailBitmap(localFile);
                    if (bmp is not null && !token.IsCancellationRequested)
                    {
                        _ = dispatcher.InvokeAsync(() =>
                        {
                            if (_wallpaperThumbLoadVersion == version && !token.IsCancellationRequested)
                            {
                                item.FilePath = localFile;
                                item.Thumbnail = bmp;
                            }
                        }, System.Windows.Threading.DispatcherPriority.Background);
                    }
                }
                catch
                {
                    // Skip individual download error cleanly
                }
                finally
                {
                    gate.Release();
                }
            });

            try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { }
            finally
            {
                if (ReferenceEquals(_onlineThumbCts, cts)) _onlineThumbCts = null;
                try { cts.Dispose(); } catch { }
            }
        });
    }

    private void RefreshFilteredWallpapers()
    {
        var q = WallpaperSearch.Trim();
        FilteredWallpapers.Clear();
        foreach (var item in _allWallpaperItems)
        {
            bool sourceOk = WallpaperSourceFilter switch
            {
                "Built-in" => item.BuiltInChoice is not null,
                "Folder" => item.BuiltInChoice is null && !item.IsOnline,
                "Online" => item.IsOnline,
                _ => !item.IsOnline || HasOnlineWallpapersLoaded
            };
            if (!sourceOk) continue;

            if (!string.IsNullOrEmpty(q) &&
                !item.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !item.SourceLabel.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            FilteredWallpapers.Add(item);
        }
    }

    private void UpdateWallpaperSelectionFlags()
    {
        foreach (var item in _allWallpaperItems)
        {
            item.IsSelected = item.BuiltInChoice is { } bc
                ? WallpaperChoice == bc
                : WallpaperChoice == WallpaperChoice.Custom &&
                  !string.IsNullOrEmpty(item.FilePath) &&
                  string.Equals(CustomWallpaperPath, item.FilePath, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void SelectWallpaperGalleryItem(WallpaperGalleryItem? item)
    {
        if (item is null) return;

        if (item.BuiltInChoice is { } builtIn)
        {
            WallpaperChoice = builtIn;
            UpdateWallpaperSelectionFlags();
            IsWallpaperGalleryOpen = false;
            return;
        }

        if (!string.IsNullOrWhiteSpace(item.FilePath) && File.Exists(item.FilePath))
        {
            CustomWallpaperPath = item.FilePath;
            WallpaperChoice = WallpaperChoice.Custom;
            UpdateWallpaperSelectionFlags();
            IsWallpaperGalleryOpen = false;
            return;
        }

        if (item.RemoteEntry is { } remote)
        {
            _ = SelectRemoteWallpaperAsync(item, remote);
        }
    }

    private async Task SelectRemoteWallpaperAsync(WallpaperGalleryItem item, RemoteWallpaperEntry remote)
    {
        try
        {
            OnlineWallpaperStatusText = $"Downloading {item.DisplayName}...";
            StatusMessage = $"Downloading wallpaper {item.DisplayName}...";
            var localPath = await _remoteWallpaperService.EnsureImageCachedAsync(OfflineOptimizationEngine.EnsureWorkDirectory(WorkDirectory), remote);
            item.FilePath = localPath;
            item.Thumbnail ??= DecodeThumbnailBitmap(localPath);
            CustomWallpaperPath = localPath;
            WallpaperChoice = WallpaperChoice.Custom;
            UpdateWallpaperSelectionFlags();
            OnlineWallpaperStatusText = $"Selected {item.DisplayName}.";
            StatusMessage = $"Selected wallpaper: {item.DisplayName}";
            IsWallpaperGalleryOpen = false;
        }
        catch (Exception ex)
        {
            _logger.Warning("Wallpaper", $"Failed to download '{remote.RelativeRepoPath}': {ex.Message}");
            OnlineWallpaperStatusText = $"Download failed for {item.DisplayName}: {ex.Message}";
            StatusMessage = "Wallpaper download failed.";
        }
    }

    private static bool IsPrivacyItem(ModificationItemViewModel vm) =>
        vm.Def.Category == ModificationCategory.B_Optional &&
        vm.Def.TargetType is not ModificationTargetType.ProvisionedAppx and not ModificationTargetType.VisualAsset;

    private void SetPrivacy(bool recommended)
    {
        foreach (var vm in PrivacyModifications)
        {
            vm.SetApprovedSilently(recommended && RecommendedPrivacyIds.Contains(vm.Id));
        }
        NotifyApprovalCounters();
        StatusMessage = recommended
            ? "Recommended privacy applied (no device access or features changed)."
            : "All privacy and feature changes turned off.";
    }

    private void RefreshFilteredModifications()
    {
        var search = ModSearch.Trim();
        FilteredModifications.Clear();

        foreach (var vm in _allModifications)
        {
            // Privacy/feature items live on their own page; the visual preset lives on Style & account.
            if (vm.Def.Category == ModificationCategory.B_Optional && vm.Def.TargetType != ModificationTargetType.ProvisionedAppx)
            {
                continue;
            }

            var passesCategory = ModFilter switch
            {
                "Safe" => vm.Category == ModificationCategory.A_Safe,
                "Optional" => vm.Category == ModificationCategory.B_Optional,
                "Protected" => vm.Category == ModificationCategory.C_Protected,
                "Detected" => vm.DetectedInImage,
                _ => true
            };

            if (!passesCategory) continue;

            if (!string.IsNullOrEmpty(search) &&
                !vm.Name.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                !vm.Id.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                !vm.Def.MatchPattern.Contains(search, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            FilteredModifications.Add(vm);
        }
    }

    private void RefreshFilteredInventory()
    {
        FilteredAppx.Clear();
        FilteredFeatures.Clear();
        FilteredCapabilities.Clear();
        FilteredPackages.Clear();

        if (ImageInventory is null) return;
        var q = InventorySearch.Trim();

        foreach (var a in ImageInventory.ProvisionedApps)
        {
            if (string.IsNullOrEmpty(q) ||
                a.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.PackageName.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredAppx.Add(a);
            }
        }

        foreach (var f in ImageInventory.Features)
        {
            if (string.IsNullOrEmpty(q) || f.FeatureName.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredFeatures.Add(f);
            }
        }

        foreach (var c in ImageInventory.Capabilities)
        {
            if (string.IsNullOrEmpty(q) || c.CapabilityIdentity.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredCapabilities.Add(c);
            }
        }

        foreach (var p in ImageInventory.Packages)
        {
            if (string.IsNullOrEmpty(q) || p.PackageIdentity.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredPackages.Add(p);
            }
        }
    }

    private void OnLoggerEntryLogged(LogEntry entry)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        dispatcher.InvokeAsync(() =>
        {
            AllLogEntries.Add(entry);
            if (MatchesLogFilter(entry))
            {
                FilteredLogEntries.Add(entry);
            }
        });
    }

    private void RefreshFilteredLogs()
    {
        FilteredLogEntries.Clear();
        foreach (var entry in AllLogEntries)
        {
            if (MatchesLogFilter(entry))
            {
                FilteredLogEntries.Add(entry);
            }
        }
    }

    private bool MatchesLogFilter(LogEntry entry) =>
        LogLevelFilter == "All" ||
        entry.Level.ToString().Equals(LogLevelFilter, StringComparison.OrdinalIgnoreCase);

    private void NotifyApprovalCounters()
    {
        OnPropertyChanged(nameof(ApprovedCount));
        OnPropertyChanged(nameof(ProtectedCount));
        OnPropertyChanged(nameof(KeptCount));
        OnPropertyChanged(nameof(ExperimentalApprovedCount));
        OnPropertyChanged(nameof(AppsRemovedCount));
        OnPropertyChanged(nameof(PrivacyEnabledCount));
        OnPropertyChanged(nameof(PreBuildDiffText));
        OnPropertyChanged(nameof(PreBuildDiffCompactSummary));
        RefreshDependencyChecks();
    }

    private void RaiseCommandStates()
    {
        BrowseIsoCommand.RaiseCanExecuteChanged();
        ClearIsoCommand.RaiseCanExecuteChanged();
        BrowseWorkDirCommand.RaiseCanExecuteChanged();
        BrowseCustomWallpaperCommand.RaiseCanExecuteChanged();
        BrowseWallpaperFolderCommand.RaiseCanExecuteChanged();
        ApplySafeDefaultsCommand.RaiseCanExecuteChanged();
        ApplyBalancedPrivacyCommand.RaiseCanExecuteChanged();
        ApplyGamingCleanCommand.RaiseCanExecuteChanged();
        ApplyMaximumCleanCommand.RaiseCanExecuteChanged();
        PrivacyRecommendedCommand.RaiseCanExecuteChanged();
        PrivacyAllOffCommand.RaiseCanExecuteChanged();
        RejectAllCommand.RaiseCanExecuteChanged();
        CancelOperationCommand.RaiseCanExecuteChanged();
        RefreshPreflightCommand.RaiseCanExecuteChanged();
        InspectIsoCommand.RaiseCanExecuteChanged();
        RunDeepInventoryCommand.RaiseCanExecuteChanged();
        ExportConfigCommand.RaiseCanExecuteChanged();
        ExportReportCommand.RaiseCanExecuteChanged();
        ExportAllCommand.RaiseCanExecuteChanged();
        RunDryRunCommand.RaiseCanExecuteChanged();
        RunOptimizationEngineCommand.RaiseCanExecuteChanged();
        BuildIsoCommand.RaiseCanExecuteChanged();
        CleanWorkCacheCommand.RaiseCanExecuteChanged();
        LoadConfigCommand.RaiseCanExecuteChanged();
        ImportPresetCommand.RaiseCanExecuteChanged();
        ExportPresetCommand.RaiseCanExecuteChanged();
        ExportPreBuildDiffCommand.RaiseCanExecuteChanged();
        CheckOrphanedMountsCommand.RaiseCanExecuteChanged();
        BrowseDriverFolderCommand.RaiseCanExecuteChanged();
        ClearDriverFolderCommand.RaiseCanExecuteChanged();
        ExportHostDriversCommand.RaiseCanExecuteChanged();
        ClearStarterAppsCommand.RaiseCanExecuteChanged();
    }
}
