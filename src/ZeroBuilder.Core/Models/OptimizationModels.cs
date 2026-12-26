using System.Text.Json.Serialization;

namespace ZeroBuilder.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ConfigurationProfileKind
{
    MinimalSafe,
    BalancedPrivacy,
    GamingClean,
    MaximumClean
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WallpaperChoice
{
    None,
    Wallpaper1,
    Wallpaper2,
    Custom
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ThemeModeChoice
{
    Dark,
    Light
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TaskbarAlignmentChoice
{
    Center,
    Left
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AccountSetupMode
{
    ProjectZeroFirstBootSetup,
    OnlineMicrosoftAccount
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SystemIconPackChoice
{
    WindowsDefault,
    ProjectZeroMinimal
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum IsoBuildMode
{
    FastLightIso,
    FullOfflineWim
}

public sealed record StyleAndOobeSettings(
    bool ApplyCustomStyle = true,
    ThemeModeChoice ThemeMode = ThemeModeChoice.Dark,
    TaskbarAlignmentChoice TaskbarAlignment = TaskbarAlignmentChoice.Center,
    bool HideTaskbarSearch = false,
    bool HideTaskViewButton = true,
    bool HideWidgetsButton = true,
    bool HideChatButton = true,
    string AccentColorHex = "Default",
    WallpaperChoice WallpaperChoice = WallpaperChoice.Wallpaper1,
    string? CustomWallpaperPath = null,
    AccountSetupMode AccountMode = AccountSetupMode.ProjectZeroFirstBootSetup,
    bool ShowFileExtensions = true,
    bool OpenExplorerToThisPc = true,
    bool UseCompactExplorerView = false,
    bool UseClassicContextMenu = false,
    SystemIconPackChoice IconPack = SystemIconPackChoice.WindowsDefault,
    bool ShowHiddenFiles = false,
    bool EnableTaskbarEndTask = true,
    string ComputerName = "ProjectZero",
    bool EnableClipboardHistory = true,
    bool EnableStorageSenseDaily = true,
    bool BypassHardwareRequirements = false,
    bool TrimOtherEditions = false,
    string IconTintHex = "Default",
    bool EnableCompactOs = true,
    bool DisableReservedStorage = true,
    string? DriverFolderPath = null,
    bool InjectDriversToWinPe = true,
    IReadOnlyList<string>? PreselectedWingetApps = null,
    bool SplitInstallWimForFat32 = false,
    IReadOnlyDictionary<string, string>? PinnedWingetVersions = null);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DependencyIssueSeverity
{
    Info,
    Warning,
    Error
}

public sealed record DependencyIssue(
    string ModificationId,
    DependencyIssueSeverity Severity,
    string Message);

public sealed record DependencyCheckResult(
    bool CanProceed,
    IReadOnlyList<DependencyIssue> Issues);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModificationExecutionStatus
{
    AppliedAndVerified,
    SkippedNotPresent,
    BlockedProtected,
    DryRunPlanned,
    Failed,
    UnchangedByDependency
}

public sealed record ModificationExecutionItem(
    string ModificationId,
    string Name,
    ModificationTargetType TargetType,
    ModificationExecutionStatus Status,
    string Detail,
    long DurationMs,
    int? DismExitCode = null,
    string? BeforeState = null,
    string? AfterState = null);

public sealed record ServicingExecutionReport(
    DateTimeOffset ExecutedUtc,
    bool IsDryRun,
    string SourceIsoFileName,
    string EditionName,
    string? ServicedWimPath,
    string? ServicedWimSha256,
    bool ProtectedIntegrityVerified,
    long TotalDurationMs,
    IReadOnlyList<ModificationExecutionItem> Items,
    IReadOnlyList<string> Warnings,
    string? GeneratedUnattendPath = null,
    string? OutputIsoPath = null,
    string? OutputIsoSha256 = null,
    string? BuildManifestPath = null,
    string? IsoEngineUsed = null,
    IsoBuildMode BuildMode = IsoBuildMode.FastLightIso);
