using System.Text.Json.Serialization;

namespace ZeroBuilder.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModificationCategory
{
    A_Safe,
    B_Optional,
    C_Protected
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RiskLevel
{
    Low,
    Medium,
    High,
    Protected
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModificationTargetType
{
    ProvisionedAppx,
    OptionalFeature,
    Capability,
    OfflineRegistry,
    ScheduledTask,
    VisualAsset
}

/// <summary>
/// Declarative rule describing a single candidate modification or protected Windows component.
/// </summary>
public sealed record ModificationDefinition
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required ModificationCategory Category { get; init; }
    public required ModificationTargetType TargetType { get; init; }
    public required string ExecutionPhase { get; init; }
    public required string MatchPattern { get; init; }
    public required string CurrentConfiguration { get; init; }
    public required string ProposedConfiguration { get; init; }
    public required string TechnicalExplanation { get; init; }
    public required string ExpectedBenefit { get; init; }
    public required string CompatibilityRisks { get; init; }
    public required string Reversibility { get; init; }
    public required string TestingRequirements { get; init; }
    public required string MicrosoftDocsUrl { get; init; }
    public required RiskLevel RiskLevel { get; init; }
    public bool DefaultApproved { get; init; }
    public bool Experimental { get; init; }
    public bool Locked { get; init; }
}

/// <summary>
/// Evaluates a ModificationDefinition against the inspected image and holds the user's approval state.
/// </summary>
public sealed class EvaluatedModification
{
    public EvaluatedModification(
        ModificationDefinition definition,
        bool detectedInImage,
        IReadOnlyList<string> matchedImageItems,
        bool isApproved,
        bool isLocked,
        string statusSummary)
    {
        Definition = definition;
        DetectedInImage = detectedInImage;
        MatchedImageItems = matchedImageItems;
        IsApproved = !isLocked && isApproved;
        IsLocked = isLocked;
        StatusSummary = statusSummary;
    }

    public ModificationDefinition Definition { get; }
    public bool DetectedInImage { get; }
    public IReadOnlyList<string> MatchedImageItems { get; }
    public bool IsApproved { get; set; }
    public bool IsLocked { get; }
    public string StatusSummary { get; }
}
