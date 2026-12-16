using System.Globalization;
using ZeroBuilder.Core.Models;

namespace ZeroBuilder.Infrastructure.Paths;

/// <summary>
/// Resolves bundled wallpaper files dynamically across .png, .jpg, and .jpeg extensions
/// and turns raw filenames into clean human-readable titles for the gallery UI.
/// </summary>
public static class WallpaperAssetResolver
{
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg"];

    public static string? Resolve(string wallpapersDirectory, WallpaperChoice choice, string? customPath = null)
    {
        switch (choice)
        {
            case WallpaperChoice.Wallpaper1:
                return FindWithAnyExtension(wallpapersDirectory, "1");
            case WallpaperChoice.Wallpaper2:
                return FindWithAnyExtension(wallpapersDirectory, "2");
            case WallpaperChoice.Custom when !string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath):
                return customPath;
            default:
                return null;
        }
    }

    public static string FormatDisplayName(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return "Windows default";
        }

        var stem = Path.GetFileNameWithoutExtension(filePath).Trim();
        if (stem == "1") return "Obsidian Bloom";
        if (stem == "2") return "Graphite Wave";

        var words = stem
            .Replace('-', ' ')
            .Replace('_', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (words.Length == 0)
        {
            return Path.GetFileName(filePath);
        }

        var ti = CultureInfo.InvariantCulture.TextInfo;
        return ti.ToTitleCase(string.Join(' ', words).ToLowerInvariant());
    }

    public static IReadOnlyList<string> EnumerateImages(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return [];
        }

        return Directory.EnumerateFiles(directory, "*.*", SearchOption.TopDirectoryOnly)
            .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string? FindWithAnyExtension(string directory, string baseName)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return null;
        }

        foreach (var ext in Extensions)
        {
            var candidate = Path.Combine(directory, baseName + ext);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
