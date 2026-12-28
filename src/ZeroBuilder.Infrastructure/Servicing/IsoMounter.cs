using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ZeroBuilder.Infrastructure.Logging;

namespace ZeroBuilder.Infrastructure.Servicing;

public sealed class MountedIsoLease : IAsyncDisposable
{
    private readonly Func<ValueTask> _dismountAction;
    private int _disposed;

    internal MountedIsoLease(string isoPath, char driveLetter, Func<ValueTask> dismountAction)
    {
        IsoPath = isoPath;
        DriveLetter = driveLetter;
        RootPath = $"{driveLetter}:\\";
        _dismountAction = dismountAction;
    }

    public string IsoPath { get; }
    public char DriveLetter { get; }
    public string RootPath { get; }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            await _dismountAction().ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Read-only ISO mounting via Windows Storage PowerShell cmdlets and streaming SHA-256 verification.
/// </summary>
public sealed class IsoMounter
{
    private readonly StructuredLogger _logger;

    public IsoMounter(StructuredLogger logger)
    {
        _logger = logger;
    }

    public async Task<MountedIsoLease> MountReadOnlyAsync(string isoPath, CancellationToken ct)
    {
        var fullPath = Path.GetFullPath(isoPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"ISO file not found: '{fullPath}'.", fullPath);
        }

        var escaped = fullPath.Replace("'", "''");
        var script =
            $"$ErrorActionPreference='Stop'; " +
            $"$img = Mount-DiskImage -ImagePath '{escaped}' -StorageType ISO -Access ReadOnly -PassThru; " +
            $"$vol = $img | Get-Volume; " +
            $"if (-not $vol -or -not $vol.DriveLetter) {{ Start-Sleep -Milliseconds 500; $vol = Get-DiskImage -ImagePath '{escaped}' | Get-Volume }}; " +
            $"if (-not $vol.DriveLetter) {{ throw 'Mounted ISO has no assigned drive letter.' }}; " +
            $"Write-Output $vol.DriveLetter";

        _logger.Info("ISO", $"Mounting ISO read-only: {fullPath}");
        try
        {
            var (exitCode, stdout, stderr) = await RunPowerShellAsync(script, ct).ConfigureAwait(false);

            if (exitCode != 0)
            {
                throw new InvalidOperationException($"Failed to mount ISO '{fullPath}' (exit {exitCode}): {stderr}");
            }

            var letterLine = stdout
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .LastOrDefault(l => l.Length == 1 && char.IsLetter(l[0]));

            if (string.IsNullOrEmpty(letterLine))
            {
                throw new InvalidOperationException($"Could not determine drive letter for mounted ISO '{fullPath}'. Output: {stdout}");
            }

            var driveChar = char.ToUpperInvariant(letterLine[0]);
            _logger.Info("ISO", $"ISO mounted read-only at {driveChar}:\\");

            return new MountedIsoLease(fullPath, driveChar, () => DismountInternalAsync(fullPath));
        }
        catch
        {
            // The image may already be attached even when the script failed or was cancelled.
            await DismountInternalAsync(fullPath).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<string> ComputeSha256Async(string filePath, IProgress<double>? progress, CancellationToken ct)
    {
        var fullPath = Path.GetFullPath(filePath);
        _logger.Info("ISO", $"Computing SHA-256 checksum for {fullPath}...");

        await using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 1024 * 1024,
            useAsync: true);

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        long totalRead = 0;
        long totalLength = stream.Length;
        int lastPct = -1;

        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            totalRead += read;
            if (totalLength > 0)
            {
                int pct = (int)Math.Min(100L, totalRead * 100L / totalLength);
                if (pct != lastPct)
                {
                    lastPct = pct;
                    progress?.Report(pct);
                }
            }
        }

        var hashBytes = sha.GetHashAndReset();
        var hex = Convert.ToHexString(hashBytes);
        _logger.Info("ISO", $"SHA-256: {hex}");
        return hex;
    }

    private async ValueTask DismountInternalAsync(string fullPath)
    {
        try
        {
            var escaped = fullPath.Replace("'", "''");
            var script =
                $"$p = '{escaped}'; " +
                $"for ($i = 0; $i -lt 5; $i++) {{ " +
                $"Dismount-DiskImage -ImagePath $p -ErrorAction SilentlyContinue | Out-Null; " +
                $"Get-DiskImage -ImagePath $p -ErrorAction SilentlyContinue | Where-Object {{ $_.Attached }} | Dismount-DiskImage -ErrorAction SilentlyContinue | Out-Null; " +
                $"$img = Get-DiskImage -ImagePath $p -ErrorAction SilentlyContinue; " +
                $"if (-not $img -or -not $img.Attached) {{ Write-Output 'DISMOUNT_OK'; break }}; " +
                $"Start-Sleep -Milliseconds 450 " +
                $"}}";
            var (exitCode, stdout, stderr) = await RunPowerShellAsync(script, CancellationToken.None).ConfigureAwait(false);
            if (stdout.Contains("DISMOUNT_OK", StringComparison.Ordinal))
            {
                _logger.Info("ISO", $"Dismounted ISO: {fullPath}");
            }
            else
            {
                _logger.Warning("ISO", $"ISO '{fullPath}' may still remain attached in Windows (exit {exitCode}): {stderr}".Trim());
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("ISO", $"Failed to cleanly dismount ISO '{fullPath}': {ex.Message}");
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunPowerShellAsync(string script, CancellationToken ct)
    {
        var psExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\WindowsPowerShell\v1.0\powershell.exe");
        if (!File.Exists(psExe)) psExe = "powershell.exe";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = psExe,
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                WorkingDirectory = Path.GetTempPath(),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
            catch
            {
                // Already exited.
            }
            throw;
        }

        return (process.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
    }
}
