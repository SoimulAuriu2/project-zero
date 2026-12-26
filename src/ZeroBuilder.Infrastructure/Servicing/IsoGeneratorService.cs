using System.Diagnostics;
using System.Text;
using ZeroBuilder.Infrastructure.Logging;

namespace ZeroBuilder.Infrastructure.Servicing;

/// <summary>
/// Milestone 3 bootable ISO generator:
/// Uses Windows ADK oscdimg.exe when available (dual BIOS + UEFI), or automatically falls back
/// to the built-in Windows IMAPI2 COM API (dual BIOS etfsboot.com + UEFI efisys.bin on UDF 1.02)
/// with zero downloads.
/// Also supports zero-copy overlay builds directly from a mounted read-only ISO drive.
/// </summary>
public sealed class IsoGeneratorService
{
    private const string DefaultAdkX64 = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe";
    private const string DefaultAdkX86 = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\x86\Oscdimg\oscdimg.exe";

    private readonly StructuredLogger _logger;

    public IsoGeneratorService(StructuredLogger logger)
    {
        _logger = logger;
    }

    public static string? FindOscdimgPath(string? appRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(appRoot))
        {
            var localTool = Path.Combine(appRoot, "tools", "oscdimg.exe");
            if (File.Exists(localTool)) return localTool;
        }

        if (File.Exists(DefaultAdkX64)) return DefaultAdkX64;
        if (File.Exists(DefaultAdkX86)) return DefaultAdkX86;

