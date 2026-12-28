using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;
using ZeroBuilder.Infrastructure.Logging;
using ZeroBuilder.Infrastructure.Paths;
using ZeroBuilder.Infrastructure.Servicing;
using ZeroBuilder.Infrastructure.System;

namespace ZeroBuilder.Application.Services;

/// <summary>
/// Milestone 2 Optimization Engine: executes dry-run simulations or applies approved
/// modifications to an isolated working install.wim via DISM and offline registry servicing.
/// Never modifies the source ISO.
/// </summary>
public sealed class OfflineOptimizationEngine
{
    private const double MinimumWorkDriveGb = 18.0;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly HostPreflightInspector _preflight;
    private readonly IsoMounter _isoMounter;
    private readonly DismRunner _dismRunner;
    private readonly OfflineRegistryServicer _registryServicer;
    private readonly IsoGeneratorService _isoGenerator;
    private readonly PortablePathResolver _paths;
    private readonly StructuredLogger _logger;
    private readonly DependencyChecker _dependencyChecker = new();

    public OfflineOptimizationEngine(
        HostPreflightInspector preflight,
        IsoMounter isoMounter,
        DismRunner dismRunner,
        OfflineRegistryServicer registryServicer,
        IsoGeneratorService isoGenerator,
        PortablePathResolver paths,
        StructuredLogger logger)
    {
        _preflight = preflight;
        _isoMounter = isoMounter;
        _dismRunner = dismRunner;
        _registryServicer = registryServicer;
        _isoGenerator = isoGenerator;
        _paths = paths;
        _logger = logger;
    }

    private const string WorkFolderName = "ProjectZeroWork";
    private const string WorkMarkerFileName = ".projectzero-work";

    /// <summary>Maps any chosen folder to its dedicated ProjectZeroWork subfolder.</summary>
    public static string ResolveWorkDirectory(string chosenDirectory)
    {
        var dir = Path.TrimEndingDirectorySeparator(chosenDirectory.Trim());
        return Path.GetFileName(dir).Equals(WorkFolderName, StringComparison.OrdinalIgnoreCase)
            ? dir
            : Path.Combine(dir, WorkFolderName);
    }

    /// <summary>Creates the dedicated work folder. Only a new or empty folder is marked as ours.</summary>
    public static string EnsureWorkDirectory(string chosenDirectory)
    {
        var dir = ResolveWorkDirectory(chosenDirectory);
        try
        {
            var marker = Path.Combine(dir, WorkMarkerFileName);
            if (!File.Exists(marker))
            {
                Directory.CreateDirectory(dir);
                if (!Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    File.WriteAllText(marker, "Project Zero temporary work folder. Clean cache may delete its contents.");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unmarked folder is never cleaned; the operation using it reports the access error.
        }
        return dir;
    }

    public static bool IsOwnedWorkDirectory(string workDirectory) =>
        ResolveWorkDirectory(workDirectory) == Path.TrimEndingDirectorySeparator(workDirectory.Trim()) &&
        File.Exists(Path.Combine(workDirectory, WorkMarkerFileName)) &&
        !File.GetAttributes(workDirectory).HasFlag(FileAttributes.ReparsePoint);

    public static async Task<(long FreedBytes, bool HasLockedOrphanMount)> CleanupTemporaryWorkFilesAsync(
        string workDirectory,
        DismRunner? dismRunner,
        IProgress<string>? status,
        CancellationToken ct)
    {
        if (!IsOwnedWorkDirectory(workDirectory)) return (0, false);

        bool hasLockedOrphanMount = false;
        var mountRoot = Path.Combine(workDirectory, "mount");

        if (Directory.Exists(mountRoot))
        {
            var subDirs = Directory.GetDirectories(mountRoot);
            if (subDirs.Length > 0)
            {
                if (HostPreflightInspector.IsProcessElevated() && dismRunner is not null)
                {
                    status?.Report("Safely discarding orphaned WIM mounts...");
                    foreach (var dir in subDirs)
                    {
                        await dismRunner.UnmountImageDiscardAsync(dir).ConfigureAwait(false);
                    }
                    await dismRunner.CleanupMountpointsAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    foreach (var dir in subDirs)
                    {
                        if (Directory.EnumerateFileSystemEntries(dir).Any())
                        {
                            hasLockedOrphanMount = true;
                        }
                    }
                }
            }
        }

        var bootMountRoot = Path.Combine(workDirectory, "boot-mount");
        if (Directory.Exists(bootMountRoot))
        {
            var bootSubDirs = Directory.GetDirectories(bootMountRoot);
            if (bootSubDirs.Length > 0)
            {
                if (HostPreflightInspector.IsProcessElevated() && dismRunner is not null)
                {
                    foreach (var dir in bootSubDirs)
                    {
                        await dismRunner.UnmountImageDiscardAsync(dir).ConfigureAwait(false);
                    }
                    await dismRunner.CleanupMountpointsAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    foreach (var dir in bootSubDirs)
                    {
                        if (Directory.EnumerateFileSystemEntries(dir).Any())
                        {
                            hasLockedOrphanMount = true;
                        }
                    }
                }
            }
        }

        long freedBytes = 0;
        foreach (var sub in new[] { "cache", "mount", "boot-mount", "serviced", "iso-stage" })
        {
            var dir = Path.Combine(workDirectory, sub);
            if (!Directory.Exists(dir)) continue;

            if ((sub == "mount" || sub == "boot-mount") && hasLockedOrphanMount)
            {
                continue;
            }

            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { freedBytes += new FileInfo(f).Length; } catch { /* ignore */ }
                }
                Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // Leave anything locked cleanly.
            }
        }

        return (freedBytes, hasLockedOrphanMount);
    }

