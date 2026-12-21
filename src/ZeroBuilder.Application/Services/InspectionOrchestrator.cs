using System.Text.Json;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Infrastructure.Logging;
using ZeroBuilder.Infrastructure.Servicing;
using ZeroBuilder.Infrastructure.System;

namespace ZeroBuilder.Application.Services;

/// <summary>
/// Orchestrates pre-flight checks, Stage 1 ISO metadata scanning, and Stage 2 read-only
/// DISM component inventory extraction.
/// </summary>
public sealed class InspectionOrchestrator
{
    private const double MinimumWorkDriveGb = 18.0;

    private readonly HostPreflightInspector _preflight;
    private readonly IsoMounter _isoMounter;
    private readonly DismRunner _dismRunner;
    private readonly StructuredLogger _logger;

    public InspectionOrchestrator(
        HostPreflightInspector preflight,
        IsoMounter isoMounter,
        DismRunner dismRunner,
        StructuredLogger logger)
    {
        _preflight = preflight;
        _isoMounter = isoMounter;
        _dismRunner = dismRunner;
        _logger = logger;
    }

    public Task<PreflightReport> RunPreflightAsync(string workDirectory, CancellationToken ct) =>
        _preflight.InspectAsync(workDirectory, ct);

    public async Task<IsoInspectionSummary> InspectIsoMetadataAsync(
        string isoPath,
        bool computeSha256,
        IProgress<string>? status,
        IProgress<double>? hashProgress,
        CancellationToken ct)
    {
        var fullPath = Path.GetFullPath(isoPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Selected ISO file was not found: '{fullPath}'.", fullPath);
        }

        var fileInfo = new FileInfo(fullPath);
        var warnings = new List<string>();
        string? sha256 = null;

        if (computeSha256)
        {
            status?.Report("Computing SHA-256 checksum of source ISO (read-only)...");
            sha256 = await _isoMounter.ComputeSha256Async(fullPath, hashProgress, ct).ConfigureAwait(false);
        }

        status?.Report("Mounting ISO read-only to inspect structure...");
        await using var lease = await _isoMounter.MountReadOnlyAsync(fullPath, ct).ConfigureAwait(false);

        var wimPath = Path.Combine(lease.RootPath, "sources", "install.wim");
        var esdPath = Path.Combine(lease.RootPath, "sources", "install.esd");

        ImageSourceKind kind;
        string? relativeImagePath;
        string? imageFullPath;

        if (File.Exists(wimPath))
        {
            kind = ImageSourceKind.Wim;
            relativeImagePath = @"sources\install.wim";
            imageFullPath = wimPath;
        }
        else if (File.Exists(esdPath))
        {
            kind = ImageSourceKind.Esd;
            relativeImagePath = @"sources\install.esd";
            imageFullPath = esdPath;
            warnings.Add("ISO uses compressed install.esd. Deep inventory will export the chosen edition to a cached working WIM before read-only mounting.");
        }
        else
        {
            kind = ImageSourceKind.Unknown;
            relativeImagePath = null;
            imageFullPath = null;
            warnings.Add(@"Neither sources\install.wim nor sources\install.esd was found in this ISO.");
        }

        var hasBiosBoot = File.Exists(Path.Combine(lease.RootPath, "bootmgr"));
        var hasUefiBoot = File.Exists(Path.Combine(lease.RootPath, "efi", "boot", "bootx64.efi"));
        if (!hasUefiBoot)
        {
            warnings.Add(@"UEFI bootloader (efi\boot\bootx64.efi) was not found in ISO root.");
        }

        var editions = new List<WindowsEditionInfo>();
        var requiresElevation = false;

        if (imageFullPath is not null)
        {
            status?.Report($"Querying DISM image info for {relativeImagePath}...");
            var summaryResult = await _dismRunner.GetWimInfoSummaryAsync(imageFullPath, ct).ConfigureAwait(false);

            if (summaryResult.RequiresElevation)
            {
                requiresElevation = true;
                warnings.Add("DISM requires Administrator privileges (exit code 740) to read edition metadata. Click 'Restart as Administrator' to inspect editions.");
            }
            else if (!summaryResult.Succeeded)
            {
                warnings.Add($"DISM /Get-WimInfo failed (exit {summaryResult.ExitCode}): {summaryResult.StdErr}".Trim());
            }
            else
            {
                var summaries = DismOutputParser.ParseWimInfoSummary(summaryResult.StdOut);
                foreach (var s in summaries)
                {
                    status?.Report($"Reading detailed metadata for Index {s.Index}: {s.Name}...");
                    var detailResult = await _dismRunner.GetWimInfoDetailAsync(imageFullPath, s.Index, ct).ConfigureAwait(false);
                    if (detailResult.Succeeded)
                    {
                        editions.Add(DismOutputParser.ParseWimInfoDetail(detailResult.StdOut, s.Index));
                    }
                    else
                    {
                        editions.Add(new WindowsEditionInfo(
                            s.Index, s.Name, s.Description, "Unknown", "Unknown", 0, 0, s.SizeBytes, string.Empty, []));
                    }
                }
            }
        }

        _logger.Info("Inspect", $"ISO inspection completed: {fileInfo.Name}, editions found: {editions.Count}, requiresElevation: {requiresElevation}");

        return new IsoInspectionSummary(
            IsoPath: fullPath,
            IsoFileName: fileInfo.Name,
            IsoSizeBytes: fileInfo.Length,
            Sha256Hash: sha256,
            ImageSourceKind: kind,
            ImageRelativePath: relativeImagePath,
            HasBiosBoot: hasBiosBoot,
            HasUefiBoot: hasUefiBoot,
            Editions: editions,
            RequiresElevation: requiresElevation,
            Warnings: warnings);
    }