        return null;
    }

    public Task<(bool Succeeded, string OutputIsoPath, string Detail, string EngineUsed)> BuildBootableIsoAsync(
        string stagedIsoDir,
        string outputIsoPath,
        string volumeLabel,
        string? appRoot,
        IProgress<string>? status,
        CancellationToken ct,
        IProgress<double>? writeProgress = null) =>
        BuildBootableIsoWithOverlayAsync(stagedIsoDir, null, outputIsoPath, volumeLabel, appRoot, status, ct, writeProgress);

    public async Task<(bool Succeeded, string OutputIsoPath, string Detail, string EngineUsed)> BuildBootableIsoWithOverlayAsync(
        string baseIsoRootDir,
        string? overlayDir,
        string outputIsoPath,
        string volumeLabel,
        string? appRoot,
        IProgress<string>? status,
        CancellationToken ct,
        IProgress<double>? writeProgress = null)
    {
        var rawLabel = string.IsNullOrWhiteSpace(volumeLabel) ? "PROJECT_ZERO" : volumeLabel.Trim().Replace(' ', '_');
        var label = new string(rawLabel.Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').ToArray());
        if (string.IsNullOrWhiteSpace(label)) label = "PROJECT_ZERO";
        if (label.Length > 32) label = label[..32];

        var outDir = Path.GetDirectoryName(outputIsoPath);
        if (!string.IsNullOrWhiteSpace(outDir))
        {
            Directory.CreateDirectory(outDir);
        }

        // Prefer oscdimg when building from a single merged staging tree (Full Offline WIM mode with ADK installed).
        var oscdimg = string.IsNullOrWhiteSpace(overlayDir) ? FindOscdimgPath(appRoot) : null;
        if (!string.IsNullOrWhiteSpace(oscdimg))
        {
            var res = await BuildWithOscdimgAsync(oscdimg, baseIsoRootDir, outputIsoPath, label, status, ct).ConfigureAwait(false);
            if (res.Succeeded) writeProgress?.Report(100);
            return res;
        }

        return await BuildWithImapi2Async(baseIsoRootDir, overlayDir, outputIsoPath, label, status, writeProgress, ct).ConfigureAwait(false);
    }

    private async Task<(bool Succeeded, string OutputIsoPath, string Detail, string EngineUsed)> BuildWithOscdimgAsync(
        string oscdimg,
        string stagedIsoDir,
        string outputIsoPath,
        string label,
        IProgress<string>? status,
        CancellationToken ct)
    {
        const string engine = "Windows ADK oscdimg (BIOS + UEFI)";
        var biosBoot = Path.Combine(stagedIsoDir, "boot", "etfsboot.com");
        var uefiPrompt = Path.Combine(stagedIsoDir, "efi", "microsoft", "boot", "efisys.bin");
        var uefiNoPrompt = Path.Combine(stagedIsoDir, "efi", "microsoft", "boot", "efisys_noprompt.bin");
        var uefiBoot = File.Exists(uefiPrompt) ? uefiPrompt
            : File.Exists(uefiNoPrompt) ? uefiNoPrompt
            : null;

        if (uefiBoot is null && !File.Exists(biosBoot))
        {
            return (false, outputIsoPath, "Boot files (etfsboot.com / efisys.bin) missing from source ISO directory.", engine);
        }

        var bootArg = File.Exists(biosBoot) && uefiBoot is not null
            ? $"-bootdata:2#p0,e,b\"{biosBoot}\"#pEF,e,b\"{uefiBoot}\""
            : uefiBoot is not null
                ? $"-bootdata:1#pEF,e,b\"{uefiBoot}\""
                : $"-b\"{biosBoot}\"";

        var trimmedSrc = stagedIsoDir.TrimEnd('\\');
        if (trimmedSrc.EndsWith(':')) trimmedSrc += ".";
        var args = $"-m -o -u2 -udfver102 -l{label} {bootArg} \"{trimmedSrc}\" \"{outputIsoPath}\"";
        _logger.Info("ISOBuild", $"Running oscdimg: {oscdimg} {args}");
        status?.Report("Creating bootable ISO (Windows ADK oscdimg)...");

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = oscdimg,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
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
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* best effort */ }
            TryDeletePartialIso(outputIsoPath);
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (process.ExitCode != 0 || !File.Exists(outputIsoPath))
        {
            TryDeletePartialIso(outputIsoPath);
            _logger.Error("ISOBuild", $"oscdimg failed (exit {process.ExitCode}): {stderr} {stdout}".Trim());
            return (false, outputIsoPath, $"oscdimg failed (exit {process.ExitCode}): {stderr}".Trim(), engine);
        }

        var lenGb = new FileInfo(outputIsoPath).Length / (1024d * 1024d * 1024d);
        _logger.Info("ISOBuild", $"Created bootable ISO '{outputIsoPath}' ({lenGb:N2} GB) using {engine}.");
        return (true, outputIsoPath, $"Created bootable ISO ({lenGb:N2} GB) via {engine}.", engine);
    }

    private async Task<(bool Succeeded, string OutputIsoPath, string Detail, string EngineUsed)> BuildWithImapi2Async(
        string baseIsoRootDir,
        string? overlayDir,
        string outputIsoPath,
        string label,
        IProgress<string>? status,
        IProgress<double>? writeProgress,
        CancellationToken ct)
    {
        var biosBootPath = Path.Combine(baseIsoRootDir, "boot", "etfsboot.com");
        var hasBiosBoot = File.Exists(biosBootPath);
        var engine = hasBiosBoot
            ? "Windows IMAPI2 (BIOS + UEFI UDF 1.02)"
            : "Windows IMAPI2 (UEFI UDF 1.02)";
        var uefiPrompt = Path.Combine(baseIsoRootDir, "efi", "microsoft", "boot", "efisys.bin");
        var uefiNoPrompt = Path.Combine(baseIsoRootDir, "efi", "microsoft", "boot", "efisys_noprompt.bin");
        var uefiBoot = File.Exists(uefiPrompt) ? uefiPrompt
            : File.Exists(uefiNoPrompt) ? uefiNoPrompt
            : null;

        if (uefiBoot is null)
        {
            return (false, outputIsoPath,
                @"UEFI boot image (efi\microsoft\boot\efisys.bin) missing from source ISO directory.",
                engine);
        }

        static string PsEsc(string p) => p.Replace("'", "''");
        var hasOverlay = !string.IsNullOrWhiteSpace(overlayDir) && Directory.Exists(overlayDir);

        var script = $@"
$ErrorActionPreference = 'Stop'
$baseDir = '{PsEsc(baseIsoRootDir)}'
$overlayDir = '{(hasOverlay ? PsEsc(overlayDir!) : string.Empty)}'
$biosBootImg = '{(hasBiosBoot ? PsEsc(biosBootPath) : string.Empty)}'
$bootImg = '{PsEsc(uefiBoot)}'
$outIso = '{PsEsc(outputIsoPath)}'
$volLabel = '{PsEsc(label)}'

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

public static class ProjectZeroImapiWriter
{{
    [DllImport(""shlwapi.dll"", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateStreamOnFileEx(
        string pszFile,
        uint grfMode,
        uint dwAttributes,
        bool fCreate,
        IntPtr pstmTemplate,
        out IStream ppstm);

    public static object OpenReadOnlyFileStream(string path)
    {{
        const uint STGM_READ = 0x00000000;
        const uint STGM_SHARE_DENY_WRITE = 0x00000020;
        IStream stream;
        int hr = SHCreateStreamOnFileEx(path, STGM_READ | STGM_SHARE_DENY_WRITE, 0x80, false, IntPtr.Zero, out stream);
        if (hr != 0 || stream == null)
        {{
            Marshal.ThrowExceptionForHR(hr != 0 ? hr : -2147467259);
        }}
        return stream;
    }}

    private static object CreateBootOption(Type bootType, string path, int platformId, List<object> toRelease)
    {{
        object b = Activator.CreateInstance(bootType);
        bootType.InvokeMember(""Manufacturer"", BindingFlags.SetProperty, null, b, new object[] {{ ""Microsoft"" }});
        bootType.InvokeMember(""PlatformId"", BindingFlags.SetProperty, null, b, new object[] {{ platformId }});
        bootType.InvokeMember(""Emulation"", BindingFlags.SetProperty, null, b, new object[] {{ 0 }});
        object st = OpenReadOnlyFileStream(path);
        bootType.InvokeMember(""AssignBootImage"", BindingFlags.InvokeMethod, null, b, new object[] {{ st }});
        toRelease.Add(st);
        toRelease.Add(b);
        return b;
    }}

    public static object[] ConfigureBootOptions(object fsiObj, string biosPath, string uefiPath)
    {{
        var toRelease = new List<object>();
        var bootType = Type.GetTypeFromProgID(""IMAPI2FS.BootOptions"");

        if (!string.IsNullOrEmpty(biosPath) && File.Exists(biosPath) && !string.IsNullOrEmpty(uefiPath) && File.Exists(uefiPath))
        {{
            object bBios = CreateBootOption(bootType, biosPath, 0, toRelease);
            object bUefi = CreateBootOption(bootType, uefiPath, 0xEF, toRelease);
            try
            {{
                fsiObj.GetType().InvokeMember(
                    ""BootImageOptionsArray"",
                    BindingFlags.SetProperty,
                    null,
                    fsiObj,
                    new object[] {{ new object[] {{ bBios, bUefi }} }});
                return toRelease.ToArray();
            }}
            catch
            {{
                fsiObj.GetType().InvokeMember(""BootImageOptions"", BindingFlags.SetProperty, null, fsiObj, new object[] {{ bUefi }});
                return toRelease.ToArray();
            }}
        }}

        string singlePath = !string.IsNullOrEmpty(uefiPath) ? uefiPath : biosPath;
        int singlePlatform = !string.IsNullOrEmpty(uefiPath) ? 0xEF : 0;
        object single = CreateBootOption(bootType, singlePath, singlePlatform, toRelease);
        fsiObj.GetType().InvokeMember(""BootImageOptions"", BindingFlags.SetProperty, null, fsiObj, new object[] {{ single }});
        return toRelease.ToArray();
    }}

    public static void WriteStreamToFile(object comStreamObj, string outputPath, long totalBytes)
    {{
        var stream = (IStream)comStreamObj;
        byte[] buffer = new byte[1024 * 1024];
        IntPtr pcbRead = Marshal.AllocHGlobal(sizeof(int));
        long written = 0;
        int lastPct = -1;
        long startTicks = DateTime.UtcNow.Ticks;
        try
        {{
            using (var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024))
            {{
                while (true)
                {{
                    stream.Read(buffer, buffer.Length, pcbRead);
                    int read = Marshal.ReadInt32(pcbRead);
                    if (read <= 0) break;
                    fs.Write(buffer, 0, read);
                    written += read;
                    int pct = totalBytes > 0 ? (int)Math.Min(100L, (written * 100L) / totalBytes) : 0;
                    if (pct != lastPct)
                    {{
                        lastPct = pct;
                        double sec = Math.Max(0.1, (DateTime.UtcNow.Ticks - startTicks) / 10000000.0);
                        int mbps = (int)Math.Round((written / 1048576.0) / sec);
                        Console.WriteLine(""PZ_PROGRESS|"" + pct + ""|"" + (written / 1048576L) + ""|"" + (totalBytes / 1048576L) + ""|"" + mbps);
                        Console.Out.Flush();
                    }}
                }}
            }}
            if (lastPct < 100)
            {{
                double sec = Math.Max(0.1, (DateTime.UtcNow.Ticks - startTicks) / 10000000.0);
                int mbps = (int)Math.Round((written / 1048576.0) / sec);
                Console.WriteLine(""PZ_PROGRESS|100|"" + (written / 1048576L) + ""|"" + (totalBytes / 1048576L) + ""|"" + mbps);
                Console.Out.Flush();
            }}
        }}
        finally
        {{
            Marshal.FreeHGlobal(pcbRead);
        }}
    }}
}}
'@

function Merge-FsiOverlay($fsiDir, [string]$localDir) {{
    foreach ($dir in [IO.Directory]::GetDirectories($localDir)) {{
        $name = [IO.Path]::GetFileName($dir)
        $child = $null
        try {{ $child = $fsiDir.Item($name) }} catch {{ $child = $null }}
        if ($null -eq $child) {{
            $fsiDir.AddDirectory($name)
            $child = $fsiDir.Item($name)
        }}
        Merge-FsiOverlay $child $dir
    }}
    foreach ($file in [IO.Directory]::GetFiles($localDir)) {{
        $name = [IO.Path]::GetFileName($file)
        try {{
            $existing = $fsiDir.Item($name)
            if ($null -ne $existing) {{ $fsiDir.Remove($name) }}
        }} catch {{}}
        if ($name -ieq 'install.wim' -or $name -ieq 'install.swm') {{
            try {{
                $esd = $fsiDir.Item('install.esd')
                if ($null -ne $esd) {{ $fsiDir.Remove('install.esd') }}
            }} catch {{}}
            if ($name -ieq 'install.swm') {{
                try {{
                    $wim = $fsiDir.Item('install.wim')
                    if ($null -ne $wim) {{ $fsiDir.Remove('install.wim') }}
                }} catch {{}}
            }}
        }}
        $st = [ProjectZeroImapiWriter]::OpenReadOnlyFileStream($file)
        $fsiDir.AddFile($name, $st)
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($st)
    }}
}}

$fsi = New-Object -ComObject IMAPI2FS.MsftFileSystemImage
$fsi.FileSystemsToCreate = 4
$fsi.UDFRevision = 0x102
$fsi.VolumeName = $volLabel
$fsi.FreeMediaBlocks = 0
$bootHandles = [ProjectZeroImapiWriter]::ConfigureBootOptions($fsi.PSObject.BaseObject, $biosBootImg, $bootImg)
$fsi.Root.AddTree($baseDir, $false)

if (-not [string]::IsNullOrWhiteSpace($overlayDir) -and (Test-Path $overlayDir)) {{
    Merge-FsiOverlay $fsi.Root $overlayDir
}}

$res = $fsi.CreateResultImage()
[int64]$totalBytes = [int64]$res.TotalBlocks * [int64]$res.BlockSize
[ProjectZeroImapiWriter]::WriteStreamToFile($res.ImageStream, $outIso, $totalBytes)
[void][Runtime.InteropServices.Marshal]::ReleaseComObject($res)
[void][Runtime.InteropServices.Marshal]::ReleaseComObject($fsi)
foreach ($h in $bootHandles) {{ try {{ [void][Runtime.InteropServices.Marshal]::ReleaseComObject($h) }} catch {{}} }}
Write-Output 'IMAPI2_SUCCESS'
";

        _logger.Info("ISOBuild", $"Writing {(hasBiosBoot ? "BIOS + UEFI" : "UEFI")} UDF 1.02 ISO via native Windows IMAPI2 -> '{outputIsoPath}'");
        status?.Report("Preparing UDF filesystem layout via Windows IMAPI2...");

        var psExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\WindowsPowerShell\v1.0\powershell.exe");
        if (!File.Exists(psExe)) psExe = "powershell.exe";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = psExe,
                Arguments = $"-NoProfile -NonInteractive -OutputFormat Text -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                WorkingDirectory = Path.GetTempPath(),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        process.Start();
        var stdoutSb = new StringBuilder();
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        try
        {
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
            {
                if (line.StartsWith("PZ_PROGRESS|", StringComparison.Ordinal))
                {
                    var parts = line.Split('|');
                    if (parts.Length >= 5 &&
                        int.TryParse(parts[1], out var pct) &&
                        long.TryParse(parts[2], out var writtenMb) &&
                        long.TryParse(parts[3], out var totalMb) &&
                        int.TryParse(parts[4], out var mbps))
                    {
                        writeProgress?.Report(pct);
                        status?.Report($"Writing bootable ISO... {pct}% ({writtenMb:N0} / {totalMb:N0} MB · {mbps:N0} MB/s)");
                    }
                }
                else
                {
                    stdoutSb.AppendLine(line);
                }
            }

            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* best effort */ }
            TryDeletePartialIso(outputIsoPath);
            throw;
        }

        var stdout = stdoutSb.ToString();
        var stderr = await stderrTask.ConfigureAwait(false);

        if (process.ExitCode != 0 || !File.Exists(outputIsoPath) || new FileInfo(outputIsoPath).Length == 0)
        {
            TryDeletePartialIso(outputIsoPath);
            var cleanErr = CleanPowerShellError(stderr);
            _logger.Error("ISOBuild", $"IMAPI2 ISO creation failed (exit {process.ExitCode}): {cleanErr} {stdout}".Trim());
            return (false, outputIsoPath, $"IMAPI2 failed (exit {process.ExitCode}): {cleanErr}".Trim(), engine);
        }

        var bytes = new FileInfo(outputIsoPath).Length;
        var lenText = bytes >= 1024L * 1024L * 1024L
            ? $"{bytes / (1024d * 1024d * 1024d):N2} GB"
            : $"{bytes / (1024d * 1024d):N2} MB";

        _logger.Info("ISOBuild", $"Created bootable ISO '{outputIsoPath}' ({lenText}) using {engine}.");
        return (true, outputIsoPath, $"Created bootable ISO ({lenText}) via {engine}.", engine);
    }

    private static void TryDeletePartialIso(string path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch { }
    }

    public static string CleanPowerShellError(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var trimmed = raw.Trim();
        if (!trimmed.Contains("#< CLIXML", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        try
        {
            int xmlStart = trimmed.IndexOf("<Objs", StringComparison.OrdinalIgnoreCase);
            if (xmlStart >= 0)
            {
                var doc = global::System.Xml.Linq.XDocument.Parse(trimmed.Substring(xmlStart));
                var errLines = doc.Descendants()
                    .Where(e => e.Name.LocalName == "S" && string.Equals(e.Attribute("S")?.Value, "Error", StringComparison.OrdinalIgnoreCase))
                    .Select(e => e.Value.Replace("_x000D__x000A_", " ").Replace("_x000D_", " ").Replace("_x000A_", " "))
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .ToList();

                if (errLines.Count > 0)
                {
                    return string.Join(" ", errLines).Trim();
                }
            }
        }
        catch { /* fall back to regex strip */ }

        return global::System.Text.RegularExpressions.Regex.Replace(
                trimmed.Replace("#< CLIXML", string.Empty, StringComparison.OrdinalIgnoreCase),
                "<[^>]+>",
                " ")
            .Replace("_x000D__x000A_", " ")
            .Trim();
    }
}
