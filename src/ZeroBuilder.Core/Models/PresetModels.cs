using System.Text.Json.Serialization;

namespace ZeroBuilder.Core.Models;

public sealed record ShareablePresetConfig(
    string SchemaVersion = "1.5",
    string BuilderVersion = "1.5.0",
    string PresetName = "Custom Project Zero Preset",
    string Description = "",
    DateTimeOffset CreatedUtc = default,
    IReadOnlyList<string>? ApprovedModificationIds = null,
    StyleAndOobeSettings? StyleAndOobe = null);

public sealed record DriverFileAuditEntry(
    string RelativePath,
    string Extension,
    bool IsSigned,
    bool ChainTrusted,
    string Signer,
    bool HasCatalogMatch,
    string Warning);

public sealed record DriverFolderAuditResult(
    string FolderPath,
    int InfCount,
    int CatCount,
    int SysCount,
    IReadOnlyList<DriverFileAuditEntry> FlaggedEntries,
    string Summary)
{
    [JsonIgnore]
    public bool HasWarnings => FlaggedEntries.Count > 0;
}
