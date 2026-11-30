using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using WordCatcher.Core.Models;
using Wpf.Ui.Appearance;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;

namespace WordCatcher.App.Services;

public static class ThemeManager
{
    public const string LightMode = "Light";
    public const string DarkMode = "Dark";
    public const string SystemMode = "System";

    private const string PresetMarkerKey = "__WordCatcherThemePresetOverlay";
    private static readonly Uri LightThemeUri = new("/WordCatcher.App;component/Themes/LightTheme.xaml", UriKind.Relative);
    private static readonly Uri DarkThemeUri = new("/WordCatcher.App;component/Themes/DarkTheme.xaml", UriKind.Relative);
    private static readonly List<WeakReference<FrameworkElement>> RegisteredElements = new();
    private static readonly List<WeakReference<FrameworkElement>> FloatingStyleTargets = new();
    private static readonly Dictionary<(string Preset, bool IsDark), ResourceDictionary> PresetDictionaries = new();

    public static event Action<string, bool>? FloatingStyleChanged;

    public static bool IsDarkActive { get; private set; }
    public static string ActivePreset { get; private set; } = UiSettings.ThemePresetTeal;

    public static string NormalizeMode(string? mode) => mode?.Trim() switch
    {
        var m when string.Equals(m, DarkMode, StringComparison.OrdinalIgnoreCase) => DarkMode,
        var m when string.Equals(m, SystemMode, StringComparison.OrdinalIgnoreCase) => SystemMode,
        _ => LightMode
    };

    public static bool ResolveIsDark(string? themeMode) => NormalizeMode(themeMode) switch
    {
        DarkMode => true,
        SystemMode => IsSystemDarkMode(),
        _ => false
    };

    public static void ApplyTheme(string? themeMode) => ApplyTheme(themeMode, ActivePreset);

    public static void ApplyTheme(string? themeMode, string? themePreset)
    {
        var isDark = ResolveIsDark(themeMode);
        var preset = UiSettings.NormalizeThemePreset(themePreset);
        IsDarkActive = isDark;
        ActivePreset = preset;

        var accent = ResolveAccentColor(isDark);
        var wpfUiTheme = isDark ? ApplicationTheme.Dark : ApplicationTheme.Light;

        var app = Application.Current;
        var canAccessApp = app == null || app.CheckAccess();
        if (canAccessApp)
        {
            try
            {
                ApplicationThemeManager.Apply(wpfUiTheme);
                ApplicationAccentColorManager.Apply(accent, wpfUiTheme, systemGlassColor: false, systemAccentColor: false);
            }
            catch (Exception)
            {
                // Unit tests without a full Application host may skip global WPF-UI theme registration.
            }
        }

        if (app != null && canAccessApp)
        {
            ApplyDictionaryTheme(app.Resources, isDark, ensureTopLevelTheme: true);
        }

        var targets = new HashSet<FrameworkElement>();
        if (app != null && canAccessApp)
        {
            foreach (Window window in app.Windows)
            {
                targets.Add(window);
            }
        }

        for (var i = RegisteredElements.Count - 1; i >= 0; i--)
        {
            if (RegisteredElements[i].TryGetTarget(out var element))
            {
                targets.Add(element);
            }
            else
            {
                RegisteredElements.RemoveAt(i);
            }
        }

        foreach (var target in targets)
        {
            if (!target.CheckAccess())
                continue;

            ApplyDictionaryTheme(target.Resources, isDark, ensureTopLevelTheme: true);
            if (target is Window window)
            {
                WindowBackdrop.SetDarkMode(window, isDark);
            }
            SyncElementSubtree(target, isDark);
        }

        for (var i = FloatingStyleTargets.Count - 1; i >= 0; i--)
        {
            if (FloatingStyleTargets[i].TryGetTarget(out var floatingTarget))
            {
                if (floatingTarget.CheckAccess())
                    ApplyFloatingStyle(floatingTarget);
            }
            else
            {
                FloatingStyleTargets.RemoveAt(i);
            }
        }

        FloatingStyleChanged?.Invoke(ActivePreset, IsDarkActive);
    }

    public static void SyncElementResources(FrameworkElement element)
    {
        RegisterElement(element);
        ApplyDictionaryTheme(element.Resources, IsDarkActive, ensureTopLevelTheme: true);
        if (IsFloatingStyleTarget(element))
        {
            ApplyFloatingStyle(element);
        }
    }

    public static void RegisterFloatingStyleTarget(FrameworkElement element)
    {
        for (var i = FloatingStyleTargets.Count - 1; i >= 0; i--)
        {
            if (!FloatingStyleTargets[i].TryGetTarget(out var existing))
            {
                FloatingStyleTargets.RemoveAt(i);
            }
            else if (ReferenceEquals(existing, element))
            {
                ApplyFloatingStyle(element);
                return;
            }
        }

        FloatingStyleTargets.Add(new WeakReference<FrameworkElement>(element));
        ApplyFloatingStyle(element);
    }

    public static void ApplyFloatingStyle(FrameworkElement element)
    {
        var merged = element.Resources.MergedDictionaries;
        for (var i = merged.Count - 1; i >= 0; i--)
        {
            if (merged[i].Contains(PresetMarkerKey))
            {
                merged.RemoveAt(i);
            }
        }

        merged.Add(GetFloatingPresetDictionary(ActivePreset, IsDarkActive));
    }

