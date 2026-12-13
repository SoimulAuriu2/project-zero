using ZeroBuilder.Core.Models;

namespace ZeroBuilder.Infrastructure.Paths;

/// <summary>
/// Resolves bundled wallpaper files dynamically across .png, .jpg, and .jpeg extensions.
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
