using System.Diagnostics;
using System.Text;
using ZeroBuilder.Infrastructure.Logging;

namespace ZeroBuilder.Infrastructure.Servicing;

public sealed record DismResult(
    int ExitCode,
    string StdOut,
    string StdErr)
{
    public bool Succeeded => ExitCode == 0;
    public bool RequiresElevation => ExitCode == 740;
}

/// <summary>
/// Safe wrapper around C:\Windows\System32\Dism.exe.
/// Always forces /English and read-only operations in Milestone 1.
/// </summary>
public sealed class DismRunner
{
    private const string DismExePath = @"C:\Windows\System32\Dism.exe";
    private readonly StructuredLogger _logger;

    public DismRunner(StructuredLogger logger)
    {
        _logger = logger;
    }

    private static readonly global::System.Text.RegularExpressions.Regex ProgressRegex =
        new(@"(\d{1,3}(?:\.\d+)?)%", global::System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Raised with DISM's own percentage (0-100) while a long operation runs.</summary>
    public event Action<double>? ProgressReported;

    public bool IsDismAvailable() => File.Exists(DismExePath);

    public Task<DismResult> CleanupMountpointsAsync(CancellationToken ct) =>
        RunAsync("/English /Cleanup-Mountpoints", ct);

    public Task<DismResult> GetWimInfoSummaryAsync(string imagePath, CancellationToken ct) =>
        RunAsync($"/English /Get-WimInfo /WimFile:\"{SafeArg(imagePath)}\"", ct);

    public Task<DismResult> GetWimInfoDetailAsync(string imagePath, int index, CancellationToken ct) =>
        RunAsync($"/English /Get-WimInfo /WimFile:\"{SafeArg(imagePath)}\" /Index:{index}", ct);

    public Task<DismResult> ExportEsdToWimAsync(string sourceEsdPath, int index, string destinationWimPath, CancellationToken ct) =>
        RunAsync($"/English /Export-Image /SourceImageFile:\"{SafeArg(sourceEsdPath)}\" /SourceIndex:{index} /DestinationImageFile:\"{SafeArg(destinationWimPath)}\" /Compress:fast /CheckIntegrity", ct);

    public Task<DismResult> ExportSingleEditionWimAsync(string sourcePath, int index, string destinationWimPath, CancellationToken ct) =>
        RunAsync($"/English /Export-Image /SourceImageFile:\"{SafeArg(sourcePath)}\" /SourceIndex:{index} /DestinationImageFile:\"{SafeArg(destinationWimPath)}\" /Compress:max /CheckIntegrity", ct);

    public Task<DismResult> SplitImageAsync(string sourceWimPath, string destinationSwmPath, int fileSizeMb, CancellationToken ct) =>
        RunAsync($"/English /Split-Image /ImageFile:\"{SafeArg(sourceWimPath)}\" /SWMFile:\"{SafeArg(destinationSwmPath)}\" /FileSize:{fileSizeMb}", ct);

    public Task<DismResult> MountImageReadOnlyAsync(string wimPath, int index, string mountDir, CancellationToken ct) =>
        RunAsync($"/English /Mount-Image /ImageFile:\"{SafeArg(wimPath)}\" /Index:{index} /MountDir:\"{SafeArg(mountDir)}\" /ReadOnly", ct);

    public Task<DismResult> MountImageReadWriteAsync(string wimPath, int index, string mountDir, CancellationToken ct) =>
        RunAsync($"/English /Mount-Image /ImageFile:\"{SafeArg(wimPath)}\" /Index:{index} /MountDir:\"{SafeArg(mountDir)}\"", ct);

    public Task<DismResult> UnmountImageDiscardAsync(string mountDir) =>
        RunAsync($"/English /Unmount-Image /MountDir:\"{SafeArg(mountDir)}\" /Discard", CancellationToken.None);

    public Task<DismResult> UnmountImageCommitAsync(string mountDir) =>
        RunAsync($"/English /Unmount-Image /MountDir:\"{SafeArg(mountDir)}\" /Commit", CancellationToken.None);

    public Task<DismResult> RemoveProvisionedAppxPackageAsync(string mountDir, string packageName, CancellationToken ct) =>
        RunAsync($"/English /Image:\"{SafeArg(mountDir)}\" /Remove-ProvisionedAppxPackage /PackageName:\"{SafeArg(packageName)}\"", ct);

    public Task<DismResult> RemoveCapabilityAsync(string mountDir, string capabilityIdentity, CancellationToken ct) =>
        RunAsync($"/English /Image:\"{SafeArg(mountDir)}\" /Remove-Capability /CapabilityName:\"{SafeArg(capabilityIdentity)}\"", ct);

    public Task<DismResult> DisableFeatureAsync(string mountDir, string featureName, CancellationToken ct) =>
        RunAsync($"/English /Image:\"{SafeArg(mountDir)}\" /Disable-Feature /FeatureName:\"{SafeArg(featureName)}\" /NoRestart", ct);

    public Task<DismResult> AddDriversAsync(string mountDir, string driverFolderPath, CancellationToken ct) =>
        RunAsync($"/English /Image:\"{SafeArg(mountDir)}\" /Add-Driver /Driver:\"{SafeArg(driverFolderPath)}\" /Recurse", ct);

    public Task<DismResult> ExportOnlineDriversAsync(string destinationFolder, CancellationToken ct) =>
        RunAsync($"/English /Online /Export-Driver /Destination:\"{SafeArg(destinationFolder)}\"", ct);

    public Task<DismResult> GetProvisionedAppxPackagesAsync(string mountDir, CancellationToken ct) =>
        RunAsync($"/English /Image:\"{SafeArg(mountDir)}\" /Get-ProvisionedAppxPackages", ct);

    public Task<DismResult> GetFeaturesAsync(string mountDir, CancellationToken ct) =>
        RunAsync($"/English /Image:\"{SafeArg(mountDir)}\" /Get-Features", ct);

    public Task<DismResult> GetCapabilitiesAsync(string mountDir, CancellationToken ct) =>
        RunAsync($"/English /Image:\"{SafeArg(mountDir)}\" /Get-Capabilities", ct);

    public Task<DismResult> GetPackagesAsync(string mountDir, CancellationToken ct) =>
        RunAsync($"/English /Image:\"{SafeArg(mountDir)}\" /Get-Packages", ct);

    private static string SafeArg(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("DISM argument cannot be empty.", nameof(value));
        }

        if (value.IndexOfAny(['"', '\r', '\n', '\0']) >= 0)
        {
            throw new ArgumentException("DISM argument contains invalid control or quote characters.", nameof(value));
        }

        return value;
    }