    private static bool IsFloatingStyleTarget(FrameworkElement element)
    {
        for (var i = FloatingStyleTargets.Count - 1; i >= 0; i--)
        {
            if (!FloatingStyleTargets[i].TryGetTarget(out var existing))
                FloatingStyleTargets.RemoveAt(i);
            else if (ReferenceEquals(existing, element))
                return true;
        }
        return false;
    }

    private static void RegisterElement(FrameworkElement element)
    {
        for (var i = RegisteredElements.Count - 1; i >= 0; i--)
        {
            if (!RegisteredElements[i].TryGetTarget(out var existing))
            {
                RegisteredElements.RemoveAt(i);
            }
            else if (ReferenceEquals(existing, element))
            {
                return;
            }
        }

        RegisteredElements.Add(new WeakReference<FrameworkElement>(element));
    }

    private static void SyncElementSubtree(DependencyObject root, bool isDark)
    {
        if (root is FrameworkElement fe && fe is not Window)
            ApplyDictionaryTheme(fe.Resources, isDark);

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            SyncElementSubtree(VisualTreeHelper.GetChild(root, i), isDark);
        }
    }

    private static void ApplyDictionaryTheme(ResourceDictionary dictionary, bool isDark, bool ensureTopLevelTheme = false)
    {
        if (dictionary == null) return;

        var targetTheme = isDark ? ApplicationTheme.Dark : ApplicationTheme.Light;
        var targetUri = isDark ? DarkThemeUri : LightThemeUri;
        var hasDirectThemeDictionary = false;
        for (var i = dictionary.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            if (dictionary.MergedDictionaries[i].Contains(PresetMarkerKey))
            {
                dictionary.MergedDictionaries.RemoveAt(i);
            }
        }

        for (var i = 0; i < dictionary.MergedDictionaries.Count; i++)
        {
            var merged = dictionary.MergedDictionaries[i];
            if (merged is Wpf.Ui.Markup.ThemesDictionary themesDict)
            {
                var themeFile = isDark ? "Dark.xaml" : "Light.xaml";
                if (themesDict.Source?.OriginalString?.EndsWith(themeFile, StringComparison.OrdinalIgnoreCase) != true)
                {
                    themesDict.Theme = targetTheme;
                }
            }
            else if (IsThemeDictionary(merged))
            {
                hasDirectThemeDictionary = true;
                if (!string.Equals(merged.Source?.OriginalString, targetUri.OriginalString, StringComparison.OrdinalIgnoreCase))
                {
                    dictionary.MergedDictionaries[i] = new ResourceDictionary { Source = targetUri };
                }
            }
            else
            {
                ApplyDictionaryTheme(merged, isDark);
            }
        }

        if (ensureTopLevelTheme && !hasDirectThemeDictionary)
        {
            dictionary.MergedDictionaries.Add(new ResourceDictionary { Source = targetUri });
        }
    }

    private static Color ResolveAccentColor(bool isDark) => isDark
        ? Color.FromRgb(45, 212, 191)
        : Color.FromRgb(15, 118, 110);

    private static ResourceDictionary GetFloatingPresetDictionary(string preset, bool isDark)
    {
        var key = (preset, isDark);
        if (PresetDictionaries.TryGetValue(key, out var cached))
            return cached;

        var dict = new ResourceDictionary { [PresetMarkerKey] = true };
        var palette = (preset, isDark) switch
        {
            (UiSettings.ThemePresetIris, false) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#FCF9FF"),
                ("SubtleSurfaceBrush", "#F3EEFF"),
                ("BorderBrush", "#DDD3F8"),
                ("SurfaceStrokeBrush", "#E7DFFB"),
                ("ControlBorderBrush", "#CDC0F3"),
                ("TextPrimaryBrush", "#1E1930"),
                ("TextSecondaryBrush", "#595073"),
                ("TextMutedBrush", "#7D7399"),
                ("AccentBrush", "#6D28D9"),
                ("AccentHoverBrush", "#5B21B6"),
                ("AccentPressedBrush", "#4C1D95"),
                ("OnAccentBrush", "#FFFFFF"),
                ("AccentSubtleBrush", "#EDE6FF"),
                ("FocusBrush", "#6D28D9"),
                ("HoverSurfaceBrush", "#ECE4FF"),
                ("SelectedSurfaceBrush", "#E4D9FF"),
                ("CardBackground", "#FCF9FF"),
                ("CardBorderBrush", "#DDD3F8"),
                ("AccentButtonBackground", "#6D28D9"),
                ("AccentButtonBackgroundPointerOver", "#5B21B6"),
                ("AccentButtonBackgroundPressed", "#4C1D95"),
                ("AccentButtonForeground", "#FFFFFF"),
                ("AccentButtonForegroundPointerOver", "#FFFFFF"),
                ("AccentButtonForegroundPressed", "#FFFFFF")
            },
            (UiSettings.ThemePresetIris, true) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#1D192B"),
                ("SubtleSurfaceBrush", "#252038"),
                ("BorderBrush", "#383052"),
                ("SurfaceStrokeBrush", "#2F2845"),
                ("ControlBorderBrush", "#4B416E"),
                ("TextPrimaryBrush", "#F3EFFC"),
                ("TextSecondaryBrush", "#C3B9DF"),
                ("TextMutedBrush", "#9085B2"),
                ("AccentBrush", "#A78BFA"),
                ("AccentHoverBrush", "#B79FFB"),
                ("AccentPressedBrush", "#8B5CF6"),
                ("OnAccentBrush", "#160D29"),
                ("AccentSubtleBrush", "#2F244D"),
                ("FocusBrush", "#C4B5FD"),
                ("HoverSurfaceBrush", "#2D2643"),
                ("SelectedSurfaceBrush", "#362D52"),
                ("CardBackground", "#1D192B"),
                ("CardBorderBrush", "#383052"),
                ("AccentButtonBackground", "#A78BFA"),
                ("AccentButtonBackgroundPointerOver", "#B79FFB"),
                ("AccentButtonBackgroundPressed", "#8B5CF6"),
                ("AccentButtonForeground", "#160D29"),
                ("AccentButtonForegroundPointerOver", "#160D29"),
                ("AccentButtonForegroundPressed", "#160D29")
            },
            (UiSettings.ThemePresetSlate, false) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#FFFFFF"),
                ("SubtleSurfaceBrush", "#ECEFF4"),
                ("BorderBrush", "#DFE4EC"),
                ("SurfaceStrokeBrush", "#D8DEE8"),
                ("ControlBorderBrush", "#C7D0DD"),
                ("TextPrimaryBrush", "#181C24"),
                ("TextSecondaryBrush", "#555F70"),
                ("TextMutedBrush", "#7C8798"),
                ("AccentBrush", "#475569"),
                ("AccentHoverBrush", "#334155"),
                ("AccentPressedBrush", "#1E293B"),
                ("OnAccentBrush", "#FFFFFF"),
                ("AccentSubtleBrush", "#E8EDF4"),
                ("FocusBrush", "#475569"),
                ("HoverSurfaceBrush", "#E7ECF2"),
                ("SelectedSurfaceBrush", "#E2E8F0"),
                ("CardBackground", "#FFFFFF"),
                ("CardBorderBrush", "#DFE4EC"),
                ("AccentButtonBackground", "#475569"),
                ("AccentButtonBackgroundPointerOver", "#334155"),
                ("AccentButtonBackgroundPressed", "#1E293B"),
                ("AccentButtonForeground", "#FFFFFF"),
                ("AccentButtonForegroundPointerOver", "#FFFFFF"),
                ("AccentButtonForegroundPressed", "#FFFFFF")
            },
            (UiSettings.ThemePresetSlate, true) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#252931"),
                ("SubtleSurfaceBrush", "#2D323C"),
                ("BorderBrush", "#383E4A"),
                ("SurfaceStrokeBrush", "#323844"),
                ("ControlBorderBrush", "#485060"),
                ("TextPrimaryBrush", "#EFF2F7"),
                ("TextSecondaryBrush", "#A5AEBE"),
                ("TextMutedBrush", "#778194"),
                ("AccentBrush", "#94A3B8"),
                ("AccentHoverBrush", "#CBD5E1"),
                ("AccentPressedBrush", "#64748B"),
                ("OnAccentBrush", "#0F172A"),
                ("AccentSubtleBrush", "#283241"),
                ("FocusBrush", "#CBD5E1"),
                ("HoverSurfaceBrush", "#303642"),
                ("SelectedSurfaceBrush", "#2E3746"),
                ("CardBackground", "#252931"),
                ("CardBorderBrush", "#383E4A"),
                ("AccentButtonBackground", "#94A3B8"),
                ("AccentButtonBackgroundPointerOver", "#CBD5E1"),
                ("AccentButtonBackgroundPressed", "#64748B"),
                ("AccentButtonForeground", "#0F172A"),
                ("AccentButtonForegroundPointerOver", "#0F172A"),
                ("AccentButtonForegroundPressed", "#0F172A")
            },
            (UiSettings.ThemePresetClaude, false) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#FAF9F5"),
                ("SubtleSurfaceBrush", "#F5F0E8"),
                ("BorderBrush", "#DAD9D4"),
                ("SurfaceStrokeBrush", "#EBE6DF"),
                ("ControlBorderBrush", "#DAD9D4"),
                ("TextPrimaryBrush", "#252523"),
                ("TextSecondaryBrush", "#6C6A64"),
                ("TextMutedBrush", "#83827D"),
                ("AccentBrush", "#C96442"),
                ("AccentHoverBrush", "#B45636"),
                ("AccentPressedBrush", "#9C472B"),
                ("OnAccentBrush", "#FFFFFF"),
                ("AccentSubtleBrush", "#F6E7E1"),
                ("FocusBrush", "#C96442"),
                ("HoverSurfaceBrush", "#EFEAE0"),
                ("SelectedSurfaceBrush", "#EAE3D7"),
                ("CardBackground", "#FAF9F5"),
                ("CardBorderBrush", "#DAD9D4"),
                ("AccentButtonBackground", "#C96442"),
                ("AccentButtonBackgroundPointerOver", "#B45636"),
                ("AccentButtonBackgroundPressed", "#9C472B"),
                ("AccentButtonForeground", "#FFFFFF"),
                ("AccentButtonForegroundPointerOver", "#FFFFFF"),
                ("AccentButtonForegroundPressed", "#FFFFFF")
            },
            (UiSettings.ThemePresetClaude, true) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#262624"),
                ("SubtleSurfaceBrush", "#2B2A27"),
                ("BorderBrush", "#3E3E38"),
                ("SurfaceStrokeBrush", "#33332E"),
                ("ControlBorderBrush", "#4C4B44"),
                ("TextPrimaryBrush", "#F4F3EE"),
                ("TextSecondaryBrush", "#B7B5A9"),
                ("TextMutedBrush", "#8C8A80"),
                ("AccentBrush", "#D97757"),
                ("AccentHoverBrush", "#E58868"),
                ("AccentPressedBrush", "#C46344"),
                ("OnAccentBrush", "#FFFFFF"),
                ("AccentSubtleBrush", "#3D2922"),
                ("FocusBrush", "#D97757"),
                ("HoverSurfaceBrush", "#32312D"),
                ("SelectedSurfaceBrush", "#3A3833"),
                ("CardBackground", "#262624"),
                ("CardBorderBrush", "#3E3E38"),
                ("AccentButtonBackground", "#D97757"),
                ("AccentButtonBackgroundPointerOver", "#E58868"),
                ("AccentButtonBackgroundPressed", "#C46344"),
                ("AccentButtonForeground", "#FFFFFF"),
                ("AccentButtonForegroundPointerOver", "#FFFFFF"),
                ("AccentButtonForegroundPressed", "#FFFFFF")
            },
            (UiSettings.ThemePresetOpenAi, false) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#FFFFFF"),
                ("SubtleSurfaceBrush", "#F9F9F9"),
                ("BorderBrush", "#E5E5E5"),
                ("SurfaceStrokeBrush", "#EDEDED"),
                ("ControlBorderBrush", "#D9D9D9"),
                ("TextPrimaryBrush", "#0D0D0D"),
                ("TextSecondaryBrush", "#5D5D5D"),
                ("TextMutedBrush", "#8F8F8F"),
                ("AccentBrush", "#0D0D0D"),
                ("AccentHoverBrush", "#303030"),
                ("AccentPressedBrush", "#404040"),
                ("OnAccentBrush", "#FFFFFF"),
                ("AccentSubtleBrush", "#F3F3F3"),
                ("FocusBrush", "#0285FF"),
                ("HoverSurfaceBrush", "#F3F3F3"),
                ("SelectedSurfaceBrush", "#EDEDED"),
                ("CardBackground", "#FFFFFF"),
                ("CardBorderBrush", "#E5E5E5"),
                ("AccentButtonBackground", "#0D0D0D"),
                ("AccentButtonBackgroundPointerOver", "#303030"),
                ("AccentButtonBackgroundPressed", "#404040"),
                ("AccentButtonForeground", "#FFFFFF"),
                ("AccentButtonForegroundPointerOver", "#FFFFFF"),
                ("AccentButtonForegroundPressed", "#FFFFFF")
            },
            (UiSettings.ThemePresetOpenAi, true) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#0D0D0D"),
                ("SubtleSurfaceBrush", "#161616"),
                ("BorderBrush", "#2A2A2A"),
                ("SurfaceStrokeBrush", "#212121"),
                ("ControlBorderBrush", "#383838"),
                ("TextPrimaryBrush", "#FFFFFF"),
                ("TextSecondaryBrush", "#AFAFAF"),
                ("TextMutedBrush", "#767676"),
                ("AccentBrush", "#FFFFFF"),
                ("AccentHoverBrush", "#DCDCDC"),
                ("AccentPressedBrush", "#C4C4C4"),
                ("OnAccentBrush", "#0D0D0D"),
                ("AccentSubtleBrush", "#1E1E1E"),
                ("FocusBrush", "#339CFF"),
                ("HoverSurfaceBrush", "#1C1C1C"),
                ("SelectedSurfaceBrush", "#252525"),
                ("CardBackground", "#0D0D0D"),
                ("CardBorderBrush", "#2A2A2A"),
                ("AccentButtonBackground", "#FFFFFF"),
                ("AccentButtonBackgroundPointerOver", "#DCDCDC"),
                ("AccentButtonBackgroundPressed", "#C4C4C4"),
                ("AccentButtonForeground", "#0D0D0D"),
                ("AccentButtonForegroundPointerOver", "#0D0D0D"),
                ("AccentButtonForegroundPressed", "#0D0D0D")
            },
            (UiSettings.ThemePresetPrism, false) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#FAFBFF"),
                ("SubtleSurfaceBrush", "#EFF3FC"),
                ("BorderBrush", "#00000000"),
                ("SurfaceStrokeBrush", "#E2E8F5"),
                ("ControlBorderBrush", "#CBD7EE"),
                ("TextPrimaryBrush", "#1F1F1F"),
                ("TextSecondaryBrush", "#444746"),
                ("TextMutedBrush", "#747775"),
                ("AccentBrush", "#0B57D0"),
                ("AccentHoverBrush", "#0842A0"),
                ("AccentPressedBrush", "#062E6F"),
                ("OnAccentBrush", "#FFFFFF"),
                ("AccentSubtleBrush", "#D3E3FD"),
                ("FocusBrush", "#0B57D0"),
                ("HoverSurfaceBrush", "#E8EEF9"),
                ("SelectedSurfaceBrush", "#DCE6F9"),
                ("CardBackground", "#FAFBFF"),
                ("CardBorderBrush", "#00000000"),
                ("AccentButtonBackground", "#0B57D0"),
                ("AccentButtonBackgroundPointerOver", "#0842A0"),
                ("AccentButtonBackgroundPressed", "#062E6F"),
                ("AccentButtonForeground", "#FFFFFF"),
                ("AccentButtonForegroundPointerOver", "#FFFFFF"),
                ("AccentButtonForegroundPressed", "#FFFFFF")
            },
            (UiSettings.ThemePresetPrism, true) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#1E1F22"),
                ("SubtleSurfaceBrush", "#272930"),
                ("BorderBrush", "#00000000"),
                ("SurfaceStrokeBrush", "#2D3038"),
                ("ControlBorderBrush", "#3A3E4A"),
                ("TextPrimaryBrush", "#E3E3E3"),
                ("TextSecondaryBrush", "#C4C7C5"),
                ("TextMutedBrush", "#8E918F"),
                ("AccentBrush", "#A8C7FA"),
                ("AccentHoverBrush", "#C2D8FC"),
                ("AccentPressedBrush", "#8AB4F8"),
                ("OnAccentBrush", "#062E6F"),
                ("AccentSubtleBrush", "#1B355B"),
                ("FocusBrush", "#A8C7FA"),
                ("HoverSurfaceBrush", "#2C2F38"),
                ("SelectedSurfaceBrush", "#24344D"),
                ("CardBackground", "#1E1F22"),
                ("CardBorderBrush", "#00000000"),
                ("AccentButtonBackground", "#A8C7FA"),
                ("AccentButtonBackgroundPointerOver", "#C2D8FC"),
                ("AccentButtonBackgroundPressed", "#8AB4F8"),
                ("AccentButtonForeground", "#062E6F"),
                ("AccentButtonForegroundPointerOver", "#062E6F"),
                ("AccentButtonForegroundPressed", "#062E6F")
            },
            (_, false) => new (string Key, string Hex)[]
            {
                ("AccentBrush", "#0F766E"),
                ("AccentSubtleBrush", "#E6F4F1"),
                ("AccentButtonBackground", "#0F766E"),
                ("AccentButtonForeground", "#FFFFFF")
            },
            _ => new (string Key, string Hex)[]
            {
                ("AccentBrush", "#2DD4BF"),
                ("AccentSubtleBrush", "#11322E"),
                ("AccentButtonBackground", "#2DD4BF"),
                ("AccentButtonForeground", "#07231F")
            }
        };

        foreach (var (brushKey, hex) in palette)
        {
            dict[brushKey] = CreateFrozenBrush(hex);
        }

        ApplyPresetStructuralTokens(dict, preset, isDark);

        PresetDictionaries[key] = dict;
        return dict;
    }

    private static void ApplyPresetStructuralTokens(ResourceDictionary dict, string preset, bool isDark)
    {
        switch (preset)
        {
            case UiSettings.ThemePresetIris:
                dict["HeadwordFontFamily"] = new FontFamily("Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI");
                dict["PhoneticFontFamily"] = new FontFamily("Segoe UI Variable Text, Segoe UI, Lucida Sans Unicode");
                dict["PopupCardCornerRadius"] = new CornerRadius(10);
                dict["PopupMinimalCornerRadius"] = new CornerRadius(8);
                dict["PopupCardBorderThickness"] = new Thickness(1);
                dict["PopupTopAccentHeight"] = 2.0;
                dict["PopupCardShadowBlur"] = 22.0;
                dict["PopupCardShadowOpacity"] = isDark ? 0.36 : 0.14;
                dict["PopupCardPadding"] = new Thickness(14, 11, 14, 11);
                dict["QuoteBoxPadding"] = new Thickness(11, 8, 11, 8);
                dict["MemoryHookPadding"] = new Thickness(11, 8, 11, 8);

                dict["PosBadgeBackground"] = CreateFrozenBrush(isDark ? "#2F244D" : "#EDE6FF");
                dict["PosBadgeBorderBrush"] = CreateFrozenBrush(isDark ? "#524184" : "#CBB8FA");
                dict["PosBadgeBorderThickness"] = new Thickness(1);
                dict["PosBadgeCornerRadius"] = new CornerRadius(6);
                dict["PosBadgeForeground"] = CreateFrozenBrush(isDark ? "#C4B5FD" : "#6D28D9");

                dict["QuoteBoxBackground"] = CreateFrozenBrush(isDark ? "#252038" : "#F5F1FF");
                dict["QuoteBoxBorderBrush"] = CreateFrozenBrush(isDark ? "#433863" : "#DDD3F8");
                dict["QuoteBoxBorderThickness"] = new Thickness(1);
                dict["QuoteBoxCornerRadius"] = new CornerRadius(8);

                dict["MemoryHookBackground"] = CreateFrozenBrush(isDark ? "#281F44" : "#EFE8FF");
                dict["MemoryHookBorderBrush"] = CreateFrozenBrush(isDark ? "#8B5CF6" : "#7C3AED");
                dict["MemoryHookForeground"] = CreateFrozenBrush(isDark ? "#DDD6FE" : "#4C1D95");
                dict["MemoryHookCornerRadius"] = new CornerRadius(0, 8, 8, 0);
                dict["MemoryHookBorderThickness"] = new Thickness(3, 0, 0, 0);
                dict["ThemeButtonCornerRadius"] = new CornerRadius(8);

                dict["PillCornerRadiusRatio"] = 0.38;
                dict["PillBorderThickness"] = new Thickness(1);
                dict["PillShadowBlur"] = 16.0;
                dict["PillShadowOpacity"] = isDark ? 0.36 : 0.16;
                dict["PillEmblemBrush"] = CreateFrozenBrush(isDark ? "#C4B5FD" : "#6D28D9");
                dict["PillBracketBrush"] = CreateFrozenBrush("#9F8FEF");
                break;

            case UiSettings.ThemePresetSlate:
                dict["HeadwordFontFamily"] = new FontFamily("Bahnschrift, Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI");
                dict["PhoneticFontFamily"] = new FontFamily("Consolas, Cascadia Mono, Segoe UI");
                dict["PopupCardCornerRadius"] = new CornerRadius(14);
                dict["PopupMinimalCornerRadius"] = new CornerRadius(12);
                dict["PopupCardBorderThickness"] = new Thickness(1.5);
                dict["PopupTopAccentHeight"] = 0.0;
                dict["PopupCardShadowBlur"] = 26.0;
                dict["PopupCardShadowOpacity"] = isDark ? 0.40 : 0.22;
                dict["PopupCardPadding"] = new Thickness(14, 11, 14, 11);
                dict["QuoteBoxPadding"] = new Thickness(11, 9, 11, 9);
                dict["MemoryHookPadding"] = new Thickness(11, 9, 11, 9);

                dict["PosBadgeBackground"] = CreateFrozenBrush(isDark ? "#283548" : "#E2E8F0");
                dict["PosBadgeBorderBrush"] = Brushes.Transparent;
                dict["PosBadgeBorderThickness"] = new Thickness(0);
                dict["PosBadgeCornerRadius"] = new CornerRadius(10);
                dict["PosBadgeForeground"] = CreateFrozenBrush(isDark ? "#CBD5E1" : "#334155");

                dict["QuoteBoxBackground"] = CreateFrozenBrush(isDark ? "#1B222E" : "#EAEFF5");
                dict["QuoteBoxBorderBrush"] = CreateFrozenBrush(isDark ? "#334155" : "#D0D8E4");
                dict["QuoteBoxBorderThickness"] = new Thickness(1);
                dict["QuoteBoxCornerRadius"] = new CornerRadius(10);

                dict["MemoryHookBackground"] = CreateFrozenBrush(isDark ? "#1E2633" : "#EEF2F7");
                dict["MemoryHookBorderBrush"] = CreateFrozenBrush(isDark ? "#334155" : "#CBD5E1");
                dict["MemoryHookForeground"] = CreateFrozenBrush(isDark ? "#CBD5E1" : "#334155");
                dict["MemoryHookCornerRadius"] = new CornerRadius(10);
                dict["MemoryHookBorderThickness"] = new Thickness(1);
                dict["ThemeButtonCornerRadius"] = new CornerRadius(12);

                dict["PillCornerRadiusRatio"] = 0.36;
                dict["PillBorderThickness"] = new Thickness(1.5);
                dict["PillShadowBlur"] = 18.0;
                dict["PillShadowOpacity"] = isDark ? 0.36 : 0.20;
                dict["PillEmblemBrush"] = CreateFrozenBrush(isDark ? "#CBD5E1" : "#334155");
                dict["PillBracketBrush"] = CreateFrozenBrush("#64748B");
                break;

            case UiSettings.ThemePresetClaude:
                dict["HeadwordFontFamily"] = new FontFamily("Georgia, Cambria, Times New Roman, Microsoft YaHei UI");
                dict["PhoneticFontFamily"] = new FontFamily("Cambria, Georgia, Segoe UI");
                dict["PopupCardCornerRadius"] = new CornerRadius(8);
                dict["PopupMinimalCornerRadius"] = new CornerRadius(7);
                dict["PopupCardBorderThickness"] = new Thickness(1);
                dict["PopupTopAccentHeight"] = 3.0;
                dict["PopupCardShadowBlur"] = 14.0;
                dict["PopupCardShadowOpacity"] = isDark ? 0.34 : 0.09;
                dict["PopupCardPadding"] = new Thickness(17, 14, 17, 14);
                dict["QuoteBoxPadding"] = new Thickness(12, 9, 12, 9);
                dict["MemoryHookPadding"] = new Thickness(13, 10, 13, 10);

                dict["PosBadgeBackground"] = CreateFrozenBrush(isDark ? "#3D2922" : "#F6E7E1");
                dict["PosBadgeBorderBrush"] = CreateFrozenBrush(isDark ? "#623F33" : "#E7C8BC");
                dict["PosBadgeBorderThickness"] = new Thickness(1);
                dict["PosBadgeCornerRadius"] = new CornerRadius(3);
                dict["PosBadgeForeground"] = CreateFrozenBrush(isDark ? "#D97757" : "#C96442");

                dict["QuoteBoxBackground"] = Brushes.Transparent;
                dict["QuoteBoxBorderBrush"] = CreateFrozenBrush(isDark ? "#D97757" : "#C96442");
                dict["QuoteBoxBorderThickness"] = new Thickness(2.5, 0, 0, 0);
                dict["QuoteBoxCornerRadius"] = new CornerRadius(0);

                dict["MemoryHookBackground"] = CreateFrozenBrush(isDark ? "#2B2A27" : "#F5F0E8");
                dict["MemoryHookBorderBrush"] = CreateFrozenBrush(isDark ? "#3E3E38" : "#DFD8CE");
                dict["MemoryHookForeground"] = CreateFrozenBrush(isDark ? "#E5A993" : "#6C4636");
                dict["MemoryHookCornerRadius"] = new CornerRadius(6);
                dict["MemoryHookBorderThickness"] = new Thickness(1);
                dict["ThemeButtonCornerRadius"] = new CornerRadius(6);

                dict["PillCornerRadiusRatio"] = 0.25;
                dict["PillBorderThickness"] = new Thickness(1);
                dict["PillShadowBlur"] = 12.0;
                dict["PillShadowOpacity"] = isDark ? 0.32 : 0.11;
                dict["PillEmblemBrush"] = CreateFrozenBrush(isDark ? "#D97757" : "#C96442");
                dict["PillBracketBrush"] = CreateFrozenBrush("#83827D");
                break;

            case UiSettings.ThemePresetOpenAi:
                dict["HeadwordFontFamily"] = new FontFamily("Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI");
                dict["PhoneticFontFamily"] = new FontFamily("Consolas, Cascadia Mono, Segoe UI");
                dict["PopupCardCornerRadius"] = new CornerRadius(16);
                dict["PopupMinimalCornerRadius"] = new CornerRadius(13);
                dict["PopupCardBorderThickness"] = new Thickness(0.75);
                dict["PopupTopAccentHeight"] = 0.0;
                dict["PopupCardShadowBlur"] = 18.0;
                dict["PopupCardShadowOpacity"] = isDark ? 0.44 : 0.10;
                dict["PopupCardPadding"] = new Thickness(12, 9, 12, 9);
                dict["QuoteBoxPadding"] = new Thickness(9, 7, 9, 7);
                dict["MemoryHookPadding"] = new Thickness(9, 7, 9, 7);

                dict["PosBadgeBackground"] = CreateFrozenBrush(isDark ? "#1E1E1E" : "#F3F3F3");
                dict["PosBadgeBorderBrush"] = CreateFrozenBrush(isDark ? "#2E2E2E" : "#E2E2E2");
                dict["PosBadgeBorderThickness"] = new Thickness(0.75);
                dict["PosBadgeCornerRadius"] = new CornerRadius(6);
                dict["PosBadgeForeground"] = CreateFrozenBrush(isDark ? "#D4D4D4" : "#444444");

                dict["QuoteBoxBackground"] = CreateFrozenBrush(isDark ? "#161616" : "#F9F9F9");
                dict["QuoteBoxBorderBrush"] = CreateFrozenBrush(isDark ? "#2A2A2A" : "#E5E5E5");
                dict["QuoteBoxBorderThickness"] = new Thickness(0.75);
                dict["QuoteBoxCornerRadius"] = new CornerRadius(8);

                dict["MemoryHookBackground"] = CreateFrozenBrush(isDark ? "#161616" : "#F9F9F9");
                dict["MemoryHookBorderBrush"] = CreateFrozenBrush(isDark ? "#2A2A2A" : "#E5E5E5");
                dict["MemoryHookForeground"] = CreateFrozenBrush(isDark ? "#D4D4D4" : "#3D3D3D");
                dict["MemoryHookCornerRadius"] = new CornerRadius(8);
                dict["MemoryHookBorderThickness"] = new Thickness(0.75);
                dict["ThemeButtonCornerRadius"] = new CornerRadius(14);

                dict["PillCornerRadiusRatio"] = 0.50;
                dict["PillBorderThickness"] = new Thickness(0.75);
                dict["PillShadowBlur"] = 14.0;
                dict["PillShadowOpacity"] = isDark ? 0.38 : 0.10;
                dict["PillEmblemBrush"] = CreateFrozenBrush(isDark ? "#FFFFFF" : "#0D0D0D");
                dict["PillBracketBrush"] = CreateFrozenBrush("#8F8F8F");
                break;

            case UiSettings.ThemePresetPrism:
                dict["HeadwordFontFamily"] = new FontFamily("Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI");
                dict["PhoneticFontFamily"] = new FontFamily("Segoe UI Variable Text, Segoe UI");
                dict["PopupCardCornerRadius"] = new CornerRadius(18);
                dict["PopupMinimalCornerRadius"] = new CornerRadius(15);
                dict["PopupCardBorderThickness"] = new Thickness(0);
                dict["PopupTopAccentHeight"] = 0.0;
                dict["PopupCardShadowBlur"] = 28.0;
                dict["PopupCardShadowOpacity"] = isDark ? 0.46 : 0.15;
                dict["PopupCardPadding"] = new Thickness(17, 14, 17, 14);
                dict["QuoteBoxPadding"] = new Thickness(12, 10, 12, 10);
                dict["MemoryHookPadding"] = new Thickness(12, 10, 12, 10);

                dict["PosBadgeBackground"] = CreateFrozenBrush(isDark ? "#1B355B" : "#D3E3FD");
                dict["PosBadgeBorderBrush"] = Brushes.Transparent;
                dict["PosBadgeBorderThickness"] = new Thickness(0);
                dict["PosBadgeCornerRadius"] = new CornerRadius(12);
                dict["PosBadgeForeground"] = CreateFrozenBrush(isDark ? "#A8C7FA" : "#0B57D0");

                dict["QuoteBoxBackground"] = CreateFrozenBrush(isDark ? "#272930" : "#EFF3FC");
                dict["QuoteBoxBorderBrush"] = Brushes.Transparent;
                dict["QuoteBoxBorderThickness"] = new Thickness(0);
                dict["QuoteBoxCornerRadius"] = new CornerRadius(12);

                dict["MemoryHookBackground"] = CreateFrozenBrush(isDark ? "#272B38" : "#E8EEFA");
                dict["MemoryHookBorderBrush"] = Brushes.Transparent;
                dict["MemoryHookForeground"] = CreateFrozenBrush(isDark ? "#93C5FD" : "#1D4ED8");
                dict["MemoryHookCornerRadius"] = new CornerRadius(12);
                dict["MemoryHookBorderThickness"] = new Thickness(0);
                dict["ThemeButtonCornerRadius"] = new CornerRadius(16);

                dict["PillCornerRadiusRatio"] = 0.50;
                dict["PillBorderThickness"] = new Thickness(0);
                dict["PillShadowBlur"] = 20.0;
                dict["PillShadowOpacity"] = isDark ? 0.42 : 0.18;
                dict["PillEmblemBrush"] = CreateFrozenBrush(isDark ? "#A8C7FA" : "#0B57D0");
                dict["PillBracketBrush"] = CreateFrozenBrush("#699BF7");
                break;

            default: // ThemePresetTeal (Fluent 原生)
                dict["HeadwordFontFamily"] = new FontFamily("Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI");
                dict["PhoneticFontFamily"] = new FontFamily("Segoe UI Variable Text, Segoe UI, Lucida Sans Unicode");
                dict["PopupCardCornerRadius"] = new CornerRadius(12);
                dict["PopupMinimalCornerRadius"] = new CornerRadius(10);
                dict["PopupCardBorderThickness"] = new Thickness(1);
                dict["PopupTopAccentHeight"] = 0.0;
                dict["PopupCardShadowBlur"] = 20.0;
                dict["PopupCardShadowOpacity"] = isDark ? 0.32 : 0.16;
                dict["PopupCardPadding"] = new Thickness(14, 11, 14, 11);
                dict["QuoteBoxPadding"] = new Thickness(11, 9, 11, 9);
                dict["MemoryHookPadding"] = new Thickness(11, 9, 11, 9);

                dict["PosBadgeBackground"] = CreateFrozenBrush(isDark ? "#11322E" : "#E6F4F1");
                dict["PosBadgeBorderBrush"] = CreateFrozenBrush(isDark ? "#1F4E46" : "#B7E4DA");
                dict["PosBadgeBorderThickness"] = new Thickness(1);
                dict["PosBadgeCornerRadius"] = new CornerRadius(4);
                dict["PosBadgeForeground"] = CreateFrozenBrush(isDark ? "#2DD4BF" : "#0F766E");

                dict["QuoteBoxBackground"] = CreateFrozenBrush(isDark ? "#1D2222" : "#F5F7F7");
                dict["QuoteBoxBorderBrush"] = CreateFrozenBrush(isDark ? "#2D3535" : "#DCE3E3");
                dict["QuoteBoxBorderThickness"] = new Thickness(1);
                dict["QuoteBoxCornerRadius"] = new CornerRadius(8);

                dict["MemoryHookBackground"] = CreateFrozenBrush(isDark ? "#2E2312" : "#FEF6E7");
                dict["MemoryHookBorderBrush"] = CreateFrozenBrush(isDark ? "#F59E0B" : "#D97706");
                dict["MemoryHookForeground"] = CreateFrozenBrush(isDark ? "#FCD34D" : "#92400E");
                dict["MemoryHookCornerRadius"] = new CornerRadius(0, 8, 8, 0);
                dict["MemoryHookBorderThickness"] = new Thickness(3, 0, 0, 0);
                dict["ThemeButtonCornerRadius"] = new CornerRadius(6);

                dict["PillCornerRadiusRatio"] = 0.31;
                dict["PillBorderThickness"] = new Thickness(1);
                dict["PillShadowBlur"] = 14.0;
                dict["PillShadowOpacity"] = isDark ? 0.30 : 0.14;
                dict["PillEmblemBrush"] = CreateFrozenBrush(isDark ? "#2DD4BF" : "#0F766E");
                dict["PillBracketBrush"] = CreateFrozenBrush("#E59A2B");
                break;
        }
    }

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static bool IsThemeDictionary(ResourceDictionary dictionary)
    {
        var source = dictionary.Source?.OriginalString;
        if (string.IsNullOrEmpty(source)) return false;
        return source.EndsWith("Themes/LightTheme.xaml", StringComparison.OrdinalIgnoreCase)
            || source.EndsWith("Themes/DarkTheme.xaml", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
                return value == 0;
        }
        catch (Exception) { }
        return false;
    }
}
