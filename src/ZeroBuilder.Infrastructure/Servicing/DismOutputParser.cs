using System.Globalization;
using System.Text.RegularExpressions;
using ZeroBuilder.Core.Models;

namespace ZeroBuilder.Infrastructure.Servicing;

public sealed record WimIndexSummary(
    int Index,
    string Name,
    string Description,
    long SizeBytes);

/// <summary>
/// Deterministic parsers for DISM output invoked with /English.
/// </summary>
public static partial class DismOutputParser
{
    public static IReadOnlyList<WimIndexSummary> ParseWimInfoSummary(string output)
    {
        var results = new List<WimIndexSummary>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return results;
        }

        int? currentIndex = null;
        string name = string.Empty;
        string description = string.Empty;
        long sizeBytes = 0;

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (TryGetValue(line, "Index", out var idxVal) && int.TryParse(idxVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedIdx))
            {
                if (currentIndex.HasValue)
                {
                    results.Add(new WimIndexSummary(currentIndex.Value, name, description, sizeBytes));
                }

                currentIndex = parsedIdx;
                name = string.Empty;
                description = string.Empty;
                sizeBytes = 0;
            }
            else if (TryGetValue(line, "Name", out var n))
            {
                name = n;
            }
            else if (TryGetValue(line, "Description", out var d))
            {
                description = d;
            }
            else if (TryGetValue(line, "Size", out var s))
            {
                sizeBytes = ParseSizeBytes(s);
            }
        }

        if (currentIndex.HasValue)
        {
            results.Add(new WimIndexSummary(currentIndex.Value, name, description, sizeBytes));
        }

        return results;
    }

    public static WindowsEditionInfo ParseWimInfoDetail(string output, int index)
    {
        string name = string.Empty;
        string description = string.Empty;
        string architecture = string.Empty;
        string version = string.Empty;
        int spBuild = 0;
        long sizeBytes = 0;
        string installationType = string.Empty;
        var languages = new List<string>();
        bool readingLanguages = false;

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();

            if (readingLanguages)
            {
                if (line.Contains(':'))
                {
                    readingLanguages = false;
                }
                else
                {
                    var lang = line.Replace("(Default)", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
                    if (!string.IsNullOrWhiteSpace(lang))
                    {
                        languages.Add(lang);
                    }
                    continue;
                }
            }

            if (TryGetValue(line, "Name", out var n)) name = n;
            else if (TryGetValue(line, "Description", out var d)) description = d;
            else if (TryGetValue(line, "Architecture", out var a)) architecture = a;
            else if (TryGetValue(line, "Version", out var v)) version = v;
            else if (TryGetValue(line, "ServicePack Build", out var sp) &&
                     int.TryParse(sp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSp))
            {
                spBuild = parsedSp;
            }
            else if (TryGetValue(line, "Size", out var s)) sizeBytes = ParseSizeBytes(s);
            else if (TryGetValue(line, "Installation", out var inst)) installationType = inst;
            else if (line.StartsWith("Languages", StringComparison.OrdinalIgnoreCase) && line.Contains(':'))
            {
                readingLanguages = true;
                var inline = line[(line.IndexOf(':') + 1)..].Trim();
                if (!string.IsNullOrWhiteSpace(inline))
                {
                    languages.Add(inline.Replace("(Default)", string.Empty, StringComparison.OrdinalIgnoreCase).Trim());
                }
            }
        }

        var majorBuild = ExtractMajorBuild(version);

        return new WindowsEditionInfo(
            Index: index,
            Name: name,
            Description: description,
            Architecture: architecture,
            Version: version,
            MajorBuild: majorBuild,
            ServicePackBuild: spBuild,
            SizeBytes: sizeBytes,
            InstallationType: installationType,
            Languages: languages);
    }

    public static IReadOnlyList<ProvisionedAppxItem> ParseProvisionedAppxPackages(string output)
    {
        var list = new List<ProvisionedAppxItem>();
        if (string.IsNullOrWhiteSpace(output)) return list;

        string? displayName = null;
        string version = string.Empty;
        string arch = string.Empty;
        string resourceId = string.Empty;
        string packageName = string.Empty;

        void Flush()
        {
            if (!string.IsNullOrWhiteSpace(displayName))
            {
                list.Add(new ProvisionedAppxItem(displayName, version, arch, resourceId, packageName));
            }
            displayName = null;
            version = string.Empty;
            arch = string.Empty;
            resourceId = string.Empty;
            packageName = string.Empty;
        }

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (TryGetValue(line, "DisplayName", out var dn))
            {
                Flush();
                displayName = dn;
            }
            else if (TryGetValue(line, "Version", out var v)) version = v;
            else if (TryGetValue(line, "Architecture", out var a)) arch = a;
            else if (TryGetValue(line, "ResourceId", out var r)) resourceId = r;
            else if (TryGetValue(line, "PackageName", out var pn)) packageName = pn;
        }

        Flush();
        return list;
    }

    public static IReadOnlyList<WindowsFeatureItem> ParseFeatures(string output)
    {
        var list = new List<WindowsFeatureItem>();
        if (string.IsNullOrWhiteSpace(output)) return list;

        string? featureName = null;
        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (TryGetValue(line, "Feature Name", out var fn))
            {
                featureName = fn;
            }
            else if (featureName is not null && TryGetValue(line, "State", out var st))
            {
                list.Add(new WindowsFeatureItem(featureName, st));
                featureName = null;
            }
        }

        return list;
    }

    public static IReadOnlyList<WindowsCapabilityItem> ParseCapabilities(string output)
    {
        var list = new List<WindowsCapabilityItem>();
        if (string.IsNullOrWhiteSpace(output)) return list;

        string? identity = null;
        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (TryGetValue(line, "Capability Identity", out var ci))
            {
                identity = ci;
            }
            else if (identity is not null && TryGetValue(line, "State", out var st))
            {
                list.Add(new WindowsCapabilityItem(identity, st));
                identity = null;
            }
        }

        return list;
    }

    public static IReadOnlyList<WindowsPackageItem> ParsePackages(string output)
    {
        var list = new List<WindowsPackageItem>();
        if (string.IsNullOrWhiteSpace(output)) return list;

        string? identity = null;
        string state = string.Empty;
        string releaseType = string.Empty;
        string installTime = string.Empty;

        void Flush()
        {
            if (!string.IsNullOrWhiteSpace(identity))
            {
                list.Add(new WindowsPackageItem(identity, state, releaseType, installTime));
            }
            identity = null;
            state = string.Empty;
            releaseType = string.Empty;
            installTime = string.Empty;
        }

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (TryGetValue(line, "Package Identity", out var pi))
            {
                Flush();
                identity = pi;
            }
            else if (TryGetValue(line, "State", out var st)) state = st;
            else if (TryGetValue(line, "Release Type", out var rt)) releaseType = rt;
            else if (TryGetValue(line, "Install Time", out var it)) installTime = it;
        }

        Flush();
        return list;
    }

    public static IReadOnlyList<string> ParseMountedWimInfo(string output)
    {
        var mounts = new List<string>();
        if (string.IsNullOrWhiteSpace(output)) return mounts;

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (TryGetValue(line, "Mount Dir", out var dir) && !string.IsNullOrWhiteSpace(dir))
            {
                mounts.Add(dir);
            }
        }

        return mounts;
    }

    private static bool TryGetValue(string line, string key, out string value)
    {
        var idx = line.IndexOf(':');
        if (idx <= 0)
        {
            value = string.Empty;
            return false;
        }

        var lineKey = line[..idx].Trim();
        if (!lineKey.Equals(key, StringComparison.OrdinalIgnoreCase))
        {
            value = string.Empty;
            return false;
        }

        value = line[(idx + 1)..].Trim();
        return true;
    }

    private static long ParseSizeBytes(string sizeText)
    {
        var digits = DigitsOnlyRegex().Replace(sizeText, string.Empty);
        return long.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes) ? bytes : 0;
    }

    private static int ExtractMajorBuild(string version)
    {
        if (string.IsNullOrWhiteSpace(version)) return 0;
        var parts = version.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3 && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var build))
        {
            return build;
        }
        return 0;
    }

    [GeneratedRegex(@"[^\d]")]
    private static partial Regex DigitsOnlyRegex();
}