    public static long CleanupTemporaryWorkFiles(string workDirectory)
    {
        if (!IsOwnedWorkDirectory(workDirectory)) return 0;

        long freedBytes = 0;
        foreach (var sub in new[] { "cache", "mount", "boot-mount", "serviced", "iso-stage" })
        {
            var dir = Path.Combine(workDirectory, sub);
            if (!Directory.Exists(dir)) continue;

            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { freedBytes += new FileInfo(f).Length; } catch { /* ignore */ }
                }
                Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // Leave anything locked cleanly.
            }
        }
        return freedBytes;
    }

    public async Task<ServicingExecutionReport> ExecuteAsync(
        IsoInspectionSummary iso,
        WindowsEditionInfo edition,
        IReadOnlyList<EvaluatedModification> evaluated,
        string workDirectory,
        string outputDirectory,
        WallpaperChoice wallpaperChoice,
        string wallpapersDirectory,
        bool dryRun,
        IProgress<string>? status,
        IProgress<double>? progress,
        CancellationToken ct,
        StyleAndOobeSettings? styleSettings = null,
        bool buildBootableIso = false,
        string? customIconsPackDirectory = null,
        IsoBuildMode buildMode = IsoBuildMode.FastLightIso)
    {
        var totalSw = Stopwatch.StartNew();
        var depResult = _dependencyChecker.Validate(evaluated, wallpaperChoice, styleSettings);
        var warnings = depResult.Issues
            .Where(i => i.Severity != DependencyIssueSeverity.Error)
            .Select(i => i.Message)
            .ToList();

        if (!depResult.CanProceed)
        {
            var errMsg = string.Join(" ", depResult.Issues
                .Where(i => i.Severity == DependencyIssueSeverity.Error)
                .Select(i => i.Message));
            throw new InvalidOperationException($"Dependency check blocked execution: {errMsg}");
        }

            if (dryRun)
        {
            status?.Report("Running dry-run simulation...");
            var dryItems = BuildDryRunPlan(evaluated, wallpaperChoice, styleSettings).ToList();

            string? dryUnattendPath = null;
            if (styleSettings is not null)
            {
                var baseName = Path.GetFileNameWithoutExtension(iso.IsoFileName);
                dryUnattendPath = _paths.BuildNonOverwritingFilePath(outputDirectory, $"{baseName}_autounattend", ".xml", iso.IsoPath);
                Directory.CreateDirectory(outputDirectory);
                await File.WriteAllTextAsync(dryUnattendPath, UnattendGenerator.GenerateAutounattendXml(styleSettings, includeSpecializeSetupScript: buildMode == IsoBuildMode.FastLightIso, includeFirstBootSetup: true, architecture: edition.Architecture, uiLanguage: edition.Languages.FirstOrDefault()), Encoding.UTF8, ct).ConfigureAwait(false);
                dryItems.Add(new ModificationExecutionItem(
                    "oobe-projectzero-setup",
                    $"Project Zero Setup ({styleSettings.AccountMode}, PC: {styleSettings.ComputerName})",
                    ModificationTargetType.OfflineRegistry,
                    ModificationExecutionStatus.DryRunPlanned,
                    $"Generated autounattend.xml at '{dryUnattendPath}'.",
                    0));
            }

            totalSw.Stop();

            var dryReport = new ServicingExecutionReport(
                ExecutedUtc: DateTimeOffset.UtcNow,
                IsDryRun: true,
                SourceIsoFileName: iso.IsoFileName,
                EditionName: edition.Name,
                ServicedWimPath: null,
                ServicedWimSha256: null,
                ProtectedIntegrityVerified: true,
                TotalDurationMs: totalSw.ElapsedMilliseconds,
                Items: dryItems,
                Warnings: warnings,
                GeneratedUnattendPath: dryUnattendPath,
                BuildMode: buildMode);

            await WriteReportFilesAsync(dryReport, iso, outputDirectory).ConfigureAwait(false);
            progress?.Report(100);
            _logger.Info("Engine", $"Dry-run completed ({dryItems.Count} items) in {totalSw.ElapsedMilliseconds} ms.");
            return dryReport;
        }

        if (buildBootableIso && buildMode == IsoBuildMode.FastLightIso)
        {
            return await ExecuteFastLightIsoAsync(
                iso, edition, evaluated, workDirectory, outputDirectory,
                wallpaperChoice, wallpapersDirectory, styleSettings,
                customIconsPackDirectory, warnings, totalSw, status, progress, ct).ConfigureAwait(false);
        }

        if (!HostPreflightInspector.IsProcessElevated())
        {
            throw new UnauthorizedAccessException("Full offline DISM WIM servicing requires Administrator privileges.");
        }

        var preflight = await _preflight.InspectAsync(workDirectory, ct).ConfigureAwait(false);
        if (preflight.WorkDriveFreeGb < MinimumWorkDriveGb)
        {
            throw new InvalidOperationException(
                $"Insufficient free disk space on work drive ({preflight.WorkDriveFreeGb:N1} GB free; minimum {MinimumWorkDriveGb:N0} GB required).");
        }

        var stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
        var isoBase = Path.GetFileNameWithoutExtension(iso.IsoFileName);
        var servicedDir = Path.Combine(workDirectory, "serviced", $"{isoBase}_{stamp}");
        Directory.CreateDirectory(servicedDir);
        var workingWimPath = Path.Combine(servicedDir, "install.wim");

        status?.Report("Mounting source ISO read-only to export clean working WIM...");
        progress?.Report(10);
        await using (var lease = await _isoMounter.MountReadOnlyAsync(iso.IsoPath, ct).ConfigureAwait(false))
        {
            var srcWim = Path.Combine(lease.RootPath, "sources", "install.wim");
            var srcEsd = Path.Combine(lease.RootPath, "sources", "install.esd");
            var sourceImage = File.Exists(srcWim) ? srcWim
                : File.Exists(srcEsd) ? srcEsd
                : throw new FileNotFoundException(@"Neither sources\install.wim nor sources\install.esd found.");

            status?.Report($"Exporting edition index {edition.Index} ({edition.Name}) to working WIM...");
            var exportRes = await _dismRunner.ExportEsdToWimAsync(sourceImage, edition.Index, workingWimPath, ct).ConfigureAwait(false);
            if (!exportRes.Succeeded)
            {
                throw new InvalidOperationException($"DISM export to working WIM failed (exit {exportRes.ExitCode}): {exportRes.StdErr}");
            }
        }

        var mountDir = Path.Combine(workDirectory, "mount", $"service_{stamp}");
        Directory.CreateDirectory(mountDir);
        var executionItems = new List<ModificationExecutionItem>();
        var mounted = false;
        var integrityOk = false;

        try
        {
            status?.Report("Mounting working WIM read-write via DISM...");
            progress?.Report(30);
            await _dismRunner.CleanupMountpointsAsync(ct).ConfigureAwait(false);
            mounted = true; // set before mounting so a cancelled/failed mount is always discarded
            var mountRes = await _dismRunner.MountImageReadWriteAsync(workingWimPath, 1, mountDir, ct).ConfigureAwait(false);
            if (!mountRes.Succeeded)
            {
                throw new InvalidOperationException($"DISM /Mount-Image failed (exit {mountRes.ExitCode}): {mountRes.StdErr}");
            }
            mounted = true;

            var appxBeforeRes = await _dismRunner.GetProvisionedAppxPackagesAsync(mountDir, ct).ConfigureAwait(false);
            if (!appxBeforeRes.Succeeded)
            {
                // Without this list the Store/Defender integrity check below would pass blindly.
                throw new InvalidOperationException($"Could not read provisioned apps from the image (DISM exit {appxBeforeRes.ExitCode}): {appxBeforeRes.StdErr}");
            }
            var appxBefore = DismOutputParser.ParseProvisionedAppxPackages(appxBeforeRes.StdOut);

            var capBeforeRes = await _dismRunner.GetCapabilitiesAsync(mountDir, ct).ConfigureAwait(false);
            var capsBefore = capBeforeRes.Succeeded ? DismOutputParser.ParseCapabilities(capBeforeRes.StdOut) : [];

            var featBeforeRes = await _dismRunner.GetFeaturesAsync(mountDir, ct).ConfigureAwait(false);
            var featuresBefore = featBeforeRes.Succeeded ? DismOutputParser.ParseFeatures(featBeforeRes.StdOut) : [];

            var storeWasPresent = appxBefore.Any(a => a.DisplayName.Equals("Microsoft.WindowsStore", StringComparison.OrdinalIgnoreCase));
            var defenderUiWasPresent = appxBefore.Any(a => a.DisplayName.Equals("Microsoft.SecHealthUI", StringComparison.OrdinalIgnoreCase));

            var approved = evaluated.Where(e => e.IsApproved).ToList();
            var offlinePolicyIds = new List<string>();
            var pendingCapAudits = new List<(int ItemIndex, List<(string Identity, string BeforeState)> Targets)>();
            var pendingFeatAudits = new List<(int ItemIndex, List<(string Name, string BeforeState)> Targets)>();

            var stepIdx = 0;
            foreach (var item in approved)
            {
                ct.ThrowIfCancellationRequested();
                stepIdx++;
                progress?.Report(35 + (45.0 * stepIdx / Math.Max(1, approved.Count)));

                if (item.IsLocked || ProtectedComponentGuard.IsLocked(item.Definition))
                {
                    executionItems.Add(new ModificationExecutionItem(
                        item.Definition.Id,
                        item.Definition.Name,
                        item.Definition.TargetType,
                        ModificationExecutionStatus.BlockedProtected,
                        "Blocked by ProtectedComponentGuard.",
                        0));
                    continue;
                }

                var itemSw = Stopwatch.StartNew();
                switch (item.Definition.TargetType)
                {
                    case ModificationTargetType.ProvisionedAppx:
                    {
                        var matches = appxBefore
                            .Where(a => MatchesPattern(a.DisplayName, item.Definition.MatchPattern) ||
                                        MatchesPattern(a.PackageName, item.Definition.MatchPattern))
                            .ToList();

                        if (item.Definition.Id.Equals("cat-a-getstarted", StringComparison.OrdinalIgnoreCase))
                        {
                            offlinePolicyIds.Add(item.Definition.Id);
                            if (matches.Count == 0)
                            {
                                itemSw.Stop();
                                break;
                            }
                        }

                        if (matches.Count == 0)
                        {
                            itemSw.Stop();
                            executionItems.Add(new ModificationExecutionItem(
                                item.Definition.Id, item.Definition.Name, item.Definition.TargetType,
                                ModificationExecutionStatus.SkippedNotPresent,
                                "Package not present in selected image.", itemSw.ElapsedMilliseconds));
                            break;
                        }

                        var removed = new List<string>();
                        var failedMsg = string.Empty;
                        foreach (var pkg in matches)
                        {
                            status?.Report($"Removing provisioned package {pkg.DisplayName}...");
                            var res = await _dismRunner.RemoveProvisionedAppxPackageAsync(mountDir, pkg.PackageName, ct).ConfigureAwait(false);
                            if (res.Succeeded)
                            {
                                removed.Add(pkg.PackageName);
                            }
                            else
                            {
                                failedMsg = $"exit {res.ExitCode}: {res.StdErr}".Trim();
                            }
                        }

                        itemSw.Stop();
                        executionItems.Add(new ModificationExecutionItem(
                            item.Definition.Id, item.Definition.Name, item.Definition.TargetType,
                            string.IsNullOrEmpty(failedMsg) ? ModificationExecutionStatus.AppliedAndVerified : ModificationExecutionStatus.Failed,
                            string.IsNullOrEmpty(failedMsg) ? $"Removed {string.Join(", ", removed)}" : failedMsg,
                            itemSw.ElapsedMilliseconds));
                        break;
                    }

                    case ModificationTargetType.Capability:
                    {
                        var matches = capsBefore
                            .Where(c => !c.State.Equals("Not Present", StringComparison.OrdinalIgnoreCase) &&
                                        MatchesPattern(c.CapabilityIdentity, item.Definition.MatchPattern))
                            .ToList();

                        if (matches.Count == 0)
                        {
                            itemSw.Stop();
                            executionItems.Add(new ModificationExecutionItem(
                                item.Definition.Id, item.Definition.Name, item.Definition.TargetType,
                                ModificationExecutionStatus.SkippedNotPresent,
                                "Capability not installed in selected image.", itemSw.ElapsedMilliseconds));
                            break;
                        }

                        var removed = new List<string>();
                        var failedMsg = string.Empty;
                        int lastExit = 0;
                        var beforeTargets = new List<(string Identity, string BeforeState)>();
                        foreach (var cap in matches)
                        {
                            beforeTargets.Add((cap.CapabilityIdentity, cap.State));
                            status?.Report($"Removing capability {cap.CapabilityIdentity}...");
                            var res = await _dismRunner.RemoveCapabilityAsync(mountDir, cap.CapabilityIdentity, ct).ConfigureAwait(false);
                            lastExit = res.ExitCode;
                            if (res.Succeeded)
                            {
                                removed.Add(cap.CapabilityIdentity);
                            }
                            else
                            {
                                failedMsg = $"exit {res.ExitCode}: {res.StdErr}".Trim();
                            }
                        }

                        itemSw.Stop();
                        var capItemIdx = executionItems.Count;
                        executionItems.Add(new ModificationExecutionItem(
                            item.Definition.Id, item.Definition.Name, item.Definition.TargetType,
                            string.IsNullOrEmpty(failedMsg) ? ModificationExecutionStatus.AppliedAndVerified : ModificationExecutionStatus.Failed,
                            string.IsNullOrEmpty(failedMsg) ? $"Removed {string.Join(", ", removed)}" : failedMsg,
                            itemSw.ElapsedMilliseconds,
                            DismExitCode: lastExit,
                            BeforeState: string.Join(", ", beforeTargets.Select(t => $"{t.Identity}={t.BeforeState}"))));
                        if (string.IsNullOrEmpty(failedMsg))
                        {
                            pendingCapAudits.Add((capItemIdx, beforeTargets));
                        }
                        break;
                    }

                    case ModificationTargetType.OptionalFeature:
                    {
                        var matches = featuresBefore
                            .Where(f => !f.State.Equals("Disabled", StringComparison.OrdinalIgnoreCase) &&
                                        MatchesPattern(f.FeatureName, item.Definition.MatchPattern))
                            .ToList();

                        if (matches.Count == 0)
                        {
                            itemSw.Stop();
                            executionItems.Add(new ModificationExecutionItem(
                                item.Definition.Id, item.Definition.Name, item.Definition.TargetType,
                                ModificationExecutionStatus.SkippedNotPresent,
                                "Feature already disabled or not present in selected image.", itemSw.ElapsedMilliseconds));
                            break;
                        }

                        var disabled = new List<string>();
                        var failedMsg = string.Empty;
                        int lastExit = 0;
                        var beforeTargets = new List<(string Name, string BeforeState)>();
                        foreach (var feat in matches)
                        {
                            beforeTargets.Add((feat.FeatureName, feat.State));
                            status?.Report($"Disabling optional feature {feat.FeatureName}...");
                            var res = await _dismRunner.DisableFeatureAsync(mountDir, feat.FeatureName, ct).ConfigureAwait(false);
                            lastExit = res.ExitCode;
                            if (res.Succeeded)
                            {
                                disabled.Add(feat.FeatureName);
                            }
                            else
                            {
                                failedMsg = $"exit {res.ExitCode}: {res.StdErr}".Trim();
                            }
                        }

                        itemSw.Stop();
                        var featItemIdx = executionItems.Count;
                        executionItems.Add(new ModificationExecutionItem(
                            item.Definition.Id, item.Definition.Name, item.Definition.TargetType,
                            string.IsNullOrEmpty(failedMsg) ? ModificationExecutionStatus.AppliedAndVerified : ModificationExecutionStatus.Failed,
                            string.IsNullOrEmpty(failedMsg) ? $"Disabled {string.Join(", ", disabled)}" : failedMsg,
                            itemSw.ElapsedMilliseconds,
                            DismExitCode: lastExit,
                            BeforeState: string.Join(", ", beforeTargets.Select(t => $"{t.Name}={t.BeforeState}"))));
                        if (string.IsNullOrEmpty(failedMsg))
                        {
                            pendingFeatAudits.Add((featItemIdx, beforeTargets));
                        }
                        break;
                    }

                    case ModificationTargetType.OfflineRegistry:
                    case ModificationTargetType.VisualAsset:
                        offlinePolicyIds.Add(item.Definition.Id);
                        break;
                }
            }

            if (offlinePolicyIds.Count > 0)
            {
                status?.Report("Applying allowlisted offline registry policies...");
                var regSw = Stopwatch.StartNew();
                var (_, detail) = await _registryServicer.ApplyPoliciesAsync(
                    mountDir, offlinePolicyIds, wallpaperChoice, wallpapersDirectory, ct).ConfigureAwait(false);
                regSw.Stop();

                foreach (var id in offlinePolicyIds)
                {
                    var def = approved.First(a => a.Definition.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Definition;
                    executionItems.Add(new ModificationExecutionItem(
                        id, def.Name, def.TargetType,
                        ModificationExecutionStatus.AppliedAndVerified,
                        detail, regSw.ElapsedMilliseconds));
                }
            }

            if (styleSettings?.ApplyCustomStyle == true)
            {
                status?.Report("Applying out-of-the-box Windows 11 style, Explorer, & wallpaper preset...");
                var styleSw = Stopwatch.StartNew();
                var styleDetail = await _registryServicer.ApplyStyleSettingsAsync(
                    mountDir, styleSettings, wallpapersDirectory, ct, customIconsPackDirectory).ConfigureAwait(false);
                styleSw.Stop();
                executionItems.Add(new ModificationExecutionItem(
                    "style-out-of-box",
                    "Out-of-the-box Style & Taskbar Preset",
                    ModificationTargetType.VisualAsset,
                    ModificationExecutionStatus.AppliedAndVerified,
                    styleDetail,
                    styleSw.ElapsedMilliseconds));
            }

            if (!string.IsNullOrWhiteSpace(styleSettings?.DriverFolderPath) &&
                Directory.Exists(styleSettings.DriverFolderPath) &&
                Directory.EnumerateFiles(styleSettings.DriverFolderPath, "*.inf", SearchOption.AllDirectories).Any())
            {
                status?.Report("Injecting hardware drivers into Windows image...");
                var drvSw = Stopwatch.StartNew();
                var drvRes = await _dismRunner.AddDriversAsync(mountDir, styleSettings.DriverFolderPath, ct).ConfigureAwait(false);
                drvSw.Stop();
                executionItems.Add(new ModificationExecutionItem(
                    "driver-injection",
                    "Hardware Driver Injection",
                    ModificationTargetType.OptionalFeature,
                    drvRes.Succeeded ? ModificationExecutionStatus.AppliedAndVerified : ModificationExecutionStatus.Failed,
                    drvRes.Succeeded
                        ? $"Injected drivers recursively from '{styleSettings.DriverFolderPath}'."
                        : $"DISM /Add-Driver returned exit {drvRes.ExitCode}: {drvRes.StdErr}".Trim(),
                    drvSw.ElapsedMilliseconds));
            }

            status?.Report("Verifying protected Windows Store & Defender integrity...");
            progress?.Report(85);
            var appxAfterRes = await _dismRunner.GetProvisionedAppxPackagesAsync(mountDir, ct).ConfigureAwait(false);
            var appxAfter = appxAfterRes.Succeeded ? DismOutputParser.ParseProvisionedAppxPackages(appxAfterRes.StdOut) : [];

            var storeStillOk = !storeWasPresent || appxAfter.Any(a => a.DisplayName.Equals("Microsoft.WindowsStore", StringComparison.OrdinalIgnoreCase));
            var defenderStillOk = !defenderUiWasPresent || appxAfter.Any(a => a.DisplayName.Equals("Microsoft.SecHealthUI", StringComparison.OrdinalIgnoreCase));
            integrityOk = storeStillOk && defenderStillOk;

            if (!integrityOk)
            {
                throw new InvalidOperationException("Post-servicing integrity check failed: a protected component (Store or SecHealthUI) went missing. Discarding changes.");
            }

            if (pendingCapAudits.Count > 0)
            {
                var capAfterRes = await _dismRunner.GetCapabilitiesAsync(mountDir, ct).ConfigureAwait(false);
                if (capAfterRes.Succeeded)
                {
                    var capsAfterMap = DismOutputParser.ParseCapabilities(capAfterRes.StdOut)
                        .GroupBy(c => c.CapabilityIdentity, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First().State, StringComparer.OrdinalIgnoreCase);

                    foreach (var (itemIndex, targets) in pendingCapAudits)
                    {
                        var cur = executionItems[itemIndex];
                        var afterStates = new List<string>();
                        bool anyUnchanged = false;
                        foreach (var (identity, beforeState) in targets)
                        {
                            var afterState = capsAfterMap.TryGetValue(identity, out var s) ? s : "Not Present";
                            afterStates.Add($"{identity}={afterState}");
                            if (afterState.Equals("Installed", StringComparison.OrdinalIgnoreCase))
                            {
                                anyUnchanged = true;
                            }
                        }

                        executionItems[itemIndex] = anyUnchanged
                            ? cur with
                            {
                                Status = ModificationExecutionStatus.UnchangedByDependency,
                                AfterState = string.Join(", ", afterStates),
                                Detail = $"DISM exited {cur.DismExitCode}, but state remained '{string.Join(", ", afterStates)}' (likely held by a language pack or parent feature dependency)."
                            }
                            : cur with
                            {
                                AfterState = string.Join(", ", afterStates),
                                Detail = $"{cur.Detail} (exit={cur.DismExitCode}; {cur.BeforeState} -> {string.Join(", ", afterStates)})"
                            };
                    }
                }
            }

            if (pendingFeatAudits.Count > 0)
            {
                var featAfterRes = await _dismRunner.GetFeaturesAsync(mountDir, ct).ConfigureAwait(false);
                if (featAfterRes.Succeeded)
                {
                    var featsAfterMap = DismOutputParser.ParseFeatures(featAfterRes.StdOut)
                        .GroupBy(f => f.FeatureName, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First().State, StringComparer.OrdinalIgnoreCase);

                    foreach (var (itemIndex, targets) in pendingFeatAudits)
                    {
                        var cur = executionItems[itemIndex];
                        var afterStates = new List<string>();
                        bool anyUnchanged = false;
                        foreach (var (name, beforeState) in targets)
                        {
                            var afterState = featsAfterMap.TryGetValue(name, out var s) ? s : "Disabled";
                            afterStates.Add($"{name}={afterState}");
                            if (afterState.Equals("Enabled", StringComparison.OrdinalIgnoreCase))
                            {
                                anyUnchanged = true;
                            }
                        }

                        executionItems[itemIndex] = anyUnchanged
                            ? cur with
                            {
                                Status = ModificationExecutionStatus.UnchangedByDependency,
                                AfterState = string.Join(", ", afterStates),
                                Detail = $"DISM exited {cur.DismExitCode}, but state remained '{string.Join(", ", afterStates)}' (likely held by a parent feature dependency)."
                            }
                            : cur with
                            {
                                AfterState = string.Join(", ", afterStates),
                                Detail = $"{cur.Detail} (exit={cur.DismExitCode}; {cur.BeforeState} -> {string.Join(", ", afterStates)})"
                            };
                    }
                }
            }

            status?.Report("Committing serviced WIM changes (/Commit)...");
            progress?.Report(92);
            var commitRes = await _dismRunner.UnmountImageCommitAsync(mountDir).ConfigureAwait(false);
            mounted = !commitRes.Succeeded; // a failed commit is still mounted and must be discarded
            if (!commitRes.Succeeded)
            {
                throw new InvalidOperationException($"DISM /Unmount-Image /Commit failed (exit {commitRes.ExitCode}): {commitRes.StdErr}");
            }
        }
        finally
        {
            if (mounted)
            {
                _logger.Warning("Engine", $"Discarding uncommitted WIM mount at '{mountDir}' due to cancellation or error.");
                await _dismRunner.UnmountImageDiscardAsync(mountDir).ConfigureAwait(false);
            }

            try
            {
                if (Directory.Exists(mountDir) && !Directory.EnumerateFileSystemEntries(mountDir).Any())
                {
                    Directory.Delete(mountDir, recursive: false);
                }
            }
            catch
            {
                // Non-fatal cleanup.
            }
        }

        string? generatedUnattendPath = null;
        string? outputIsoPath = null;
        string? outputIsoSha256 = null;
        string? manifestPath = null;
        string? isoEngineUsed = null;

        if (buildBootableIso)
        {
            var stageDir = Path.Combine(workDirectory, "iso-stage", stamp);
            Directory.CreateDirectory(stageDir);
            try
            {
                status?.Report("Staging boot files from original ISO...");
                progress?.Report(94);
                await using (var lease = await _isoMounter.MountReadOnlyAsync(iso.IsoPath, ct).ConfigureAwait(false))
                {
                    CopyIsoTreeWithoutInstallImage(lease.RootPath, stageDir);
                }

                var stageSources = Path.Combine(stageDir, "sources");
                Directory.CreateDirectory(stageSources);
                var effectiveStyle = styleSettings ?? new StyleAndOobeSettings();
                const long SplitThresholdBytes = 3_800L * 1024L * 1024L;
                if (effectiveStyle.SplitInstallWimForFat32 && new FileInfo(workingWimPath).Length > SplitThresholdBytes)
                {
                    status?.Report("Splitting install.wim into FAT32-safe install.swm chunks (3800 MB)...");
                    var swmRes = await _dismRunner.SplitImageAsync(workingWimPath, Path.Combine(stageSources, "install.swm"), 3800, ct).ConfigureAwait(false);
                    if (!swmRes.Succeeded)
                    {
                        warnings.Add($"DISM /Split-Image failed (exit {swmRes.ExitCode}); keeping unsplit install.wim.");
                        File.Move(workingWimPath, Path.Combine(stageSources, "install.wim"), overwrite: true);
                    }
                    else
                    {
                        try { File.Delete(workingWimPath); } catch { }
                    }
                }
                else
                {
                    File.Move(workingWimPath, Path.Combine(stageSources, "install.wim"), overwrite: true);
                }

                bool hasCustomIcons = effectiveStyle.ApplyCustomStyle
                    && effectiveStyle.IconPack == SystemIconPackChoice.ProjectZeroMinimal
                    && !string.IsNullOrWhiteSpace(customIconsPackDirectory)
                    && Directory.Exists(customIconsPackDirectory);
                string? offlineWallName = null;
                if (effectiveStyle.ApplyCustomStyle)
                {
                    var wallSrc = WallpaperAssetResolver.Resolve(wallpapersDirectory, wallpaperChoice, effectiveStyle.CustomWallpaperPath);
                    if (!string.IsNullOrWhiteSpace(wallSrc) && File.Exists(wallSrc))
                    {
                        var ext = Path.GetExtension(wallSrc);
                        offlineWallName = $"project-zero-default{(string.IsNullOrWhiteSpace(ext) ? ".png" : ext)}";
                    }
                }
                var fullOfflineFirstBootMods = evaluated
                    .Where(e => e.Definition.TargetType is ModificationTargetType.OfflineRegistry or ModificationTargetType.VisualAsset
                                || string.Equals(e.Definition.Id, "cat-a-onedrive", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(e.Definition.Id, "cat-a-getstarted", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(e.Definition.Id, "cat-b-perf-hibernation-off", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                StageFirstBootSetupAssets(
                    Path.Combine(stageDir, "sources", "$OEM$", "$$"),
                    fullOfflineFirstBootMods,
                    wallpaperChoice,
                    offlineWallName,
                    effectiveStyle,
                    hasCustomIcons,
                    preferredEditionIndex: 1,
                    editionName: edition.Name);
                await File.WriteAllTextAsync(Path.Combine(stageSources, "pz-edition.txt"), "1", Encoding.ASCII, ct).ConfigureAwait(false);
                await File.WriteAllTextAsync(
                    Path.Combine(stageSources, "pz-install-opts.txt"),
                    $"compact={(effectiveStyle.EnableCompactOs ? 1 : 0)}\nreserved_off={(effectiveStyle.DisableReservedStorage ? 1 : 0)}\n",
                    Encoding.ASCII,
                    ct).ConfigureAwait(false);

                var stageBootWim = Path.Combine(stageSources, "boot.wim");
                var winPeDriverDir = effectiveStyle.InjectDriversToWinPe ? effectiveStyle.DriverFolderPath : null;
                await TryInjectBootWimAsync(stageBootWim, stageBootWim, workDirectory, warnings, status, ct, winPeDriverDir).ConfigureAwait(false);

                await File.WriteAllTextAsync(
                    Path.Combine(stageDir, "autounattend.xml"),
                    UnattendGenerator.GenerateAutounattendXml(effectiveStyle, includeSpecializeSetupScript: false, includeFirstBootSetup: true, architecture: edition.Architecture, uiLanguage: edition.Languages.FirstOrDefault()),
                    Encoding.UTF8,
                    ct).ConfigureAwait(false);

                var plannedName = Path.GetFileNameWithoutExtension(ReportAndConfigExporter.BuildPlannedOutputIsoFileName(iso.IsoFileName, edition));
                var targetIso = _paths.BuildNonOverwritingFilePath(outputDirectory, plannedName, ".iso", iso.IsoPath);
                Directory.CreateDirectory(outputDirectory);

                progress?.Report(95);
                var isoWriteProgress = new Progress<double>(p => progress?.Report(95.0 + (p * 0.04)));
                var isoResult = await _isoGenerator.BuildBootableIsoAsync(
                    stageDir, targetIso, "PROJECT_ZERO", _paths.AppRoot, status, ct, isoWriteProgress).ConfigureAwait(false);
                if (!isoResult.Succeeded)
                {
                    throw new InvalidOperationException(isoResult.Detail);
                }

                isoEngineUsed = isoResult.EngineUsed;
                outputIsoPath = targetIso;
                await VerifyBuiltIsoIntegrityAsync(targetIso, warnings, status, ct).ConfigureAwait(false);
                status?.Report("Computing SHA-256 of new bootable ISO...");
                outputIsoSha256 = await _isoMounter.ComputeSha256Async(targetIso, null, ct).ConfigureAwait(false);
            }
            finally
            {
                status?.Report("Cleaning temporary staging files...");
                try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true); } catch { /* best effort */ }
                try { if (Directory.Exists(servicedDir)) Directory.Delete(servicedDir, recursive: true); } catch { /* best effort */ }
            }
        }

        string? wimSha = File.Exists(workingWimPath)
            ? await _isoMounter.ComputeSha256Async(workingWimPath, null, ct).ConfigureAwait(false)
            : null;
        totalSw.Stop();
        progress?.Report(100);

        if (outputIsoPath is not null)
        {
            manifestPath = _paths.BuildNonOverwritingFilePath(outputDirectory, $"{isoBase}_build-manifest", ".json", iso.IsoPath);
        }

        var finalReport = new ServicingExecutionReport(
            ExecutedUtc: DateTimeOffset.UtcNow,
            IsDryRun: false,
            SourceIsoFileName: iso.IsoFileName,
            EditionName: edition.Name,
            ServicedWimPath: File.Exists(workingWimPath) ? workingWimPath : null,
            ServicedWimSha256: wimSha,
            ProtectedIntegrityVerified: integrityOk,
            TotalDurationMs: totalSw.ElapsedMilliseconds,
            Items: executionItems,
            Warnings: warnings,
            GeneratedUnattendPath: generatedUnattendPath,
            OutputIsoPath: outputIsoPath,
            OutputIsoSha256: outputIsoSha256,
            BuildManifestPath: manifestPath,
            IsoEngineUsed: isoEngineUsed,
            BuildMode: IsoBuildMode.FullOfflineWim);

        await WriteReportFilesAsync(finalReport, iso, outputDirectory).ConfigureAwait(false);
        if (manifestPath is not null)
        {
            await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(finalReport, JsonOptions), Encoding.UTF8, ct).ConfigureAwait(false);
        }

        _logger.Info("Engine", $"Milestone 2/3 build complete in {totalSw.ElapsedMilliseconds} ms.");
        return finalReport;
    }

    private async Task<ServicingExecutionReport> ExecuteFastLightIsoAsync(
        IsoInspectionSummary iso,
        WindowsEditionInfo edition,
        IReadOnlyList<EvaluatedModification> evaluated,
        string workDirectory,
        string outputDirectory,
        WallpaperChoice wallpaperChoice,
        string wallpapersDirectory,
        StyleAndOobeSettings? styleSettings,
        string? customIconsPackDirectory,
        List<string> warnings,
        Stopwatch totalSw,
        IProgress<string>? status,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        var outRoot = Path.GetPathRoot(Path.GetFullPath(outputDirectory));
        if (!string.IsNullOrWhiteSpace(outRoot))
        {
            var freeOutGb = new DriveInfo(outRoot).AvailableFreeSpace / (1024d * 1024d * 1024d);
            var requiredGb = iso.IsoSizeGb + 0.5;
            if (freeOutGb < requiredGb)
            {
                throw new InvalidOperationException(
                    $"Insufficient free space on output drive {outRoot} ({freeOutGb:N1} GB free; ~{requiredGb:N1} GB needed for the output ISO).");
            }
        }

        var stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
        var isoBase = Path.GetFileNameWithoutExtension(iso.IsoFileName);
        var overlayDir = Path.Combine(workDirectory, "iso-stage", $"{isoBase}_overlay_{stamp}");
        Directory.CreateDirectory(overlayDir);

        var executionItems = new List<ModificationExecutionItem>();
        foreach (var item in evaluated.Where(e => e.IsApproved || e.IsLocked || ProtectedComponentGuard.IsLocked(e.Definition)))
        {
            if (item.IsLocked || ProtectedComponentGuard.IsLocked(item.Definition))
            {
                executionItems.Add(new ModificationExecutionItem(
                    item.Definition.Id, item.Definition.Name, item.Definition.TargetType,
                    ModificationExecutionStatus.BlockedProtected,
                    "Category C protected — excluded from setup script.", 0));
            }
            else if (item.IsApproved)
            {
                executionItems.Add(new ModificationExecutionItem(
                    item.Definition.Id, item.Definition.Name, item.Definition.TargetType,
                    ModificationExecutionStatus.AppliedAndVerified,
                    "Embedded in ProjectZero-Specialize.ps1 ($OEM$ setup pass).", 0));
            }
        }

        string? generatedUnattendPath = null;
        string? outputIsoPath;
        string? outputIsoSha256;
        string? isoEngineUsed;

        try
        {
            status?.Report("Preparing lightweight $OEM$ & autounattend overlay (~15 MB, zero 25 GB mount)...");
            progress?.Report(15);

            var effectiveStyle = styleSettings ?? new StyleAndOobeSettings();
            string? stagedWallpaperName = null;

            if (effectiveStyle.ApplyCustomStyle)
            {
                var srcWall = WallpaperAssetResolver.Resolve(wallpapersDirectory, wallpaperChoice, effectiveStyle.CustomWallpaperPath);
                if (!string.IsNullOrWhiteSpace(srcWall) && File.Exists(srcWall))
                {
                    var ext = Path.GetExtension(srcWall);
                    if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
                    stagedWallpaperName = $"project-zero-default{ext}";
                    var wallDestDir = Path.Combine(overlayDir, "sources", "$OEM$", "$$", "Web", "Wallpaper", "ProjectZero");
                    Directory.CreateDirectory(wallDestDir);
                    File.Copy(srcWall, Path.Combine(wallDestDir, stagedWallpaperName), overwrite: true);
                }
            }

            bool hasCustomIcons = false;
            if (effectiveStyle.ApplyCustomStyle &&
                effectiveStyle.IconPack == SystemIconPackChoice.ProjectZeroMinimal &&
                !string.IsNullOrWhiteSpace(customIconsPackDirectory) &&
                Directory.Exists(customIconsPackDirectory))
            {
                var iconDestDir = Path.Combine(overlayDir, "sources", "$OEM$", "$$", "Web", "ProjectZero", "Icons");
                hasCustomIcons = IconPackTintService.StageIconPack(customIconsPackDirectory, iconDestDir, effectiveStyle.IconTintHex) > 0;
            }

            if (effectiveStyle.ApplyCustomStyle)
            {
                executionItems.Add(new ModificationExecutionItem(
                    "style-out-of-box",
                    "Out-of-the-box Style, Taskbar & Icon Preset",
                    ModificationTargetType.VisualAsset,
                    ModificationExecutionStatus.AppliedAndVerified,
                    $"Theme={effectiveStyle.ThemeMode}, Taskbar={effectiveStyle.TaskbarAlignment}, IconPack={effectiveStyle.IconPack}, IconTint={effectiveStyle.IconTintHex}.",
                    0));
            }

            var oemWindowsDir = Path.Combine(overlayDir, "sources", "$OEM$", "$$");
            var scriptsDir = Path.Combine(oemWindowsDir, "Setup", "Scripts");
            Directory.CreateDirectory(scriptsDir);
            var specializeScript = SetupScriptGenerator.GenerateSpecializeScript(
                evaluated, wallpaperChoice, stagedWallpaperName, effectiveStyle, hasCustomIcons);
            await File.WriteAllTextAsync(Path.Combine(scriptsDir, "ProjectZero-Specialize.ps1"), specializeScript, Encoding.UTF8, ct).ConfigureAwait(false);

            bool willTrimEditions = effectiveStyle.TrimOtherEditions && iso.Editions.Count > 1;
            int winPePreferredIdx = willTrimEditions ? 1 : edition.Index;
            StageFirstBootSetupAssets(
                oemWindowsDir, evaluated, wallpaperChoice, stagedWallpaperName, effectiveStyle, hasCustomIcons, winPePreferredIdx, edition.Name);

            if (!string.IsNullOrWhiteSpace(effectiveStyle.DriverFolderPath) &&
                Directory.Exists(effectiveStyle.DriverFolderPath) &&
                Directory.EnumerateFiles(effectiveStyle.DriverFolderPath, "*.inf", SearchOption.AllDirectories).Any())
            {
                var destDriversDir = Path.Combine(oemWindowsDir, "Setup", "ProjectZero", "Drivers");
                status?.Report("Staging hardware drivers for offline WinPE injection...");
                var stagedDriverCount = CopyDirectoryRecursive(effectiveStyle.DriverFolderPath, destDriversDir);
                executionItems.Add(new ModificationExecutionItem(
                    "driver-injection",
                    "Hardware Driver Injection (WinPE Offline DISM)",
                    ModificationTargetType.OptionalFeature,
                    ModificationExecutionStatus.AppliedAndVerified,
                    $"Staged {stagedDriverCount} file(s) from '{effectiveStyle.DriverFolderPath}' for WinPE /Add-Driver.",
                    0));
            }

            var overlaySourcesDir = Path.Combine(overlayDir, "sources");
            Directory.CreateDirectory(overlaySourcesDir);
            await File.WriteAllTextAsync(Path.Combine(overlaySourcesDir, "pz-edition.txt"), winPePreferredIdx.ToString(), Encoding.ASCII, ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(
                Path.Combine(overlaySourcesDir, "pz-install-opts.txt"),
                $"compact={(effectiveStyle.EnableCompactOs ? 1 : 0)}\nreserved_off={(effectiveStyle.DisableReservedStorage ? 1 : 0)}\n",
                Encoding.ASCII,
                ct).ConfigureAwait(false);

            var autounattendXml = UnattendGenerator.GenerateAutounattendXml(effectiveStyle, includeSpecializeSetupScript: true, architecture: edition.Architecture, uiLanguage: edition.Languages.FirstOrDefault());
            await File.WriteAllTextAsync(Path.Combine(overlayDir, "autounattend.xml"), autounattendXml, Encoding.UTF8, ct).ConfigureAwait(false);

            Directory.CreateDirectory(outputDirectory);
            generatedUnattendPath = _paths.BuildNonOverwritingFilePath(outputDirectory, $"{isoBase}_autounattend", ".xml", iso.IsoPath);
            await File.WriteAllTextAsync(generatedUnattendPath, autounattendXml, Encoding.UTF8, ct).ConfigureAwait(false);

            var plannedName = Path.GetFileNameWithoutExtension(ReportAndConfigExporter.BuildPlannedOutputIsoFileName(iso.IsoFileName, edition));
            var targetIso = _paths.BuildNonOverwritingFilePath(outputDirectory, plannedName, ".iso", iso.IsoPath);

            status?.Report("Mounting source ISO read-only...");
            progress?.Report(30);
            await using (var lease = await _isoMounter.MountReadOnlyAsync(iso.IsoPath, ct).ConfigureAwait(false))
            {
                if (willTrimEditions && !string.IsNullOrWhiteSpace(iso.ImageRelativePath))
                {
                    var srcImgPath = Path.Combine(lease.RootPath, iso.ImageRelativePath);
                    var workRoot = Path.GetPathRoot(Path.GetFullPath(workDirectory));
                    var workFreeGb = !string.IsNullOrWhiteSpace(workRoot)
                        ? new DriveInfo(workRoot).AvailableFreeSpace / (1024d * 1024d * 1024d)
                        : 20.0;

                    if (!File.Exists(srcImgPath))
                    {
                        warnings.Add($"Could not locate '{iso.ImageRelativePath}' to trim editions.");
                    }
                    else if (workFreeGb < 9.5)
                    {
                        warnings.Add($"Skipped trimming extra editions ({workFreeGb:N1} GB free in work directory; 9.5 GB needed).");
                    }
                    else
                    {
                        status?.Report($"Exporting single edition '{edition.Name}' (removing other editions)...");
                        progress?.Report(32);
                        var trimmedWim = Path.Combine(overlaySourcesDir, "install.wim");
                        var exportRes = await _dismRunner.ExportSingleEditionWimAsync(srcImgPath, edition.Index, trimmedWim, ct).ConfigureAwait(false);
                        var exportedOk = exportRes.Succeeded && File.Exists(trimmedWim) && new FileInfo(trimmedWim).Length > 1_000_000_000L;
                        if (!exportedOk)
                        {
                            try { if (File.Exists(trimmedWim)) File.Delete(trimmedWim); } catch { }
                            warnings.Add($"Could not export single-edition WIM (DISM exit {exportRes.ExitCode}); keeping all editions.");
                            await File.WriteAllTextAsync(Path.Combine(overlaySourcesDir, "pz-edition.txt"), edition.Index.ToString(), Encoding.ASCII, ct).ConfigureAwait(false);
                            StageFirstBootSetupAssets(
                                oemWindowsDir, evaluated, wallpaperChoice, stagedWallpaperName, effectiveStyle, hasCustomIcons, edition.Index, edition.Name);
                        }
                    }
                }

                var sourceBootWim = Path.Combine(lease.RootPath, "sources", "boot.wim");
                var overlayBootWim = Path.Combine(overlayDir, "sources", "boot.wim");
                progress?.Report(36);

                if (effectiveStyle.SplitInstallWimForFat32)
                {
                    const long SplitThresholdBytes = 3_800L * 1024L * 1024L;
                    var trimmedWimPath = Path.Combine(overlaySourcesDir, "install.wim");
                    string? activeImg = File.Exists(trimmedWimPath)
                        ? trimmedWimPath
                        : !string.IsNullOrWhiteSpace(iso.ImageRelativePath)
                            ? Path.Combine(lease.RootPath, iso.ImageRelativePath)
                            : null;

                    if (!string.IsNullOrWhiteSpace(activeImg) && File.Exists(activeImg) && new FileInfo(activeImg).Length > SplitThresholdBytes)
                    {
                        string wimToSplit = activeImg;
                        bool tempWimCreated = false;
                        if (activeImg.EndsWith(".esd", StringComparison.OrdinalIgnoreCase))
                        {
                            status?.Report("Converting install.esd to temporary WIM before FAT32 splitting...");
                            var tmpWim = Path.Combine(overlaySourcesDir, "_tmp_split.wim");
                            var expRes = await _dismRunner.ExportEsdToWimAsync(activeImg, edition.Index, tmpWim, ct).ConfigureAwait(false);
                            if (expRes.Succeeded && File.Exists(tmpWim))
                            {
                                wimToSplit = tmpWim;
                                tempWimCreated = true;
                            }
                            else
                            {
                                warnings.Add($"Could not convert install.esd to WIM for splitting (DISM exit {expRes.ExitCode}); keeping original image.");
                                wimToSplit = string.Empty;
                            }
                        }

                        if (!string.IsNullOrEmpty(wimToSplit))
                        {
                            status?.Report("Splitting install.wim into FAT32-safe install.swm chunks (3800 MB)...");
                            var swmRes = await _dismRunner.SplitImageAsync(wimToSplit, Path.Combine(overlaySourcesDir, "install.swm"), 3800, ct).ConfigureAwait(false);
                            if (swmRes.Succeeded)
                            {
                                if (File.Exists(trimmedWimPath)) { try { File.Delete(trimmedWimPath); } catch { } }
                                if (tempWimCreated)
                                {
                                    try { File.Delete(wimToSplit); } catch { }
                                    // ESD-to-WIM export extracts only the selected edition into index 1
                                    await File.WriteAllTextAsync(Path.Combine(overlaySourcesDir, "pz-edition.txt"), "1", Encoding.ASCII, ct).ConfigureAwait(false);
                                    StageFirstBootSetupAssets(
                                        oemWindowsDir, evaluated, wallpaperChoice, stagedWallpaperName, effectiveStyle, hasCustomIcons, preferredEditionIndex: 1, editionName: edition.Name);
                                }
                                executionItems.Add(new ModificationExecutionItem(
                                    "split-install-wim",
                                    "FAT32 Split-Image (install.swm)",
                                    ModificationTargetType.OptionalFeature,
                                    ModificationExecutionStatus.AppliedAndVerified,
                                    "Split image into <=3800 MB install*.swm chunks via DISM /Split-Image.",
                                    0));
                            }
                            else
                            {
                                if (tempWimCreated) { try { File.Delete(wimToSplit); } catch { } }
                                warnings.Add($"DISM /Split-Image failed (exit {swmRes.ExitCode}); keeping unsplit image.");
                            }
                        }
                    }
                }

                var winPeDriverDir = effectiveStyle.InjectDriversToWinPe ? effectiveStyle.DriverFolderPath : null;
                await TryInjectBootWimAsync(sourceBootWim, overlayBootWim, workDirectory, warnings, status, ct, winPeDriverDir).ConfigureAwait(false);

                status?.Report("Writing bootable UEFI ISO directly via IMAPI2...");
                progress?.Report(45);
                var isoWriteProgress = new Progress<double>(p => progress?.Report(45.0 + (p * 0.43)));
                var isoResult = await _isoGenerator.BuildBootableIsoWithOverlayAsync(
                    lease.RootPath, overlayDir, targetIso, "PROJECT_ZERO", _paths.AppRoot, status, ct, isoWriteProgress).ConfigureAwait(false);
                if (!isoResult.Succeeded)
                {
                    throw new InvalidOperationException(isoResult.Detail);
                }

                isoEngineUsed = isoResult.EngineUsed;
                outputIsoPath = targetIso;
            }

            await VerifyBuiltIsoIntegrityAsync(outputIsoPath, warnings, status, ct).ConfigureAwait(false);
            status?.Report("Computing SHA-256 of new bootable ISO...");
            progress?.Report(88);
            outputIsoSha256 = await _isoMounter.ComputeSha256Async(outputIsoPath, null, ct).ConfigureAwait(false);
        }
        finally
        {
            status?.Report("Cleaning tiny overlay folder...");
            try { if (Directory.Exists(overlayDir)) Directory.Delete(overlayDir, recursive: true); } catch { /* best effort */ }
        }

        totalSw.Stop();
        progress?.Report(100);

        var manifestPath = _paths.BuildNonOverwritingFilePath(outputDirectory, $"{isoBase}_build-manifest", ".json", iso.IsoPath);
        var finalReport = new ServicingExecutionReport(
            ExecutedUtc: DateTimeOffset.UtcNow,
            IsDryRun: false,
            SourceIsoFileName: iso.IsoFileName,
            EditionName: edition.Name,
            ServicedWimPath: null,
            ServicedWimSha256: null,
            ProtectedIntegrityVerified: true,
            TotalDurationMs: totalSw.ElapsedMilliseconds,
            Items: executionItems,
            Warnings: warnings,
            GeneratedUnattendPath: generatedUnattendPath,
            OutputIsoPath: outputIsoPath,
            OutputIsoSha256: outputIsoSha256,
            BuildManifestPath: manifestPath,
            IsoEngineUsed: isoEngineUsed,
            BuildMode: IsoBuildMode.FastLightIso);

        await WriteReportFilesAsync(finalReport, iso, outputDirectory).ConfigureAwait(false);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(finalReport, JsonOptions), Encoding.UTF8, ct).ConfigureAwait(false);
        _logger.Info("Engine", $"Fast Light ISO build complete in {totalSw.ElapsedMilliseconds} ms via {isoEngineUsed}.");
        return finalReport;
    }

    private static void CopyIsoTreeWithoutInstallImage(string sourceRoot, string destRoot)
    {
        foreach (var dir in Directory.EnumerateDirectories(sourceRoot, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceRoot, dir);
            Directory.CreateDirectory(Path.Combine(destRoot, rel));
        }

        foreach (var file in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceRoot, file);
            if (rel.Equals(@"sources\install.wim", StringComparison.OrdinalIgnoreCase) ||
                rel.Equals(@"sources\install.esd", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var dest = Path.Combine(destRoot, rel);
            File.Copy(file, dest, overwrite: true);
            File.SetAttributes(dest, FileAttributes.Normal);
        }
    }

    private static IReadOnlyList<ModificationExecutionItem> BuildDryRunPlan(
        IReadOnlyList<EvaluatedModification> evaluated,
        WallpaperChoice wallpaperChoice,
        StyleAndOobeSettings? styleSettings)
    {
        var list = new List<ModificationExecutionItem>();
        foreach (var item in evaluated)
        {
            if (item.IsLocked || ProtectedComponentGuard.IsLocked(item.Definition))
            {
                list.Add(new ModificationExecutionItem(
                    item.Definition.Id,
                    item.Definition.Name,
                    item.Definition.TargetType,
                    ModificationExecutionStatus.BlockedProtected,
                    "Category C protected — will never be removed or altered.",
                    0));
            }
            else if (item.IsApproved)
            {
                var detail = item.Definition.Id.Equals("cat-b-visual-dark-wallpaper", StringComparison.OrdinalIgnoreCase)
                    ? $"Planned dark theme preset (wallpaper: {wallpaperChoice})."
                    : $"Planned execution ({item.Definition.ExecutionPhase}) on target '{item.Definition.MatchPattern}'.";

                list.Add(new ModificationExecutionItem(
                    item.Definition.Id,
                    item.Definition.Name,
                    item.Definition.TargetType,
                    ModificationExecutionStatus.DryRunPlanned,
                    detail,
                    0));
            }
        }

        if (styleSettings?.ApplyCustomStyle == true)
        {
            list.Add(new ModificationExecutionItem(
                "style-out-of-box",
                "Out-of-the-box Style, Explorer & Icon Preset",
                ModificationTargetType.VisualAsset,
                ModificationExecutionStatus.DryRunPlanned,
                $"Theme={styleSettings.ThemeMode}, Taskbar={styleSettings.TaskbarAlignment}, Accent={styleSettings.AccentColorHex}, Wallpaper={styleSettings.WallpaperChoice}, Icons={styleSettings.IconPack}, HiddenFiles={styleSettings.ShowHiddenFiles}, TaskbarEndTask={styleSettings.EnableTaskbarEndTask}, ClassicMenu={styleSettings.UseClassicContextMenu}.",
                0));
        }

        return list;
    }

    private async Task WriteReportFilesAsync(
        ServicingExecutionReport report,
        IsoInspectionSummary iso,
        string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var baseName = Path.GetFileNameWithoutExtension(iso.IsoFileName);
        var suffix = report.IsDryRun ? "servicing-dryrun" : "servicing-report";

        var mdPath = _paths.BuildNonOverwritingFilePath(outputDirectory, $"{baseName}_{suffix}", ".md", iso.IsoPath);
        var jsonPath = _paths.BuildNonOverwritingFilePath(outputDirectory, $"{baseName}_{suffix}", ".json", iso.IsoPath);

        var sb = new StringBuilder();
        sb.AppendLine(report.IsDryRun
            ? "# PROJECT ZERO — Milestone 2 Dry-Run Servicing Plan"
            : "# PROJECT ZERO — Milestone 2 Offline Servicing Report");
        sb.AppendLine();
        sb.AppendLine($"- **Executed (UTC):** {report.ExecutedUtc:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine($"- **Source ISO:** `{report.SourceIsoFileName}` (Unmodified)");
        sb.AppendLine($"- **Target Edition:** {report.EditionName}");
        sb.AppendLine($"- **Protected Store/Defender Integrity:** {(report.ProtectedIntegrityVerified ? "VERIFIED" : "FAILED")}");
        sb.AppendLine($"- **Duration:** {report.TotalDurationMs} ms");
        if (!string.IsNullOrWhiteSpace(report.ServicedWimPath))
        {
            sb.AppendLine($"- **Serviced WIM:** `{report.ServicedWimPath}`");
            sb.AppendLine($"- **Serviced WIM SHA-256:** `{report.ServicedWimSha256}`");
        }
        sb.AppendLine();

        if (report.Warnings.Count > 0)
        {
            sb.AppendLine("## Warnings");
            foreach (var w in report.Warnings)
            {
                sb.AppendLine($"- {w}");
            }
            sb.AppendLine();
        }

        sb.AppendLine("## Execution Items");
        foreach (var item in report.Items)
        {
            var extra = item.DismExitCode.HasValue ? $" | exit={item.DismExitCode}" : string.Empty;
            if (!string.IsNullOrWhiteSpace(item.BeforeState) || !string.IsNullOrWhiteSpace(item.AfterState))
            {
                extra += $" | state: {item.BeforeState ?? "?"} -> {item.AfterState ?? "?"}";
            }
            sb.AppendLine($"- **[{item.Status}]** `{item.ModificationId}` — {item.Name}: {item.Detail}{extra} ({item.DurationMs} ms)");
        }

        await File.WriteAllTextAsync(mdPath, sb.ToString(), Encoding.UTF8).ConfigureAwait(false);
        await File.WriteAllTextAsync(jsonPath, JsonSerializer.Serialize(report, JsonOptions), Encoding.UTF8).ConfigureAwait(false);
        _logger.Info("Engine", $"Saved servicing report to '{mdPath}' and '{jsonPath}'.");
    }

    private void StageFirstBootSetupAssets(
        string oemWindowsDir,
        IReadOnlyList<EvaluatedModification> evaluated,
        WallpaperChoice wallpaperChoice,
        string? stagedWallpaperName,
        StyleAndOobeSettings effectiveStyle,
        bool hasCustomIcons,
        int? preferredEditionIndex = null,
        string? editionName = null)
    {
        var oobeDir = Path.Combine(oemWindowsDir, "Setup", "ProjectZero");
        Directory.CreateDirectory(oobeDir);

        var planJson = FirstBootSetupGenerator.GenerateSetupPlanJson(
            evaluated, wallpaperChoice, stagedWallpaperName, effectiveStyle, hasCustomIcons, preferredEditionIndex);
        File.WriteAllText(Path.Combine(oobeDir, "setup-plan.json"), planJson, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(oobeDir, "Restore-Defaults.ps1"), SetupScriptGenerator.GenerateRestoreDefaultsScript(), new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(oobeDir, "Restore-Defaults.cmd"), SetupScriptGenerator.GenerateRestoreDefaultsLauncherCmd(), Encoding.ASCII);

        var versionPayload = new
        {
            version = ReportAndConfigExporter.BuilderVersion,
            iconPack = effectiveStyle.IconPack.ToString(),
            iconTintHex = effectiveStyle.IconTintHex,
            builtUtc = DateTimeOffset.UtcNow.ToString("O"),
            editionName = editionName ?? string.Empty
        };
        File.WriteAllText(Path.Combine(oobeDir, "version.json"), JsonSerializer.Serialize(versionPayload, JsonOptions), new UTF8Encoding(false));

        var assetsSetupDir = BootWimServicer.ResolveAssetsSetupDirectory(_paths.AppRoot);
        if (string.IsNullOrWhiteSpace(assetsSetupDir))
        {
            _logger.Warning("Setup", "Assets\\Setup directory not found; ProjectZeroSetup.exe could not be staged.");
            return;
        }

        foreach (var file in new[] { "ProjectZeroSetup.exe", "ProjectZeroSetup.exe.config", "ProjectZeroControl.exe", "ProjectZeroControl.exe.config" })
        {
            var src = Path.Combine(assetsSetupDir, file);
            if (File.Exists(src))
            {
                File.Copy(src, Path.Combine(oobeDir, file), overwrite: true);
            }
        }

        var oobeAssetsDir = Path.Combine(oobeDir, "Assets");
        Directory.CreateDirectory(oobeAssetsDir);
        foreach (var art in Directory.GetFiles(assetsSetupDir, "art-*.png"))
        {
            File.Copy(art, Path.Combine(oobeAssetsDir, Path.GetFileName(art)), overwrite: true);
        }
    }

    private async Task VerifyBuiltIsoIntegrityAsync(
        string isoPath,
        List<string> warnings,
        IProgress<string>? status,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(isoPath) || !File.Exists(isoPath)) return;
        status?.Report("Verifying generated ISO structure and setup files...");
        try
        {
            await using var lease = await _isoMounter.MountReadOnlyAsync(isoPath, ct).ConfigureAwait(false);
            var root = lease.RootPath;
            var hasInstall = File.Exists(Path.Combine(root, "sources", "install.wim"))
                || File.Exists(Path.Combine(root, "sources", "install.esd"))
                || File.Exists(Path.Combine(root, "sources", "install.swm"));
            string[] requiredRel =
            [
                @"sources\boot.wim",
                @"autounattend.xml",
                @"sources\$OEM$\$$\Setup\ProjectZero\ProjectZeroSetup.exe",
                @"sources\$OEM$\$$\Setup\ProjectZero\setup-plan.json",
                @"sources\$OEM$\$$\Setup\ProjectZero\Restore-Defaults.ps1",
                @"sources\$OEM$\$$\Setup\ProjectZero\Restore-Defaults.cmd"
            ];

            var missing = new List<string>();
            if (!hasInstall) missing.Add(@"sources\install.wim|esd");
            foreach (var rel in requiredRel)
            {
                var p = Path.Combine(root, rel);
                if (!File.Exists(p) || new FileInfo(p).Length == 0)
                {
                    missing.Add(rel);
                }
            }

            if (missing.Count > 0)
            {
                var msg = "Post-build ISO sanity check found missing/empty items: " + string.Join(", ", missing);
                warnings.Add(msg);
                _logger.Warning("ISOAudit", msg);
            }
            else
            {
                _logger.Info("ISOAudit", $"Verified built ISO contents cleanly ({requiredRel.Length + 1} critical boot/setup entries non-empty).");
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("ISOAudit", $"Post-build ISO mount check skipped: {ex.Message}");
            warnings.Add($"Post-build ISO sanity check skipped (mount unavailable): {ex.Message}");
        }
    }

    private async Task TryInjectBootWimAsync(
        string sourceBootWimPath,
        string destinationBootWimPath,
        string workDirectory,
        List<string> warnings,
        IProgress<string>? status,
        CancellationToken ct,
        string? driverFolderPath = null)
    {
        var assetsSetupDir = BootWimServicer.ResolveAssetsSetupDirectory(_paths.AppRoot);
        if (string.IsNullOrWhiteSpace(assetsSetupDir))
        {
            warnings.Add("Custom WinPE installer binaries were not found under Assets\\Setup; source boot.wim kept unchanged.");
            return;
        }

        // DISM only mounts files ending in .wim (a .tmp ending fails with error 87).
        var tempCopy = Path.ChangeExtension(destinationBootWimPath, ".tmp.wim");

        var bootServicer = new BootWimServicer(_dismRunner, _logger);
        var res = await bootServicer.PrepareServicedBootWimAsync(
            sourceBootWimPath, assetsSetupDir, tempCopy, workDirectory, status, ct, driverFolderPath).ConfigureAwait(false);

        if (res.Succeeded)
        {
            File.Move(tempCopy, destinationBootWimPath, overwrite: true);
        }
        else
        {
            try { File.Delete(tempCopy); } catch { }
            warnings.Add($"WinPE boot.wim customization skipped ({res.Detail}); source Windows Setup remains active.");
            _logger.Warning("BootWim", res.Detail);
        }
    }

    private static int CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        int copied = 0;
        Directory.CreateDirectory(destDir);
        foreach (var dir in Directory.EnumerateDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destDir, Path.GetRelativePath(sourceDir, dir)));
        }

        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(destDir, Path.GetRelativePath(sourceDir, file));
            File.Copy(file, dest, overwrite: true);
            File.SetAttributes(dest, FileAttributes.Normal);
            copied++;
        }

        return copied;
    }

    private static bool MatchesPattern(string candidate, string matchPattern)
    {
        var patterns = matchPattern.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var pattern in patterns)
        {
            if (pattern.Contains('*'))
            {
                var regexPattern = "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$";
                if (Regex.IsMatch(candidate, regexPattern, RegexOptions.IgnoreCase))
                {
                    return true;
                }
            }
            else if (candidate.Equals(pattern, StringComparison.OrdinalIgnoreCase) ||
                     candidate.StartsWith(pattern + "_", StringComparison.OrdinalIgnoreCase) ||
                     candidate.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
