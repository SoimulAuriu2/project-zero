using System.Text.RegularExpressions;

namespace ZeroBuilder.Core.Services;

public sealed record WingetAppDefinition(
    string Id,
    string Name,
    string Summary,
    string Category);

/// <summary>
/// Curated allowlist of verified Microsoft Winget package IDs that users can optionally
/// install after first desktop sign-in. Nothing is selected by default.
/// </summary>
public static class WingetAppCatalog
{
    public static IReadOnlyList<WingetAppDefinition> All { get; } =
    [
        new("Brave.Brave", "Brave", "Privacy browser", "Browsers"),
        new("Mozilla.Firefox", "Firefox", "Open-source browser", "Browsers"),
        new("7zip.7zip", "7-Zip", "Fast archive tool", "Utilities"),
        new("VideoLAN.VLC", "VLC", "Universal media player", "Media"),
        new("Valve.Steam", "Steam", "PC game launcher", "Gaming"),
        new("Discord.Discord", "Discord", "Voice & chat", "Gaming"),
        new("Notepad++.Notepad++", "Notepad++", "Lightweight editor", "Tools"),
        new("Microsoft.PowerToys", "PowerToys", "Windows utilities", "Utilities"),
        new("voidtools.Everything", "Everything", "Instant file search", "Utilities"),
        new("Microsoft.VisualStudioCode", "VS Code", "Code editor", "Tools"),
        new("ShareX.ShareX", "ShareX", "Screenshots & capture", "Utilities"),
        new("Obsidian.Obsidian", "Obsidian", "Local markdown notes", "Tools"),
        new("OBSProject.OBSStudio", "OBS Studio", "Recording & streaming", "Media"),
        new("RARLab.WinRAR", "WinRAR", "RAR & ZIP archiver", "Utilities"),
        new("Google.Chrome", "Google Chrome", "Web browser", "Browsers")
    ];

    public static IReadOnlyList<string> SanitizeIds(IEnumerable<string>? rawIds)
    {
        if (rawIds is null)
        {
            return [];
        }

        var canonicalById = All.ToDictionary(a => a.Id, a => a.Id, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        foreach (var raw in rawIds)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var trimmed = raw.Trim();
            if (canonicalById.TryGetValue(trimmed, out var canonical) && seen.Add(canonical))
            {
                result.Add(canonical);
            }
        }

        return result;
    }

    private static readonly Regex SafeVersionRegex = new(@"^[A-Za-z0-9._+-]{1,64}$", RegexOptions.Compiled);

    public static string? SanitizeVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        return SafeVersionRegex.IsMatch(trimmed) ? trimmed : null;
    }

    public static Dictionary<string, string>? SanitizePinnedVersions(
        IReadOnlyDictionary<string, string>? rawPins,
        IEnumerable<string> allowedIds)
    {
        if (rawPins is null || rawPins.Count == 0) return null;
        var canonicalById = allowedIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .GroupBy(id => id.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Trim(), StringComparer.OrdinalIgnoreCase);
        if (canonicalById.Count == 0) return null;

        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in rawPins)
        {
            if (string.IsNullOrWhiteSpace(kv.Key)) continue;
            if (!canonicalById.TryGetValue(kv.Key.Trim(), out var canonical)) continue;
            var cleanVer = SanitizeVersion(kv.Value);
            if (cleanVer is not null)
            {
                dict[canonical] = cleanVer;
            }
        }

        return dict.Count > 0 ? dict : null;
    }
}