    /// <summary>
    /// Fast read-only inventory: reuses cached results, cleans stale mounts, reports live DISM progress,
    /// and skips the slow servicing-package query (not used for any decision).
    /// </summary>
    public async Task<ImageInventory> RunDeepReadOnlyInventoryAsync(
        string isoPath,
        string? isoSha256,
        WindowsEditionInfo edition,
        string workDirectory,
        IProgress<string>? status,
        CancellationToken ct,
        IProgress<double>? progress)
    {
        var cacheKey = !string.IsNullOrWhiteSpace(isoSha256)
            ? isoSha256[..Math.Min(12, isoSha256.Length)]
            : $"len{new FileInfo(isoPath).Length}";
        var cacheDir = Path.Combine(workDirectory, "cache");
        var inventoryCache = Path.Combine(cacheDir, $"{cacheKey}_idx{edition.Index}_inventory.json");

        if (File.Exists(inventoryCache))
        {
            try
            {
                var cached = JsonSerializer.Deserialize<ImageInventory>(await File.ReadAllTextAsync(inventoryCache, ct).ConfigureAwait(false));
                if (cached is not null && cached.ProvisionedApps.Count > 0)
                {
                    status?.Report("Loaded saved scan results.");
                    progress?.Report(100);
                    _logger.Info("Inventory", $"Loaded cached inventory '{inventoryCache}'.");
                    return cached;
                }
            }
            catch (Exception ex)
            {
                _logger.Warning("Inventory", $"Ignoring unreadable inventory cache: {ex.Message}");
            }
        }

        if (!HostPreflightInspector.IsProcessElevated())
        {
            throw new UnauthorizedAccessException("Deep scan requires Administrator privileges. Use 'Run as Administrator'.");
        }

        var preflight = await _preflight.InspectAsync(workDirectory, ct).ConfigureAwait(false);
        if (preflight.WorkDriveFreeGb < MinimumWorkDriveGb)
        {
            throw new InvalidOperationException(
                $"Not enough free space on the work drive ({preflight.WorkDriveFreeGb:N1} GB free; {MinimumWorkDriveGb:N0} GB needed).");
        }

        Directory.CreateDirectory(cacheDir);
        status?.Report("Cleaning up leftover image mounts...");
        progress?.Report(1);
        await _dismRunner.CleanupMountpointsAsync(ct).ConfigureAwait(false);

        double stageStart = 2, stageSpan = 3;
        string stageLabel = "Preparing";
        int lastReportedPct = -1;
        void OnDismProgress(double pct)
        {
            if (ct.IsCancellationRequested) return;
            var clamped = Math.Clamp(pct, 0, 100);
            progress?.Report(stageStart + stageSpan * clamped / 100.0);
            var intPct = (int)Math.Round(clamped);
            if (intPct != lastReportedPct)
            {
                lastReportedPct = intPct;
                status?.Report($"{stageLabel}... {intPct}%");
            }
        }
        _dismRunner.ProgressReported += OnDismProgress;

        try
        {
            status?.Report("Opening ISO...");
            await using var lease = await _isoMounter.MountReadOnlyAsync(isoPath, ct).ConfigureAwait(false);

            var wimPath = Path.Combine(lease.RootPath, "sources", "install.wim");
            var esdPath = Path.Combine(lease.RootPath, "sources", "install.esd");
            var notes = new List<string>();
            string targetWimPath;
            int targetIndex;
            var usedCachedWimFromEsd = false;

            if (File.Exists(wimPath))
            {
                targetWimPath = wimPath;
                targetIndex = edition.Index;
            }
            else if (File.Exists(esdPath))
            {
                usedCachedWimFromEsd = true;
                var esdCacheDir = Path.Combine(cacheDir, $"{cacheKey}_idx{edition.Index}");
                Directory.CreateDirectory(esdCacheDir);
                targetWimPath = Path.Combine(esdCacheDir, "install.wim");
                targetIndex = 1;
                if (!File.Exists(targetWimPath))
                {
                    stageStart = 5; stageSpan = 40;
                    stageLabel = "Converting install.esd (one time only)";
                    lastReportedPct = -1;
                    status?.Report("Converting install.esd (one time only, 3-8 min)...");
                    DismResult exportRes;
                    try
                    {
                        exportRes = await _dismRunner.ExportEsdToWimAsync(esdPath, edition.Index, targetWimPath, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        try { if (File.Exists(targetWimPath)) File.Delete(targetWimPath); } catch { /* best effort */ }
                        throw;
                    }
                    if (!exportRes.Succeeded)
                    {
                        try { File.Delete(targetWimPath); } catch { /* best effort */ }
                        throw new InvalidOperationException($"DISM ESD export failed (exit {exportRes.ExitCode}): {exportRes.StdErr}");
                    }
                }
                notes.Add($"Used working WIM converted from install.esd: '{targetWimPath}'.");
            }
            else
            {
                throw new FileNotFoundException(@"Neither sources\install.wim nor sources\install.esd found in the ISO.");
            }

            var mountDir = Path.Combine(workDirectory, "mount", $"{DateTimeOffset.Now:yyyyMMdd-HHmmss}_idx{edition.Index}");
            Directory.CreateDirectory(mountDir);
            var mountAttempted = false;

            try
            {
                stageStart = 45; stageSpan = 35;
                stageLabel = $"Mounting {edition.Name} read-only";
                lastReportedPct = -1;
                status?.Report($"Mounting {edition.Name} read-only (1-3 min on first scan)...");
                mountAttempted = true;
                var mountRes = await _dismRunner.MountImageReadOnlyAsync(targetWimPath, targetIndex, mountDir, ct).ConfigureAwait(false);
                if (!mountRes.Succeeded)
                {
                    throw new InvalidOperationException($"DISM mount failed (exit {mountRes.ExitCode}): {mountRes.StdErr}");
                }

                stageStart = 80; stageSpan = 8;
                stageLabel = "Reading installed apps";
                lastReportedPct = -1;
                status?.Report("Reading installed apps...");
                progress?.Report(80);
                var appxRes = await _dismRunner.GetProvisionedAppxPackagesAsync(mountDir, ct).ConfigureAwait(false);
                var appx = appxRes.Succeeded ? DismOutputParser.ParseProvisionedAppxPackages(appxRes.StdOut) : [];

                stageStart = 88; stageSpan = 5;
                stageLabel = "Reading Windows features";
                lastReportedPct = -1;
                status?.Report("Reading Windows features...");
                progress?.Report(88);
                var featRes = await _dismRunner.GetFeaturesAsync(mountDir, ct).ConfigureAwait(false);
                var features = featRes.Succeeded ? DismOutputParser.ParseFeatures(featRes.StdOut) : [];

                stageStart = 93; stageSpan = 6;
                stageLabel = "Reading optional capabilities";
                lastReportedPct = -1;
                status?.Report("Reading optional capabilities...");
                progress?.Report(93);
                var capRes = await _dismRunner.GetCapabilitiesAsync(mountDir, ct).ConfigureAwait(false);
                var capabilities = capRes.Succeeded ? DismOutputParser.ParseCapabilities(capRes.StdOut) : [];

                notes.Add("Mounted read-only and discarded. Source ISO untouched. Servicing packages skipped for speed.");
                var inventory = new ImageInventory(
                    edition.Index, edition.Name, DateTimeOffset.UtcNow, true, usedCachedWimFromEsd,
                    appx, features, capabilities, [], notes);

                try
                {
                    await File.WriteAllTextAsync(inventoryCache, JsonSerializer.Serialize(inventory), CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.Warning("Inventory", $"Could not save scan cache: {ex.Message}");
                }

                _logger.Info("Inventory", $"Scan of '{edition.Name}': AppX={appx.Count}, Features={features.Count}, Capabilities={capabilities.Count}");
                return inventory;
            }
            finally
            {
                _dismRunner.ProgressReported -= OnDismProgress;
                if (mountAttempted)
                {
                    status?.Report(ct.IsCancellationRequested
                        ? "Canceling scan and discarding mount..."
                        : "Unmounting image...");
                    await _dismRunner.UnmountImageDiscardAsync(mountDir).ConfigureAwait(false);
                    if (ct.IsCancellationRequested)
                    {
                        try
                        {
                            if (Directory.Exists(mountDir) && Directory.EnumerateFileSystemEntries(mountDir).Any())
                            {
                                await _dismRunner.CleanupMountpointsAsync(CancellationToken.None).ConfigureAwait(false);
                            }
                        }
                        catch
                        {
                            // Best effort cleanup after canceled scan.
                        }
                    }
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
        }
        finally
        {
            _dismRunner.ProgressReported -= OnDismProgress;
            progress?.Report(100);
        }
    }
}
