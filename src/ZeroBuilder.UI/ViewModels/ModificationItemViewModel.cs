using ZeroBuilder.Core.Models;

namespace ZeroBuilder.UI.ViewModels;

public sealed class ModificationItemViewModel : ObservableObject
{
    private readonly Action _onChanged;

    public ModificationItemViewModel(EvaluatedModification model, Action onChanged)
    {
        Model = model;
        _onChanged = onChanged;
    }

    public EvaluatedModification Model { get; }
    public ModificationDefinition Def => Model.Definition;

    public string Id => Def.Id;

    public string GroupLabel =>
        Def.Id.Contains("-gaming-", StringComparison.OrdinalIgnoreCase) ? "Gaming"
        : Def.Id.Contains("-perm-", StringComparison.OrdinalIgnoreCase) ? "Device access"
        : Def.TargetType switch
        {
            ModificationTargetType.OfflineRegistry => "Privacy",
            ModificationTargetType.Capability or ModificationTargetType.OptionalFeature => "Windows feature",
            _ => "Other"
        };

    public int GroupOrder => GroupLabel switch
    {
        "Gaming" => 0,
        "Privacy" => 1,
        "Device access" => 2,
        "Windows feature" => 3,
        _ => 4
    };

    public bool IsMediumRisk => Def.RiskLevel is RiskLevel.Medium or RiskLevel.High;
    public string Name => Def.Name;
    public ModificationCategory Category => Def.Category;

    public string CategoryLabel => Def.Category switch
    {
        ModificationCategory.A_Safe => "Safe to remove",
        ModificationCategory.B_Optional => Def.Experimental ? "Optional · Experimental" : "Optional",
        ModificationCategory.C_Protected => "Always kept",
        _ => Def.Category.ToString()
    };

    public string RiskBadgeText => Def.RiskLevel switch
    {
        RiskLevel.Low => "Low risk",
        RiskLevel.Medium => "Medium risk",
        RiskLevel.High => "High risk",
        RiskLevel.Protected => "Protected",
        _ => Def.RiskLevel.ToString()
    };

    public string ShortSubtitle
    {
        get
        {
            if (Model.IsLocked)
            {
                return Model.DetectedInImage
                    ? "Present in image · protected by Project Zero"
                    : "Protected core Windows component";
            }

            if (Model.DetectedInImage && Model.MatchedImageItems.Count > 0)
            {
                return $"Detected in image: {string.Join(", ", Model.MatchedImageItems)}";
            }

            if (Def.TargetType is ModificationTargetType.OfflineRegistry or ModificationTargetType.VisualAsset or ModificationTargetType.ScheduledTask)
            {
                return "Applies during ISO build";
            }

            return Model.StatusSummary;
        }
    }

    public bool IsLocked => Model.IsLocked;
    public bool CanToggle => !Model.IsLocked;
    public bool DetectedInImage => Model.DetectedInImage;
    public string StatusSummary => Model.StatusSummary;

    public string MatchedItemsDisplay =>
        Model.MatchedImageItems.Count > 0
            ? string.Join(", ", Model.MatchedImageItems)
            : "None detected in current scan";

    public bool IsApproved
    {
        get => Model.IsApproved;
        set
        {
            if (Model.IsLocked)
            {
                return;
            }

            if (Model.IsApproved != value)
            {
                Model.IsApproved = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DecisionLabel));
                _onChanged();
            }
        }
    }

    public string DecisionLabel => Model.IsLocked
        ? "Always kept"
        : Model.IsApproved
            ? "Remove"
            : "Keep";

    public void SetApprovedSilently(bool approved)
    {
        if (Model.IsLocked)
        {
            return;
        }

        if (Model.IsApproved != approved)
        {
            Model.IsApproved = approved;
        }
        RefreshApprovalState();
    }

    public void RefreshApprovalState()
    {
        OnPropertyChanged(nameof(IsApproved));
        OnPropertyChanged(nameof(DecisionLabel));
    }
}
