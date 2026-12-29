using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace WordCatcher.Core.Models;

public sealed class AppSettings
{
    public const string DefaultHotkey = "Ctrl+Shift+Z";
    public const string DefaultOcrHotkey = "Ctrl+Shift+O";
    public string Hotkey { get; set; } = DefaultHotkey;
    public bool HotkeyEnabled { get; set; } = true;
    public string OcrHotkey { get; set; } = DefaultOcrHotkey;
    public bool OcrHotkeyEnabled { get; set; } = true;
    public string ExplainLanguage { get; set; } = "简体中文";
    public bool AutoBidirectionalTranslation { get; set; } = true;
    public TranslationSettings Translation { get; set; } = new();
    public List<TranslationProfile> TranslationProfiles { get; set; } = new();
    public string ActiveTranslationProfileId { get; set; } = "default";
    public DictionarySettings Dictionary { get; set; } = new();
    public AnkiSettings Anki { get; set; } = new();
    public WebDavSettings WebDav { get; set; } = new();
    public UiSettings Ui { get; set; } = new();
    public MouseSelectionSettings MouseSelection { get; set; } = new();
    public SpeechSettings Speech { get; set; } = new();
    public UpdateSettings Update { get; set; } = new();

    [JsonIgnore]
    public TranslationSettings ActiveTranslation =>
        (TranslationProfiles ?? new List<TranslationProfile>()).FirstOrDefault(p => p.Id == ActiveTranslationProfileId)
        ?? ((TranslationProfiles?.Count ?? 0) > 0 ? TranslationProfiles![0] : (Translation ?? new TranslationSettings()));
}

public class TranslationSettings
{
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";
    public string Model { get; set; } = "gpt-4o-mini";
    public int TimeoutSeconds { get; set; } = 30;
    public string MachineTranslationProvider { get; set; } = "microsoft";
}

public sealed class TranslationProfile : TranslationSettings
{
    public string Id { get; set; } = "default";
    public string Name { get; set; } = "默认";
}

public sealed class DictionarySettings
{
    public const string SourcePriorityOfflineFirst = "offline-first";
    public const string SourcePriorityOnlineFirst = "online-first";

    public bool Enabled { get; set; } = true;
    public string SourcePriority { get; set; } = SourcePriorityOnlineFirst;
    public bool OnlineFallbackEnabled { get; set; } = true;
    public bool PhraseHintsEnabled { get; set; } = true;
    public bool AcademicHintsEnabled { get; set; }
    public string DownloadUrl { get; set; } = "https://github.com/ahpxex/open-dictionary/releases/latest/download/distribution.sqlite.gz";

    public static string NormalizeSourcePriority(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        SourcePriorityOfflineFirst => SourcePriorityOfflineFirst,
        _ => SourcePriorityOnlineFirst
    };
}

public sealed class AnkiSettings
{
    public bool Enabled { get; set; }
    public string Url { get; set; } = "http://127.0.0.1:8765";
    public string DeckName { get; set; } = "Word Catcher";
    public string NoteTypeName { get; set; } = "Word Catcher";
    public bool ClozeContext { get; set; } = true;
    public string TtsLang { get; set; } = "en_US";
}

public sealed class WebDavSettings
{
    public bool Enabled { get; set; }
    public string Url { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string RemotePath { get; set; } = "WordCatcher/vocabulary-sync.json";
    public bool AutoSync { get; set; } = true;
}

public sealed class UiSettings
{
    public const string PopupModeMinimal = "minimal";
    public const string PopupModeMini = "mini";
    public const string PopupModeFull = "full";
    public const string ThemePresetTeal = "teal";
    public const string ThemePresetIris = "iris";
    public const string ThemePresetSlate = "slate";
    public const string ThemePresetClaude = "claude";
    public const string ThemePresetOpenAi = "openai";
    public const string ThemePresetPrism = "prism";

    public bool ClosePopupAfterSave { get; set; } = true;
    // Retained for compatibility with older settings.json files.
    public bool ClosePopupOnDeactivate { get; set; } = true;
    public string ThemeMode { get; set; } = "Light";
    public string ThemePreset { get; set; } = ThemePresetTeal;
    public string PopupDefaultMode { get; set; } = PopupModeMini;
    public int? PinnedPopupX { get; set; }
    public int? PinnedPopupY { get; set; }
    public bool HasCompletedOnboarding { get; set; }

    public static string NormalizePopupMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        PopupModeMinimal => PopupModeMinimal,
        PopupModeFull => PopupModeFull,
        _ => PopupModeMini
    };

    public static string NormalizeThemePreset(string? preset) => preset?.Trim().ToLowerInvariant() switch
    {
        "paper" => ThemePresetClaude,
        ThemePresetIris => ThemePresetIris,
        ThemePresetSlate => ThemePresetSlate,
        ThemePresetClaude => ThemePresetClaude,
        ThemePresetOpenAi => ThemePresetOpenAi,
        ThemePresetPrism => ThemePresetPrism,
        _ => ThemePresetTeal
    };
}

public sealed class SpeechSettings
{
    public const string AccentUs = "en-US";
    public const string AccentGb = "en-GB";
    public const string AccentAuto = "auto";

    public string Accent { get; set; } = AccentUs;
    public bool UseOnlineVoice { get; set; }

    public static string NormalizeAccent(string? accent) => accent?.Trim().ToLowerInvariant() switch
    {
        "en-gb" => AccentGb,
        "auto" => AccentAuto,
        _ => AccentUs
    };
}

public sealed class MouseSelectionSettings
{
    public const string Pill = "pill";
    public const string Smart = "smart";
    public const string AutoEnglish = "auto-english";
    public const string AutoAll = "auto-all";
    public const string PillSizeCompact = "compact";
    public const string PillSizeStandard = "standard";
    public const string PillSizeLarge = "large";
    public const string PillOpacitySolid = "solid";
    public const string PillOpacitySubtle = "subtle";

    public bool Enabled { get; set; }
    public string TriggerMode { get; set; } = Pill;
    public List<string> SmartProcesses { get; set; } = [];
    public List<string> PillProcesses { get; set; } = [];
    public bool HoverToShowMini { get; set; } = false;
    public string PillSize { get; set; } = PillSizeStandard;
    public string PillOpacityMode { get; set; } = PillOpacitySolid;

    public static string NormalizeTriggerMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        Smart => Smart,
        AutoEnglish => AutoEnglish,
        AutoAll => AutoAll,
        _ => Pill
    };

    public static string NormalizePillSize(string? size) => size?.Trim().ToLowerInvariant() switch
    {
        PillSizeCompact => PillSizeCompact,
        PillSizeLarge => PillSizeLarge,
        _ => PillSizeStandard
    };

    public static string NormalizePillOpacityMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        PillOpacitySubtle => PillOpacitySubtle,
        _ => PillOpacitySolid
    };

    public List<string> BlacklistedProcesses { get; set; } = new() { "WindowsTerminal", "cmd", "powershell", "pwsh", "mstsc", "obs64" };
}

public sealed class UpdateSettings
{
    public bool AutoCheckOnStartup { get; set; } = true;
    public DateTimeOffset? LastCheckedUtc { get; set; }
    public string? DismissedVersion { get; set; }
}
