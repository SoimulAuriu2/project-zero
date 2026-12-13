using System.Runtime.InteropServices;
using System.Security.Principal;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Infrastructure.Servicing;

namespace ZeroBuilder.Infrastructure.System;

/// <summary>
/// Inspects host memory, disk space, admin privileges, DISM/ADK tools, and orphaned WIM mounts.
/// </summary>
public sealed class HostPreflightInspector
{
    private const string OscdimgDefaultPath =
        @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe";

    private readonly DismRunner _dismRunner;

    public HostPreflightInspector(DismRunner dismRunner)
    {
        _dismRunner = dismRunner;
    }

    public static bool IsProcessElevated()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public async Task<PreflightReport> InspectAsync(string workDirectory, CancellationToken ct)
    {
        var checks = new List<PreflightCheckItem>();
        var isElevated = IsProcessElevated();

        checks.Add(new PreflightCheckItem(
            "Administrator Privileges",
            isElevated ? PreflightSeverity.Pass : PreflightSeverity.Warning,
            isElevated
                ? "Running elevated. Full DISM WIM/ESD inspection is available."
                : "Running as Standard User. DISM WIM inspection & read-only mounting require Restart as Administrator."));

        var root = Path.GetPathRoot(Path.GetFullPath(workDirectory));
        double freeGb = 0;
        if (!string.IsNullOrWhiteSpace(root))
        {
            var drive = new DriveInfo(root);
            if (drive.IsReady)
            {
                freeGb = Math.Round(drive.AvailableFreeSpace / (1024d * 1024d * 1024d), 1);
            }
        }

        var diskStatus = freeGb >= 40 ? PreflightSeverity.Pass
            : freeGb >= 25 ? PreflightSeverity.Warning
            : PreflightSeverity.Fail;

        checks.Add(new PreflightCheckItem(
            $"Work Drive Free Space ({root})",
            diskStatus,
            $"{freeGb:N1} GB available (Fast ISO needs ~15 MB temp; Full WIM servicing needs >= 18 GB)."));

        var (totalRamGb, availRamGb) = GetHostMemoryGb();
        checks.Add(new PreflightCheckItem(
            "System Memory (RAM)",
            availRamGb >= 4.0 ? PreflightSeverity.Pass : PreflightSeverity.Warning,
            $"{availRamGb:N1} GB free of {totalRamGb:N1} GB total."));

        var hasDism = _dismRunner.IsDismAvailable();
        checks.Add(new PreflightCheckItem(
            "Windows DISM",
            hasDism ? PreflightSeverity.Pass : PreflightSeverity.Fail,
            hasDism ? @"Found C:\Windows\System32\Dism.exe" : "DISM executable not found."));

        var hasOscdimg = !string.IsNullOrWhiteSpace(IsoGeneratorService.FindOscdimgPath());
        checks.Add(new PreflightCheckItem(
            "ISO Writer (IMAPI2 / ADK)",
            PreflightSeverity.Pass,
            hasOscdimg
                ? "Windows IMAPI2 (UEFI) + Windows ADK oscdimg.exe (BIOS + UEFI) ready."
                : "Built-in Windows IMAPI2 UEFI ISO writer ready (ADK oscdimg.exe is optional)."));

        IReadOnlyList<string> orphanedMounts = [];
        if (isElevated && hasDism)
        {
            var mountResult = await _dismRunner.GetMountedWimInfoAsync(ct).ConfigureAwait(false);
            if (mountResult.Succeeded)
            {
                orphanedMounts = DismOutputParser.ParseMountedWimInfo(mountResult.StdOut);
                checks.Add(new PreflightCheckItem(
                    "Orphaned DISM Mounts",
                    orphanedMounts.Count == 0 ? PreflightSeverity.Pass : PreflightSeverity.Warning,
                    orphanedMounts.Count == 0
                        ? "None detected."
                        : $"Detected {orphanedMounts.Count} existing mounted WIM path(s): {string.Join(", ", orphanedMounts)}"));
            }
        }

        return new PreflightReport(
            CheckedUtc: DateTimeOffset.UtcNow,
            IsElevated: isElevated,
            WorkDriveFreeGb: freeGb,
            TotalRamGb: totalRamGb,
            AvailableRamGb: availRamGb,
            HasDism: hasDism,
            HasAdkOscdimg: hasOscdimg,
            OrphanedMountPaths: orphanedMounts,
            Checks: checks);
    }

    private static (double TotalGb, double AvailableGb) GetHostMemoryGb()
    {
        if (!OperatingSystem.IsWindows())
        {
            var info = GC.GetGCMemoryInfo();
            var total = Math.Round(info.TotalAvailableMemoryBytes / (1024d * 1024d * 1024d), 2);
            return (total, total);
        }

        var memStatus = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref memStatus))
        {
            return (
                Math.Round(memStatus.ullTotalPhys / (1024d * 1024d * 1024d), 2),
                Math.Round(memStatus.ullAvailPhys / (1024d * 1024d * 1024d), 2));
        }

        return (0, 0);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);
}