    public Task<DismResult> GetMountedWimInfoAsync(CancellationToken ct) =>
        RunAsync("/English /Get-MountedWimInfo", ct);

    private async Task<DismResult> RunAsync(string arguments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (!IsDismAvailable())
        {
            return new DismResult(-1, string.Empty, $"DISM executable not found at '{DismExePath}'.");
        }

        _logger.Info("DISM", $"Executing: dism.exe {arguments}");

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = DismExePath,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            },
            EnableRaisingEvents = true
        };

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var stdoutDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stderrDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                stdoutDone.TrySetResult(true);
                return;
            }
            lock (stdout) { stdout.AppendLine(e.Data); }
            if (!ct.IsCancellationRequested && e.Data.Contains('%'))
            {
                var m = ProgressRegex.Match(e.Data);
                if (m.Success && double.TryParse(m.Groups[1].Value, global::System.Globalization.NumberStyles.Float, global::System.Globalization.CultureInfo.InvariantCulture, out var pct))
                {
                    ProgressReported?.Invoke(pct);
                }
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                stderrDone.TrySetResult(true);
                return;
            }
            lock (stderr) { stderr.AppendLine(e.Data); }
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            await Task.WhenAll(stdoutDone.Task, stderrDone.Task).WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Proceed with whatever output was drained within 5s.
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(3000);
                }
            }
            catch
            {
                // Best effort process termination on cancel.
            }
            throw;
        }

        string stdoutStr;
        string stderrStr;
        lock (stdout) { stdoutStr = stdout.ToString(); }
        lock (stderr) { stderrStr = stderr.ToString(); }
        var result = new DismResult(process.ExitCode, stdoutStr, stderrStr);
        if (result.RequiresElevation)
        {
            _logger.Warning("DISM", "DISM returned exit code 740 (Administrator privileges required).");
        }
        else if (!result.Succeeded)
        {
            _logger.Error("DISM", $"DISM failed with exit code {result.ExitCode}. {result.StdErr}".Trim());
        }
        else
        {
            _logger.Debug("DISM", "DISM command completed with exit code 0.");
        }

        return result;
    }
}
