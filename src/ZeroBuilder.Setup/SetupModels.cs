using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.Serialization;

namespace ZeroBuilder.Setup
{
    [DataContract]
    public sealed class PinnedAppEntry
    {
        [DataMember] public string Id { get; set; } = string.Empty;
        [DataMember] public string Version { get; set; } = string.Empty;
    }

    [DataContract]
    public sealed class SetupPlan
    {
        [DataMember] public bool IsOnlineMicrosoftAccount { get; set; }
        [DataMember] public string BuilderVersion { get; set; } = "1.5.11";
        [DataMember] public string IconTintHex { get; set; } = "Default";
        [DataMember] public string DefaultPcName { get; set; } = "ProjectZero";
        [DataMember] public string DefaultAccountName { get; set; } = "User";
        [DataMember] public string WallpaperPath { get; set; } = @"C:\Windows\Web\Wallpaper\ProjectZero\project-zero-default.png";
        [DataMember] public bool ApplyCarbonIcons { get; set; } = true;
        [DataMember] public bool ApplyCustomStyle { get; set; } = true;
        [DataMember] public bool IsLightTheme { get; set; }
        [DataMember] public bool TaskbarLeft { get; set; }
        [DataMember] public bool HideTaskbarSearch { get; set; }
        [DataMember] public bool HideTaskViewButton { get; set; } = true;
        [DataMember] public bool HideWidgetsButton { get; set; } = true;
        [DataMember] public bool HideChatButton { get; set; } = true;
        [DataMember] public bool ShowFileExtensions { get; set; } = true;
        [DataMember] public bool ShowHiddenFiles { get; set; }
        [DataMember] public bool OpenExplorerToThisPc { get; set; } = true;
        [DataMember] public bool UseCompactExplorerView { get; set; }
        [DataMember] public bool EnableTaskbarEndTask { get; set; } = true;
        [DataMember] public string AccentColorHex { get; set; } = string.Empty;
        [DataMember] public bool EnableClipboardHistory { get; set; } = true;
        [DataMember] public bool EnableStorageSenseDaily { get; set; } = true;
        [DataMember] public bool UseClassicContextMenu { get; set; }
        [DataMember] public bool RemoveOneDrive { get; set; } = true;
        [DataMember] public bool DisableHibernation { get; set; }
        [DataMember] public bool DisableReservedStorage { get; set; } = true;
        [DataMember] public List<string> PrivacyPolicyIds { get; set; } = new List<string>();
        [DataMember] public List<string> PreselectedWingetApps { get; set; } = new List<string>();
        [DataMember] public List<PinnedAppEntry> PinnedWingetVersions { get; set; } = new List<PinnedAppEntry>();
        [DataMember] public List<string> AppxPatterns { get; set; } = new List<string>();
        [DataMember] public List<string> CapabilityPatterns { get; set; } = new List<string>();
        [DataMember] public List<string> FeatureNames { get; set; } = new List<string>();
    }

    public sealed class RegionOption
    {
        public RegionOption(string name, int geoId, string culture, string timeZoneId, string defaultKeyboardInputTip)
        {
            Name = name;
            GeoId = geoId;
            Culture = culture;
            TimeZoneId = timeZoneId;
            DefaultKeyboardInputTip = defaultKeyboardInputTip;
        }

        public string Name { get; }
        public int GeoId { get; }
        public string Culture { get; }
        public string TimeZoneId { get; }
        public string DefaultKeyboardInputTip { get; }
        public string Subtitle => Culture + " keyboard ready";
    }

    public sealed class KeyboardOption
    {
        public KeyboardOption(string name, string inputTip, string languageTag, string layoutHint)
        {
            Name = name;
            InputTip = inputTip;
            LanguageTag = languageTag;
            LayoutHint = layoutHint;
        }

        public string Name { get; }
        public string InputTip { get; }
        public string LanguageTag { get; }
        public string LayoutHint { get; }
    }

    public sealed class StarterAppOption : INotifyPropertyChanged
    {
        private bool _isSelected;

        public StarterAppOption(string id, string name, string summary, string category)
        {
            Id = id;
            Name = name;
            Summary = summary;
            Category = category;
        }

