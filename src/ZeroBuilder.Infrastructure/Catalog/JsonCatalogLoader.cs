using System.Text.Json;
using System.Text.Json.Serialization;
using ZeroBuilder.Core.Models;

namespace ZeroBuilder.Infrastructure.Catalog;

/// <summary>
/// Loads and validates declarative release metadata and Category A/B/C modification rules.
/// </summary>
public sealed class JsonCatalogLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter() }
    };

    public ReleaseCatalog LoadReleaseCatalog(string catalogDirectory)
    {
        var path = Path.Combine(catalogDirectory, "releases", "windows11-releases.json");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Release catalog not found at '{path}'.", path);
        }

        var json = File.ReadAllText(path);
        var catalog = JsonSerializer.Deserialize<ReleaseCatalog>(json, JsonOptions)
            ?? throw new InvalidDataException($"Failed to deserialize release catalog '{path}'.");

        if (catalog.Releases.Count == 0)
        {
            throw new InvalidDataException($"Release catalog '{path}' contains zero release entries.");
        }

        return catalog;
    }

    public IReadOnlyList<ModificationDefinition> LoadModifications(string catalogDirectory)
    {
        var modDir = Path.Combine(catalogDirectory, "modifications");
        if (!Directory.Exists(modDir))
        {
            throw new DirectoryNotFoundException($"Modifications catalog directory not found at '{modDir}'.");
        }

        var files = new[]
        {
            Path.Combine(modDir, "category-a-apps.json"),
            Path.Combine(modDir, "category-b-optional.json"),
            Path.Combine(modDir, "category-c-protected.json")
        };

        var all = new List<ModificationDefinition>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            if (!File.Exists(file))
            {
                throw new FileNotFoundException($"Modification catalog file missing: '{file}'.", file);
            }

            var json = File.ReadAllText(file);
            var items = JsonSerializer.Deserialize<List<ModificationDefinition>>(json, JsonOptions)
                ?? throw new InvalidDataException($"Failed to deserialize modification catalog '{file}'.");

            foreach (var item in items)
            {
                ValidateDefinition(item, file);
                if (!seenIds.Add(item.Id))
                {
                    throw new InvalidDataException($"Duplicate modification ID '{item.Id}' in '{file}'.");
                }
                all.Add(item);
            }
        }

        return all;
    }

    private static void ValidateDefinition(ModificationDefinition item, string sourceFile)
    {
        if (string.IsNullOrWhiteSpace(item.Id) ||
            string.IsNullOrWhiteSpace(item.Name) ||
            string.IsNullOrWhiteSpace(item.MatchPattern) ||
            string.IsNullOrWhiteSpace(item.TechnicalExplanation) ||
            string.IsNullOrWhiteSpace(item.CompatibilityRisks) ||
            string.IsNullOrWhiteSpace(item.Reversibility))
        {
            throw new InvalidDataException($"Modification '{item.Id}' in '{sourceFile}' is missing required fields.");
        }
    }
}
