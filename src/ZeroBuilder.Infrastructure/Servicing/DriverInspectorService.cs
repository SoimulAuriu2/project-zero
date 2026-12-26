using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Infrastructure.Logging;

namespace ZeroBuilder.Infrastructure.Servicing;

/// <summary>
/// Pre-build driver folder inspector that checks Authenticode signatures on .inf, .cat, and .sys
/// files and checks whether every .sys kernel driver's SHA-256/SHA-1 digest is listed inside a
/// valid signed .cat file in the folder. Warns about Secure Boot and Memory Integrity (HVCI) risks.
/// </summary>
public sealed class DriverInspectorService
{
    private readonly StructuredLogger? _logger;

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

        var infFiles = Directory.EnumerateFiles(driverFolderPath, "*.inf", SearchOption.AllDirectories).ToList();
        var catFiles = Directory.EnumerateFiles(driverFolderPath, "*.cat", SearchOption.AllDirectories).ToList();
        var sysFiles = Directory.EnumerateFiles(driverFolderPath, "*.sys", SearchOption.AllDirectories).ToList();

        if (infFiles.Count == 0 && sysFiles.Count == 0 && catFiles.Count == 0)
        {
            return new DriverFolderAuditResult(
                driverFolderPath,
                0, 0, 0, [],
                "Selected folder contains no .inf, .cat, or .sys files.");
        }

        var allToVerify = infFiles.Concat(catFiles).Concat(sysFiles).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var sigMap = await BatchVerifyAuthenticodeAsync(allToVerify, ct).ConfigureAwait(false);

        // Cache raw bytes of valid signed .cat files so we can verify .sys SHA-256/SHA-1 digest inclusion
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

        // 1. Audit .inf files
        foreach (var inf in infFiles)
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(driverFolderPath, inf);
            var infDir = Path.GetDirectoryName(inf) ?? string.Empty;
            var infSig = sigMap.TryGetValue(inf, out var s) ? s : new SigInfo(false, false, "Unknown", "NotChecked");
            bool hasValidCatInDir = validCatBytes.Any(c =>
                string.Equals(c.Dir, infDir, StringComparison.OrdinalIgnoreCase) ||
                c.Dir.StartsWith(infDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

            if (!infSig.IsValid && !hasValidCatInDir)
            {
                flagged.Add(new DriverFileAuditEntry(
                    RelativePath: rel,
                    Extension: ".inf",
                    IsSigned: infSig.IsSigned,
                    ChainTrusted: infSig.IsValid,
                    Signer: infSig.Signer,
                    HasCatalogMatch: false,
                    Warning: "Unsigned driver package (no valid signed .cat found) — Secure Boot / DISM without /ForceUnsigned will reject it."));
            }
        }

        // 2. Audit .sys kernel drivers
        foreach (var sys in sysFiles)
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(driverFolderPath, sys);
            var sysSig = sigMap.TryGetValue(sys, out var s) ? s : new SigInfo(false, false, "Unknown", "NotChecked");

            bool catalogMatched = false;
            try
            {
                var fileBytes = await File.ReadAllBytesAsync(sys, ct).ConfigureAwait(false);
                var sha256 = SHA256.HashData(fileBytes);
                var sha1 = SHA1.HashData(fileBytes);
                foreach (var cat in validCatBytes)
                {
                    if (ContainsSequence(cat.Bytes, sha256) || ContainsSequence(cat.Bytes, sha1))
                    {
                        catalogMatched = true;
                        break;
                    }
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
                    Warning: "Unsigned kernel driver (.sys not signed and hash not found in any valid .cat) — will fail Secure Boot and Memory Integrity."));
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

    private sealed record SigInfo(bool IsSigned, bool IsValid, string Signer, string Status);

    private static async Task<Dictionary<string, SigInfo>> BatchVerifyAuthenticodeAsync(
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
$out = foreach ($f in $files) {{
    $sig = Get-AuthenticodeSignature -LiteralPath $f
    $status = if ($null -ne $sig) {{ [string]$sig.Status }} else {{ 'Unknown' }}
    $signer = if ($null -ne $sig -and $null -ne $sig.SignerCertificate) {{ [string]$sig.SignerCertificate.Subject }} else {{ '' }}
    [PSCustomObject]@{{
        path = [string]$f
        status = $status
        signer = $signer
    }}
}}
@($out) | ConvertTo-Json -Compress -Depth 2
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
            await process.WaitForExitAsync(ct).ConfigureAwait(false);

            var rawJson = (await stdOutTask.ConfigureAwait(false)).Trim();
            if (!string.IsNullOrWhiteSpace(rawJson))
            {
                using var doc = JsonDocument.Parse(rawJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        var p = el.TryGetProperty("path", out var pe) ? pe.GetString() ?? "" : "";
                        var st = el.TryGetProperty("status", out var se) ? se.GetString() ?? "Unknown" : "Unknown";
                        var signer = el.TryGetProperty("signer", out var sg) ? ShortenSubject(sg.GetString() ?? "") : "";
                        if (!string.IsNullOrEmpty(p))
                        {
                            bool isValid = st.Equals("Valid", StringComparison.OrdinalIgnoreCase);
                            bool isSigned = !st.Equals("NotSigned", StringComparison.OrdinalIgnoreCase) && !st.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
                            result[p] = new SigInfo(isSigned, isValid, signer, st);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Return empty map on unexpected verification failure
        }
        finally
        {
            try { if (File.Exists(tempList)) File.Delete(tempList); } catch { }
        }

        return result;
    }

    private static string ShortenSubject(string subject)
    {
        if (string.IsNullOrWhiteSpace(subject)) return string.Empty;
        foreach (var part in subject.Split(','))
        {
            var t = part.Trim();
            if (t.StartsWith("CN=", StringComparison.OrdinalIgnoreCase))
            {
                return t[3..].Trim('"');
            }
        }
        return subject.Length > 48 ? subject[..48] + "..." : subject;
    }

    private static bool ContainsSequence(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length) return false;
        return haystack.AsSpan().IndexOf(needle.AsSpan()) >= 0;
    }
}