        public string Id { get; }
        public string Name { get; }
        public string Summary { get; }
        public string Category { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public static class SetupCatalog
    {
        public static IReadOnlyList<RegionOption> Regions { get; } = new[]
        {
            new RegionOption("United States", 244, "en-US", "Pacific Standard Time", "0409:00000409"),
            new RegionOption("United Kingdom", 242, "en-GB", "GMT Standard Time", "0809:00000809"),
            new RegionOption("Romania", 200, "ro-RO", "GTB Standard Time", "0418:00020418"),
            new RegionOption("Canada", 39, "en-CA", "Eastern Standard Time", "1009:00000409"),
            new RegionOption("Germany", 94, "de-DE", "W. Europe Standard Time", "0407:00000407"),
            new RegionOption("France", 84, "fr-FR", "Romance Standard Time", "040C:0000040C"),
            new RegionOption("Australia", 12, "en-AU", "AUS Eastern Standard Time", "0C09:00000409"),
            new RegionOption("Netherlands", 176, "nl-NL", "W. Europe Standard Time", "0413:00000413"),
            new RegionOption("Spain", 217, "es-ES", "Romance Standard Time", "0C0A:0000040A"),
            new RegionOption("Italy", 118, "it-IT", "W. Europe Standard Time", "0410:00000410"),
            new RegionOption("Poland", 191, "pl-PL", "Central European Standard Time", "0415:00000415"),
            new RegionOption("Sweden", 221, "sv-SE", "W. Europe Standard Time", "041D:0000041D"),
            new RegionOption("Norway", 177, "nb-NO", "W. Europe Standard Time", "0414:00000414"),
            new RegionOption("Denmark", 61, "da-DK", "Romance Standard Time", "0406:00000406"),
            new RegionOption("Finland", 77, "fi-FI", "FLE Standard Time", "040B:0000040B"),
            new RegionOption("Switzerland", 223, "de-CH", "W. Europe Standard Time", "0807:00000807"),
            new RegionOption("Austria", 14, "de-AT", "W. Europe Standard Time", "0C07:00000407"),
            new RegionOption("Belgium", 21, "fr-BE", "Romance Standard Time", "080C:0000080C"),
            new RegionOption("Ireland", 68, "en-IE", "GMT Standard Time", "1809:00001809"),
            new RegionOption("Portugal", 193, "pt-PT", "GMT Standard Time", "0816:00000816"),
            new RegionOption("Brazil", 32, "pt-BR", "E. South America Standard Time", "0416:00010416"),
            new RegionOption("Japan", 122, "ja-JP", "Tokyo Standard Time", "0411:{03B5835F-F03C-411B-9CE2-AA23E1171E36}{A76C93D9-5523-4E90-AAFA-4DB112F9AC76}"),
            new RegionOption("South Korea", 134, "ko-KR", "Korea Standard Time", "0412:{A028AE76-01B1-46C2-99C4-ACD9858AE02F}{B5FE1F02-D5F2-4445-9C03-C568F23C99A1}"),
            new RegionOption("India", 113, "en-IN", "India Standard Time", "4009:00000409"),
            new RegionOption("Singapore", 215, "en-SG", "Singapore Standard Time", "4809:00000409"),
            new RegionOption("New Zealand", 183, "en-NZ", "New Zealand Standard Time", "1409:00000409")
        };

        public static IReadOnlyList<KeyboardOption> Keyboards { get; } = new[]
        {
            new KeyboardOption("US QWERTY", "0409:00000409", "en-US", "Standard ANSI layout"),
            new KeyboardOption("United Kingdom", "0809:00000809", "en-GB", "ISO layout with pound currency"),
            new KeyboardOption("Romanian (Programmers)", "0418:00020418", "ro-RO", "US base with AltGr diacritics"),
            new KeyboardOption("Romanian (Standard)", "0418:00010418", "ro-RO", "Dedicated diacritic keys"),
            new KeyboardOption("US International", "0409:00020409", "en-US", "Dead keys for European accents"),
            new KeyboardOption("German QWERTZ", "0407:00000407", "de-DE", "Standard German ISO layout"),
            new KeyboardOption("French AZERTY", "040C:0000040C", "fr-FR", "Standard French layout"),
            new KeyboardOption("Spanish", "0C0A:0000040A", "es-ES", "Standard Spanish ISO layout"),
            new KeyboardOption("Italian", "0410:00000410", "it-IT", "Standard Italian ISO layout"),
            new KeyboardOption("Polish (Programmers)", "0415:00000415", "pl-PL", "US base with AltGr Polish keys"),
            new KeyboardOption("Portuguese (Portugal)", "0816:00000816", "pt-PT", "Standard Portuguese ISO layout"),
            new KeyboardOption("Portuguese (Brazil ABNT2)", "0416:00010416", "pt-BR", "Standard Brazilian layout"),
            new KeyboardOption("Swedish", "041D:0000041D", "sv-SE", "Nordic ISO layout"),
            new KeyboardOption("Dutch", "0413:00000413", "nl-NL", "Standard Dutch ISO layout")
        };

        public static List<StarterAppOption> CreateStarterApps() => new List<StarterAppOption>
        {
            new StarterAppOption("Brave.Brave", "Brave", "Privacy browser", "Browsers"),
            new StarterAppOption("Mozilla.Firefox", "Firefox", "Open-source browser", "Browsers"),
            new StarterAppOption("7zip.7zip", "7-Zip", "Fast archive tool", "Utilities"),
            new StarterAppOption("VideoLAN.VLC", "VLC", "Universal media player", "Media"),
            new StarterAppOption("Valve.Steam", "Steam", "PC game launcher", "Gaming"),
            new StarterAppOption("Discord.Discord", "Discord", "Voice & chat", "Gaming"),
            new StarterAppOption("Notepad++.Notepad++", "Notepad++", "Lightweight editor", "Tools"),
            new StarterAppOption("Microsoft.PowerToys", "PowerToys", "Windows utilities", "Utilities"),
            new StarterAppOption("voidtools.Everything", "Everything", "Instant file search", "Utilities"),
            new StarterAppOption("Microsoft.VisualStudioCode", "VS Code", "Code editor", "Tools"),
            new StarterAppOption("ShareX.ShareX", "ShareX", "Screenshots & capture", "Utilities"),
            new StarterAppOption("Obsidian.Obsidian", "Obsidian", "Local markdown notes", "Tools"),
            new StarterAppOption("OBSProject.OBSStudio", "OBS Studio", "Recording & streaming", "Media"),
            new StarterAppOption("RARLab.WinRAR", "WinRAR", "RAR & ZIP archiver", "Utilities"),
            new StarterAppOption("Google.Chrome", "Google Chrome", "Web browser", "Browsers")
        };
    }
}
