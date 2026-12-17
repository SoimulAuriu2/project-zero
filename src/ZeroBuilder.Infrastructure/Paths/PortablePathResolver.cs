using ZeroBuilder.Core.Models;

namespace ZeroBuilder.Infrastructure.Paths;

/// <summary>
/// Resolves application, catalog, work, logs, and output paths dynamically relative to the
/// executable or repository root so Zero Builder works identically from any directory on any PC.
/// </summary>
public sealed class PortablePathResolver
{
    public PortablePathResolver(string? baseDirectoryOverride = null)
    {
        var startDir = Path.GetFullPath(baseDirectoryOverride ?? AppContext.BaseDirectory);
        AppRoot = LocateAppRoot(startDir);
        CatalogDirectory = ResolveCatalogDirectory(startDir, AppRoot);
        DefaultWorkDirectory = Path.Combine(AppRoot, "work");
        DefaultLogsDirectory = Path.Combine(AppRoot, "logs");
        DefaultOutputDirectory = Path.Combine(AppRoot, "output");
    }

    public string AppRoot { get; }
    public string CatalogDirectory { get; }
    public string DefaultWorkDirectory { get; }
    public string DefaultLogsDirectory { get; }
    public string DefaultOutputDirectory { get; }

    public string ResolveOutputDirectory(OutputPathMode mode, string? sourceIsoPath)
    {
        if (mode == OutputPathMode.SameAsSourceIso && !string.IsNullOrWhiteSpace(sourceIsoPath))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(sourceIsoPath));
            if (!string.IsNullOrWhiteSpace(dir))
            {
                return dir;
            }
        }

        return DefaultOutputDirectory;
    }

    /// <summary>
    /// Builds an output path and verifies it can never overwrite the source ISO.
    /// </summary>
    public string BuildNonOverwritingFilePath(
        string outputDirectory,
        string baseFileName,
        string extension,
        string? sourceIsoPathToProtect)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            throw new ArgumentException("Output directory cannot be empty.", nameof(outputDirectory));
        }

        var normalizedExt = extension.StartsWith('.') ? extension : "." + extension;
        var candidate = Path.GetFullPath(Path.Combine(outputDirectory, baseFileName + normalizedExt));

        string? protectedPath = string.IsNullOrWhiteSpace(sourceIsoPathToProtect)
            ? null
            : Path.GetFullPath(sourceIsoPathToProtect);

        if (protectedPath is not null &&
            string.Equals(candidate, protectedPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Safety guard blocked write: output path '{candidate}' matches protected source ISO '{protectedPath}'.");
        }

        if (File.Exists(candidate))
        {
            int suffix = 2;
            string numbered;
            do
            {
                numbered = Path.GetFullPath(Path.Combine(outputDirectory, $"{baseFileName}_{suffix}{normalizedExt}"));
                suffix++;
            }
            while (File.Exists(numbered) ||
                   (protectedPath is not null && string.Equals(numbered, protectedPath, StringComparison.OrdinalIgnoreCase)));

            return numbered;
        }

        return candidate;
    }

    private static string LocateAppRoot(string startDir)
    {
        var dir = new DirectoryInfo(startDir);
        for (var depth = 0; depth <= 6 && dir is not null; depth++)
        {
            var hasSrcAndCatalog = Directory.Exists(Path.Combine(dir.FullName, "catalog", "modifications"))
                && Directory.Exists(Path.Combine(dir.FullName, "src"));
            if (hasSrcAndCatalog)
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return startDir;
    }

    private static string ResolveCatalogDirectory(string startDir, string appRoot)
    {
        var nextToExe = Path.Combine(startDir, "catalog");
        if (Directory.Exists(Path.Combine(nextToExe, "modifications")))
        {
            return nextToExe;
        }

        return Path.Combine(appRoot, "catalog");
    }
}
