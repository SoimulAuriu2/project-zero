using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Infrastructure.Logging;

namespace ZeroBuilder.Infrastructure.Servicing;

/// <summary>
/// Pre-build driver folder inspector that checks Authenticode signatures on .inf, .cat, and .sys
/// files and computes real Authenticode PE image hashes (via Windows wintrust.dll
/// CryptCATAdminCalcHashFromFileHandle2, falling back to raw file SHA-256/SHA-1) to verify
/// catalog inclusion against valid signed .cat files in the same driver package folder.
/// Warns about Secure Boot and Memory Integrity (HVCI) risks.
/// </summary>
public sealed class DriverInspectorService
{
    private readonly StructuredLogger? _logger;

    private static readonly EnumerationOptions SafeRecurseOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true
    };

    public DriverInspectorService(StructuredLogger? logger = null)
    {
        _logger = logger;
    }

    public async Task<DriverFolderAuditResult> InspectFolderAsync(string driverFolderPath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(driverFolderPath) || !Directory.Exists(driverFolderPath))
        {
            return new DriverFolderAuditResult(
                driverFolderPath ?? string.Empty,
                0, 0, 0, [],
                "Driver folder not found.");
        }

        ct.ThrowIfCancellationRequested();

        var infFiles = Directory.EnumerateFiles(driverFolderPath, "*.inf", SafeRecurseOptions).ToList();
        var catFiles = Directory.EnumerateFiles(driverFolderPath, "*.cat", SafeRecurseOptions).ToList();
        var sysFiles = Directory.EnumerateFiles(driverFolderPath, "*.sys", SafeRecurseOptions).ToList();

        if (infFiles.Count == 0 && sysFiles.Count == 0 && catFiles.Count == 0)
        {
            return new DriverFolderAuditResult(
                driverFolderPath,
                0, 0, 0, [],
                "Selected folder contains no .inf, .cat, or .sys files.");
        }

        var allToVerify = infFiles.Concat(catFiles).Concat(sysFiles).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var sigMap = await BatchVerifyAuthenticodeAsync(allToVerify, ct).ConfigureAwait(false);

        // Cache raw bytes of valid signed .cat files grouped by their package directory
        var validCatBytes = new List<(string Dir, string Path, byte[] Bytes)>();
        foreach (var cat in catFiles)
        {
            if (sigMap.TryGetValue(cat, out var sig) && sig.IsValid)
            {
                try
                {
                    var fi = new FileInfo(cat);
                    if (fi.Length > 0 && fi.Length <= 20 * 1024 * 1024)
                    {
                        validCatBytes.Add((
                            Path.GetDirectoryName(cat) ?? string.Empty,
                            cat,
                            await File.ReadAllBytesAsync(cat, ct).ConfigureAwait(false)));
                    }
                }
                catch
                {
                    // Skip unreadable catalog file
                }
            }
        }

        var flagged = new List<DriverFileAuditEntry>();

        // 1. Audit .inf files — require either a valid embedded signature OR a valid signed .cat in the same directory
        // (and if catalog bytes are available, check for the .inf's Authenticode/file hash inside that catalog when possible)
        foreach (var inf in infFiles)
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(driverFolderPath, inf);
            var infDir = Path.GetDirectoryName(inf) ?? string.Empty;
            var infSig = sigMap.TryGetValue(inf, out var s) ? s : new SigInfo(false, false, "Unknown", "NotChecked");
            var sameDirCats = validCatBytes.Where(c => string.Equals(c.Dir, infDir, StringComparison.OrdinalIgnoreCase)).ToList();
            bool hasValidCatMatch = sameDirCats.Count > 0 && (
                MatchesAnyCatalog(inf, sameDirCats) ||
                sameDirCats.Any(c => ContainsAsciiIgnoreCase(c.Bytes, Path.GetFileName(inf))));

            if (!infSig.IsValid && !hasValidCatMatch)
            {
                flagged.Add(new DriverFileAuditEntry(
                    RelativePath: rel,
                    Extension: ".inf",
                    IsSigned: infSig.IsSigned,
                    ChainTrusted: infSig.IsValid,
                    Signer: infSig.Signer,
                    HasCatalogMatch: false,
                    Warning: "Unsigned driver package (no valid signed .cat matching this .inf in the same folder) — Secure Boot / DISM without /ForceUnsigned will reject it."));
            }
        }

        // 2. Audit .sys kernel drivers
        foreach (var sys in sysFiles)
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(driverFolderPath, sys);
            var sysDir = Path.GetDirectoryName(sys) ?? string.Empty;
            var sysSig = sigMap.TryGetValue(sys, out var s) ? s : new SigInfo(false, false, "Unknown", "NotChecked");

            bool catalogMatched = false;
            try
            {
                var candidateCats = validCatBytes.Where(c =>
                    string.Equals(c.Dir, sysDir, StringComparison.OrdinalIgnoreCase) ||
                    sysDir.StartsWith(c.Dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList();
                if (candidateCats.Count > 0)
                {
                    catalogMatched = MatchesAnyCatalog(sys, candidateCats);
                }
            }
            catch
            {
                // Keep catalogMatched false on IO error
            }

            if (!sysSig.IsValid && !catalogMatched)
            {
                flagged.Add(new DriverFileAuditEntry(
                    RelativePath: rel,
                    Extension: ".sys",
                    IsSigned: sysSig.IsSigned,
                    ChainTrusted: sysSig.IsValid,
                    Signer: sysSig.Signer,
                    HasCatalogMatch: false,
                    Warning: "Unsigned kernel driver (.sys not signed and Authenticode hash not found in any valid .cat) — will fail Secure Boot and Memory Integrity."));
            }
            else
            {
                var signerLabel = string.IsNullOrWhiteSpace(sysSig.Signer) ? (catalogMatched ? "catalog-signed" : "signed") : sysSig.Signer;
                flagged.Add(new DriverFileAuditEntry(
                    RelativePath: rel,
                    Extension: ".sys",
                    IsSigned: sysSig.IsSigned || catalogMatched,
                    ChainTrusted: sysSig.IsValid || catalogMatched,
                    Signer: signerLabel,
                    HasCatalogMatch: catalogMatched,
                    Warning: $"Third-party kernel driver (.sys, {signerLabel}) — verify HVCI / Memory Integrity compatibility."));
            }
        }

        int unsignedCount = flagged.Count(f => !f.ChainTrusted);
        string summary = flagged.Count == 0
            ? $"{infFiles.Count} .inf, {catFiles.Count} .cat, {sysFiles.Count} .sys — all checked packages have valid signatures."
            : unsignedCount > 0
                ? $"{unsignedCount} unsigned/untrusted driver file(s) and {flagged.Count - unsignedCount} kernel .sys notice(s) found."
                : $"{infFiles.Count} .inf, {catFiles.Count} .cat — {flagged.Count} signed kernel .sys file(s) noted for Memory Integrity awareness.";

        _logger?.Info("DriverAudit", $"{driverFolderPath}: {summary}");
        return new DriverFolderAuditResult(driverFolderPath, infFiles.Count, catFiles.Count, sysFiles.Count, flagged, summary);
    }

    private static bool MatchesAnyCatalog(string filePath, IReadOnlyList<(string Dir, string Path, byte[] Bytes)> cats)
    {
        // Prefer real Windows Authenticode PE image hashes (SHA256 & SHA1) via CryptCATAdminCalcHashFromFileHandle2
        foreach (var alg in new[] { "SHA256", "SHA1" })
        {
            var catHash = TryComputeCatalogHash(filePath, alg);
            if (catHash is { Length: > 0 })
            {
                foreach (var cat in cats)
                {
                    if (ContainsSequence(cat.Bytes, catHash))
                    {
                        return true;
                    }
                }
            }
        }

        // Fallback to raw file hash for non-PE files or environments where CryptCATAdmin is unavailable
        try
        {
            var rawBytes = File.ReadAllBytes(filePath);
            var sha256 = SHA256.HashData(rawBytes);
            var sha1 = SHA1.HashData(rawBytes);
            foreach (var cat in cats)
            {
                if (ContainsSequence(cat.Bytes, sha256) || ContainsSequence(cat.Bytes, sha1))
                {
                    return true;
                }
            }
        }
        catch { }

        return false;
    }

    private static byte[]? TryComputeCatalogHash(string filePath, string hashAlgorithm)
    {
        if (!OperatingSystem.IsWindows()) return null;
        IntPtr catAdmin = IntPtr.Zero;
        try
        {
            Guid driverAction = new("F750E6C3-38EE-11D1-85E5-00C04FC295EE");
            if (!CryptCATAdminAcquireContext2(out catAdmin, ref driverAction, hashAlgorithm, IntPtr.Zero, 0))
            {
                return null;
            }

            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            uint hashLen = 0;
            CryptCATAdminCalcHashFromFileHandle2(catAdmin, fs.SafeFileHandle.DangerousGetHandle(), ref hashLen, null, 0);
            if (hashLen == 0 || hashLen > 128) return null;

            var hash = new byte[hashLen];
            if (!CryptCATAdminCalcHashFromFileHandle2(catAdmin, fs.SafeFileHandle.DangerousGetHandle(), ref hashLen, hash, 0))
            {
                return null;
            }
            return hashLen == hash.Length ? hash : hash.AsSpan(0, (int)hashLen).ToArray();
        }
        catch
        {
            return null;
        }
        finally
        {
            if (catAdmin != IntPtr.Zero)
            {
                try { CryptCATAdminReleaseContext(catAdmin, 0); } catch { }
            }
        }
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminAcquireContext2(
        out IntPtr phCatAdmin,
        ref Guid pgSubsystem,
        string pwszHashAlgorithm,
        IntPtr pStrongHashPolicy,
        uint dwFlags);

    [DllImport("wintrust.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(
        IntPtr hCatAdmin,
        IntPtr hFile,
        ref uint pcbHash,
        byte[]? pbHash,
        uint dwFlags);

    [DllImport("wintrust.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminReleaseContext(IntPtr hCatAdmin, uint dwFlags);

    internal sealed record SigInfo(bool IsSigned, bool IsValid, string Signer, string Status);

    private async Task<Dictionary<string, SigInfo>> BatchVerifyAuthenticodeAsync(
        IReadOnlyList<string> paths,
        CancellationToken ct)
    {
        var result = new Dictionary<string, SigInfo>(StringComparer.OrdinalIgnoreCase);
        if (paths.Count == 0) return result;

        var tempList = Path.Combine(Path.GetTempPath(), $"pz_drv_audit_{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(tempList, JsonSerializer.Serialize(paths), new UTF8Encoding(false), ct).ConfigureAwait(false);
            var escapedPath = tempList.Replace("'", "''");
            var psScript = $@"
$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$files = Get-Content -LiteralPath '{escapedPath}' -Raw -Encoding UTF8 | ConvertFrom-Json
$out = @(foreach ($f in $files) {{
    $sig = Get-AuthenticodeSignature -LiteralPath $f
    $status = if ($null -ne $sig) {{ [string]$sig.Status }} else {{ 'Unknown' }}
    $signer = if ($null -ne $sig -and $null -ne $sig.SignerCertificate) {{ [string]$sig.SignerCertificate.Subject }} else {{ '' }}
    [PSCustomObject]@{{
        path = [string]$f
        status = $status
        signer = $signer
    }}
}})
ConvertTo-Json -InputObject $out -Compress -Depth 2
";
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(psScript));
            var psExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(psExe)) psExe = "powershell.exe";

            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = psExe,
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                }
            };

            process.Start();
            var stdOutTask = process.StandardOutput.ReadToEndAsync(ct);
            _ = process.StandardError.ReadToEndAsync(ct);
            try
            {
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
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
                catch { }
                throw;
            }

            var rawJson = (await stdOutTask.ConfigureAwait(false)).Trim();
            ParseAuthenticodeJsonInto(rawJson, result);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.Warning("DriverAudit", $"Authenticode batch verification failed: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tempList)) File.Delete(tempList); } catch { }
        }

        return result;
    }

    /// <summary>
    /// Parses JSON returned by PowerShell ConvertTo-Json, handling both JSON arrays and
    /// PowerShell 5.1 unwrapped single-element JSON objects.
    /// </summary>
    internal static void ParseAuthenticodeJsonInto(string rawJson, Dictionary<string, SigInfo> target)
    {
        if (string.IsNullOrWhiteSpace(rawJson)) return;
        using var doc = JsonDocument.Parse(rawJson);
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                AddElement(el, target);
            }
        }
        else if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            AddElement(doc.RootElement, target);
        }

        static void AddElement(JsonElement el, Dictionary<string, SigInfo> map)
        {
            var p = el.TryGetProperty("path", out var pe) ? pe.GetString() ?? "" : "";
            var st = el.TryGetProperty("status", out var se) ? se.GetString() ?? "Unknown" : "Unknown";
            var signer = el.TryGetProperty("signer", out var sg) ? ShortenSubject(sg.GetString() ?? "") : "";
            if (!string.IsNullOrEmpty(p))
            {
                bool isValid = st.Equals("Valid", StringComparison.OrdinalIgnoreCase);
                bool isSigned = !st.Equals("NotSigned", StringComparison.OrdinalIgnoreCase) && !st.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
                map[p] = new SigInfo(isSigned, isValid, signer, st);
            }
        }
    }

    private static bool ContainsSequence(byte[] haystack, byte[] needle) =>
        haystack.AsSpan().IndexOf(needle) >= 0;

    private static bool ContainsAsciiIgnoreCase(byte[] haystack, string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var ascii = Encoding.ASCII.GetBytes(text);
        if (haystack.AsSpan().IndexOf(ascii) >= 0) return true;
        var utf16 = Encoding.Unicode.GetBytes(text);
        return haystack.AsSpan().IndexOf(utf16) >= 0;
    }

    private static string ShortenSubject(string subject)
    {
        if (string.IsNullOrWhiteSpace(subject)) return string.Empty;
        var parts = subject.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part.StartsWith("CN=", StringComparison.OrdinalIgnoreCase))
            {
                return part[3..].Trim('"');
            }
        }
        return subject.Length > 48 ? subject[..48] + "..." : subject;
    }
}
