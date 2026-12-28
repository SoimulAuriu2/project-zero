using System.Text;
using ZeroBuilder.Infrastructure.Logging;

namespace ZeroBuilder.Infrastructure.Servicing;

/// <summary>
/// Services an isolated copy of sources\boot.wim (index 2, Windows Setup WinPE)
/// to inject the native ProjectZeroWinPE installer and studio illustrations.
/// </summary>
public sealed class BootWimServicer
{
    private readonly DismRunner _dismRunner;
    private readonly StructuredLogger _logger;

    public BootWimServicer(DismRunner dismRunner, StructuredLogger logger)
    {
        _dismRunner = dismRunner;
        _logger = logger;
    }

    public static string BuildWinpeshlIniContent() =>
        "[LaunchApps]\r\n%SYSTEMDRIVE%\\Windows\\System32\\ProjectZero\\ProjectZeroWinPE.exe\r\n";

    public static string ResolveAssetsSetupDirectory(string appRoot)
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "Assets", "Setup"),
            Path.Combine(appRoot, "Assets", "Setup")
        };

        return candidates.FirstOrDefault(d =>
            Directory.Exists(d) && File.Exists(Path.Combine(d, "ProjectZeroWinPE.exe"))) ?? string.Empty;
    }

    public async Task<(bool Succeeded, string Detail)> PrepareServicedBootWimAsync(
        string sourceBootWimPath,
        string assetsSetupDir,
        string destinationBootWimPath,
        string tempWorkRoot,
        IProgress<string>? status,
        CancellationToken ct,
        string? driverFolderPath = null)
    {
        if (!File.Exists(sourceBootWimPath))
        {
            return (false, $"Source boot.wim not found at '{sourceBootWimPath}'.");
        }

        var winPeExe = Path.Combine(assetsSetupDir, "ProjectZeroWinPE.exe");
        if (!File.Exists(winPeExe))
        {
            return (false, $"ProjectZeroWinPE.exe not found in '{assetsSetupDir}'.");
        }

        var stageDir = Path.GetDirectoryName(destinationBootWimPath)!;
        Directory.CreateDirectory(stageDir);

        var stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
        var mountDir = Path.Combine(tempWorkRoot, "boot-mount", stamp);
        Directory.CreateDirectory(mountDir);
        bool mounted = false;

        try
        {
            status?.Report("Copying boot.wim (~500 MB) to inject custom WinPE installer...");
            File.Copy(sourceBootWimPath, destinationBootWimPath, overwrite: true);
            File.SetAttributes(destinationBootWimPath, FileAttributes.Normal);

            // Inspect available index (index 2 is Windows Setup WinPE; index 1 fallback if single-index)
            var infoRes = await _dismRunner.GetWimInfoSummaryAsync(destinationBootWimPath, ct).ConfigureAwait(false);
            int targetIndex = infoRes.StdOut.Contains("Index : 2") ? 2 : 1;

            status?.Report($"Mounting boot.wim index {targetIndex}...");
            mounted = true;
            var mountRes = await _dismRunner.MountImageReadWriteAsync(destinationBootWimPath, targetIndex, mountDir, ct).ConfigureAwait(false);
            if (!mountRes.Succeeded)
            {
                return (false, $"Could not mount boot.wim index {targetIndex}: {mountRes.StdOut} {mountRes.StdErr}".Trim());
            }

            var pzDir = Path.Combine(mountDir, "Windows", "System32", "ProjectZero");
            Directory.CreateDirectory(pzDir);
            File.Copy(winPeExe, Path.Combine(pzDir, "ProjectZeroWinPE.exe"), overwrite: true);

            foreach (var art in new[] { "art-drive.png", "art-globe.png", "art-account.png" })
            {
                var artSrc = Path.Combine(assetsSetupDir, art);
                if (File.Exists(artSrc))
                {
                    File.Copy(artSrc, Path.Combine(pzDir, art), overwrite: true);
                }
            }

            // Copy upright Segoe UI fonts so WinPE never falls back to Segoe UI Italic
            var hostFontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            foreach (var fontFile in new[] { "segoeui.ttf", "seguisb.ttf" })
            {
                var fontSrc = Path.Combine(hostFontsDir, fontFile);
                if (File.Exists(fontSrc))
                {
                    File.Copy(fontSrc, Path.Combine(pzDir, fontFile), overwrite: true);
                }
            }

            var winpeshlPath = Path.Combine(mountDir, "Windows", "System32", "winpeshl.ini");
            await File.WriteAllTextAsync(winpeshlPath, BuildWinpeshlIniContent(), new UTF8Encoding(false), ct).ConfigureAwait(false);

            var bgSrc = Path.Combine(assetsSetupDir, "winpe-bg.jpg");
            var bgDst = Path.Combine(mountDir, "Windows", "System32", "winpe.jpg");
            if (File.Exists(bgSrc))
            {
                try
                {
                    if (File.Exists(bgDst)) File.SetAttributes(bgDst, FileAttributes.Normal);
                    File.Copy(bgSrc, bgDst, overwrite: true);
                }
                catch
                {
                    // TrustedInstaller ACL may protect winpe.jpg on some builds; ProjectZeroWinPE covers screen immediately anyway.
                }
            }

            if (!string.IsNullOrWhiteSpace(driverFolderPath) &&
                Directory.Exists(driverFolderPath) &&
                Directory.EnumerateFiles(driverFolderPath, "*.inf", SearchOption.AllDirectories).Any())
            {
                status?.Report("Injecting hardware drivers into WinPE boot.wim...");
                var drvRes = await _dismRunner.AddDriversAsync(mountDir, driverFolderPath, ct).ConfigureAwait(false);
                if (!drvRes.Succeeded)
                {
                    _logger.Warning("BootWim", $"Optional WinPE driver injection returned exit {drvRes.ExitCode}; continuing boot.wim build.");
                }
                else
                {
                    _logger.Info("BootWim", $"Injected hardware drivers from '{driverFolderPath}' into boot.wim index {targetIndex}.");
                }
            }

            status?.Report("Saving boot.wim changes...");
            var commitRes = await _dismRunner.UnmountImageCommitAsync(mountDir).ConfigureAwait(false);
            mounted = !commitRes.Succeeded; // a failed commit is still mounted and must be discarded
            if (!commitRes.Succeeded)
            {
                return (false, $"Could not commit boot.wim index {targetIndex}: {commitRes.StdOut} {commitRes.StdErr}".Trim());
            }

            _logger.Info("BootWim", $"Injected ProjectZeroWinPE.exe cleanly into boot.wim index {targetIndex}.");
            return (true, $"Injected ProjectZeroWinPE.exe into boot.wim index {targetIndex}.");
        }
        finally
        {
            if (mounted)
            {
                try { await _dismRunner.UnmountImageDiscardAsync(mountDir).ConfigureAwait(false); } catch { }
            }
            try { if (Directory.Exists(mountDir)) Directory.Delete(mountDir, recursive: false); } catch { }
        }
    }
}
