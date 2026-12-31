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
            (UiSettings.ThemePresetPrism, false) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#FAFBFD"),
                ("SubtleSurfaceBrush", "#EFF3FA"),
                ("BorderBrush", "#E3E9F4"),
                ("SurfaceStrokeBrush", "#E6ECF6"),
                ("ControlBorderBrush", "#CBD6EA"),
                ("TextPrimaryBrush", "#18202C"),
                ("TextSecondaryBrush", "#4E5A6B"),
                ("TextMutedBrush", "#7C889A"),
                ("AccentBrush", "#1A5FD0"),
                ("AccentHoverBrush", "#154EB0"),
                ("AccentPressedBrush", "#103E8F"),
                ("OnAccentBrush", "#FFFFFF"),
                ("AccentSubtleBrush", "#E3EDFD"),
                ("FocusBrush", "#1A5FD0"),
                ("HoverSurfaceBrush", "#E9EFFA"),
                ("SelectedSurfaceBrush", "#DCE7FA"),
                ("CardBackground", "#FAFBFD"),
                ("CardBorderBrush", "#00000000"),
                ("AccentButtonBackground", "#1A5FD0"),
                ("AccentButtonBackgroundPointerOver", "#154EB0"),
                ("AccentButtonBackgroundPressed", "#103E8F"),
                ("AccentButtonForeground", "#FFFFFF"),
                ("AccentButtonForegroundPointerOver", "#FFFFFF"),
                ("AccentButtonForegroundPressed", "#FFFFFF")
            },
            (UiSettings.ThemePresetPrism, true) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#1D2026"),
                ("SubtleSurfaceBrush", "#252A33"),
                ("BorderBrush", "#2E3440"),
                ("SurfaceStrokeBrush", "#2C323E"),
                ("ControlBorderBrush", "#3A4150"),
                ("TextPrimaryBrush", "#ECEFF4"),
                ("TextSecondaryBrush", "#B5BDCB"),
                ("TextMutedBrush", "#848E9F"),
                ("AccentBrush", "#8AB4F8"),
                ("AccentHoverBrush", "#A6C6FA"),
                ("AccentPressedBrush", "#6FA1F5"),
                ("OnAccentBrush", "#0B2447"),
                ("AccentSubtleBrush", "#1D314F"),
                ("FocusBrush", "#8AB4F8"),
                ("HoverSurfaceBrush", "#2A303B"),
                ("SelectedSurfaceBrush", "#243550"),
                ("CardBackground", "#1D2026"),
                ("CardBorderBrush", "#00000000"),
                ("AccentButtonBackground", "#8AB4F8"),
                ("AccentButtonBackgroundPointerOver", "#A6C6FA"),
                ("AccentButtonBackgroundPressed", "#6FA1F5"),
                ("AccentButtonForeground", "#0B2447"),
                ("AccentButtonForegroundPointerOver", "#0B2447"),
                ("AccentButtonForegroundPressed", "#0B2447")
            },
            (UiSettings.ThemePresetLinen, false) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#F9F7F2"),
                ("SubtleSurfaceBrush", "#F1ECE2"),
                ("BorderBrush", "#E5DFD3"),
                ("SurfaceStrokeBrush", "#EAE4D8"),
                ("ControlBorderBrush", "#D8CFC0"),
                ("TextPrimaryBrush", "#231E1A"),
                ("TextSecondaryBrush", "#5E544B"),
                ("TextMutedBrush", "#8B8075"),
                ("AccentBrush", "#6B4C3B"),
                ("AccentHoverBrush", "#583E2F"),
                ("AccentPressedBrush", "#473125"),
                ("OnAccentBrush", "#FFFFFF"),
                ("AccentSubtleBrush", "#EFE6DC"),
                ("FocusBrush", "#6B4C3B"),
                ("HoverSurfaceBrush", "#EEE8DD"),
                ("SelectedSurfaceBrush", "#E8DFD2"),
                ("CardBackground", "#F9F7F2"),
                ("CardBorderBrush", "#E6E0D4"),
                ("AccentButtonBackground", "#6B4C3B"),
                ("AccentButtonBackgroundPointerOver", "#583E2F"),
                ("AccentButtonBackgroundPressed", "#473125"),
                ("AccentButtonForeground", "#FFFFFF"),
                ("AccentButtonForegroundPointerOver", "#FFFFFF"),
                ("AccentButtonForegroundPressed", "#FFFFFF")
            },
            (UiSettings.ThemePresetLinen, true) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#221F1C"),
                ("SubtleSurfaceBrush", "#2B2723"),
                ("BorderBrush", "#3A342E"),
                ("SurfaceStrokeBrush", "#332E29"),
                ("ControlBorderBrush", "#4B433C"),
                ("TextPrimaryBrush", "#F3EFE9"),
                ("TextSecondaryBrush", "#BFB6AA"),
                ("TextMutedBrush", "#8F8579"),
                ("AccentBrush", "#D4AE8C"),
                ("AccentHoverBrush", "#E0BEA0"),
                ("AccentPressedBrush", "#C29B78"),
                ("OnAccentBrush", "#241911"),
                ("AccentSubtleBrush", "#342A22"),
                ("FocusBrush", "#D4AE8C"),
                ("HoverSurfaceBrush", "#302B26"),
                ("SelectedSurfaceBrush", "#383028"),
                ("CardBackground", "#221F1C"),
                ("CardBorderBrush", "#3A342E"),
                ("AccentButtonBackground", "#D4AE8C"),
                ("AccentButtonBackgroundPointerOver", "#E0BEA0"),
                ("AccentButtonBackgroundPressed", "#C29B78"),
                ("AccentButtonForeground", "#241911"),
                ("AccentButtonForegroundPointerOver", "#241911"),
                ("AccentButtonForegroundPressed", "#241911")
            },
            (UiSettings.ThemePresetInk, false) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#FFFFFF"),
                ("SubtleSurfaceBrush", "#F5F6F8"),
                ("BorderBrush", "#E2E5EA"),
                ("SurfaceStrokeBrush", "#E9ECF0"),
                ("ControlBorderBrush", "#CFD5DE"),
                ("TextPrimaryBrush", "#111317"),
                ("TextSecondaryBrush", "#4B525E"),
                ("TextMutedBrush", "#7D8592"),
                ("AccentBrush", "#1F2937"),
                ("AccentHoverBrush", "#111827"),
                ("AccentPressedBrush", "#090D14"),
                ("OnAccentBrush", "#FFFFFF"),
                ("AccentSubtleBrush", "#ECEEF2"),
                ("FocusBrush", "#1F2937"),
                ("HoverSurfaceBrush", "#F0F2F5"),
                ("SelectedSurfaceBrush", "#E7EAEF"),
                ("CardBackground", "#FFFFFF"),
                ("CardBorderBrush", "#E2E5EA"),
                ("AccentButtonBackground", "#1F2937"),
                ("AccentButtonBackgroundPointerOver", "#111827"),
                ("AccentButtonBackgroundPressed", "#090D14"),
                ("AccentButtonForeground", "#FFFFFF"),
                ("AccentButtonForegroundPointerOver", "#FFFFFF"),
                ("AccentButtonForegroundPressed", "#FFFFFF")
            },
            (UiSettings.ThemePresetInk, true) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#181A1F"),
                ("SubtleSurfaceBrush", "#20232A"),
                ("BorderBrush", "#2C3039"),
                ("SurfaceStrokeBrush", "#272B33"),
                ("ControlBorderBrush", "#3A404C"),
                ("TextPrimaryBrush", "#F3F4F6"),
                ("TextSecondaryBrush", "#AEB4BF"),
                ("TextMutedBrush", "#7C8391"),
                ("AccentBrush", "#E5E7EB"),
                ("AccentHoverBrush", "#F3F4F6"),
                ("AccentPressedBrush", "#D1D5DB"),
                ("OnAccentBrush", "#111317"),
                ("AccentSubtleBrush", "#2A2E37"),
                ("FocusBrush", "#E5E7EB"),
                ("HoverSurfaceBrush", "#252932"),
                ("SelectedSurfaceBrush", "#2C313B"),
                ("CardBackground", "#181A1F"),
                ("CardBorderBrush", "#2C3039"),
                ("AccentButtonBackground", "#E5E7EB"),
                ("AccentButtonBackgroundPointerOver", "#F3F4F6"),
                ("AccentButtonBackgroundPressed", "#D1D5DB"),
                ("AccentButtonForeground", "#111317"),
                ("AccentButtonForegroundPointerOver", "#111317"),
                ("AccentButtonForegroundPressed", "#111317")
            },
            (_, false) => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#FFFFFF"),
                ("SubtleSurfaceBrush", "#F3F7F6"),
                ("BorderBrush", "#E4ECEA"),
                ("SurfaceStrokeBrush", "#EAF0EE"),
                ("ControlBorderBrush", "#CDD9D6"),
                ("TextPrimaryBrush", "#161E1D"),
                ("TextSecondaryBrush", "#505D5B"),
                ("TextMutedBrush", "#7A8886"),
                ("AccentBrush", "#0F766E"),
                ("AccentHoverBrush", "#0D665F"),
                ("AccentPressedBrush", "#0A544E"),
                ("OnAccentBrush", "#FFFFFF"),
                ("AccentSubtleBrush", "#E4F3F0"),
                ("FocusBrush", "#0F766E"),
                ("HoverSurfaceBrush", "#ECF3F1"),
                ("SelectedSurfaceBrush", "#E1F0ED"),
                ("CardBackground", "#FFFFFF"),
                ("CardBorderBrush", "#E4ECEA"),
                ("AccentButtonBackground", "#0F766E"),
                ("AccentButtonBackgroundPointerOver", "#0D665F"),
                ("AccentButtonBackgroundPressed", "#0A544E"),
                ("AccentButtonForeground", "#FFFFFF"),
                ("AccentButtonForegroundPointerOver", "#FFFFFF"),
                ("AccentButtonForegroundPressed", "#FFFFFF")
            },
            _ => new (string Key, string Hex)[]
            {
                ("SurfaceBrush", "#212525"),
                ("SubtleSurfaceBrush", "#282E2E"),
                ("BorderBrush", "#313838"),
                ("SurfaceStrokeBrush", "#2D3434"),
                ("ControlBorderBrush", "#414A4A"),
                ("TextPrimaryBrush", "#F1F5F4"),
                ("TextSecondaryBrush", "#A8B5B3"),
                ("TextMutedBrush", "#7A8886"),
                ("AccentBrush", "#38D1BF"),
                ("AccentHoverBrush", "#4EDCC9"),
                ("AccentPressedBrush", "#24B8A7"),
                ("OnAccentBrush", "#06211E"),
                ("AccentSubtleBrush", "#163632"),
                ("FocusBrush", "#5EEAD4"),
                ("HoverSurfaceBrush", "#2C3333"),
                ("SelectedSurfaceBrush", "#1A3B37"),
                ("CardBackground", "#212525"),
                ("CardBorderBrush", "#313838"),
                ("AccentButtonBackground", "#38D1BF"),
                ("AccentButtonBackgroundPointerOver", "#4EDCC9"),
                ("AccentButtonBackgroundPressed", "#24B8A7"),
                ("AccentButtonForeground", "#06211E"),
                ("AccentButtonForegroundPointerOver", "#06211E"),
                ("AccentButtonForegroundPressed", "#06211E")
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
            case UiSettings.ThemePresetPrism:
                dict["HeadwordFontFamily"] = new FontFamily("Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI");
                dict["PhoneticFontFamily"] = new FontFamily("Segoe UI Variable Text, Segoe UI, Lucida Sans Unicode");
                dict["PopupCardCornerRadius"] = new CornerRadius(18);
                dict["PopupMinimalCornerRadius"] = new CornerRadius(15);
                dict["PopupCardBorderThickness"] = new Thickness(0);
                dict["PopupTopAccentHeight"] = 0.0;
                dict["PopupCardShadowBlur"] = 26.0;
                dict["PopupCardShadowOpacity"] = isDark ? 0.44 : 0.14;
                dict["PopupCardPadding"] = new Thickness(17, 14, 17, 14);
                dict["QuoteBoxPadding"] = new Thickness(12, 10, 12, 10);
                dict["MemoryHookPadding"] = new Thickness(12, 10, 12, 10);

                dict["PosBadgeBackground"] = CreateFrozenBrush(isDark ? "#1D314F" : "#E3EDFD");
                dict["PosBadgeBorderBrush"] = Brushes.Transparent;
                dict["PosBadgeBorderThickness"] = new Thickness(0);
                dict["PosBadgeCornerRadius"] = new CornerRadius(12);
                dict["PosBadgeForeground"] = CreateFrozenBrush(isDark ? "#8AB4F8" : "#1A5FD0");

                dict["QuoteBoxBackground"] = CreateFrozenBrush(isDark ? "#252A33" : "#EFF3FA");
                dict["QuoteBoxBorderBrush"] = Brushes.Transparent;
                dict["QuoteBoxBorderThickness"] = new Thickness(0);
                dict["QuoteBoxCornerRadius"] = new CornerRadius(12);

                dict["MemoryHookBackground"] = CreateFrozenBrush(isDark ? "#202B3D" : "#E8F0FC");
                dict["MemoryHookBorderBrush"] = Brushes.Transparent;
                dict["MemoryHookForeground"] = CreateFrozenBrush(isDark ? "#A6C6FA" : "#1D4D9F");
                dict["MemoryHookCornerRadius"] = new CornerRadius(12);
                dict["MemoryHookBorderThickness"] = new Thickness(0);
                dict["ThemeButtonCornerRadius"] = new CornerRadius(16);

                dict["PillCornerRadiusRatio"] = 0.50;
                dict["PillBorderThickness"] = new Thickness(0);
                dict["PillShadowBlur"] = 20.0;
                dict["PillShadowOpacity"] = isDark ? 0.40 : 0.16;
                dict["PillEmblemBrush"] = CreateFrozenBrush(isDark ? "#8AB4F8" : "#1A5FD0");
                dict["PillBracketBrush"] = CreateFrozenBrush(isDark ? "#5C8CE0" : "#6D9DF2");
                break;

            case UiSettings.ThemePresetLinen:
                dict["HeadwordFontFamily"] = new FontFamily("Georgia, Cambria, Times New Roman, Microsoft YaHei UI");
                dict["PhoneticFontFamily"] = new FontFamily("Cambria, Georgia, Segoe UI, Lucida Sans Unicode");
                dict["PopupCardCornerRadius"] = new CornerRadius(14);
                dict["PopupMinimalCornerRadius"] = new CornerRadius(12);
                dict["PopupCardBorderThickness"] = new Thickness(1);
                dict["PopupTopAccentHeight"] = 0.0;
                dict["PopupCardShadowBlur"] = 22.0;
                dict["PopupCardShadowOpacity"] = isDark ? 0.40 : 0.11;
                dict["PopupCardPadding"] = new Thickness(17, 14, 17, 14);
                dict["QuoteBoxPadding"] = new Thickness(12, 10, 12, 10);
                dict["MemoryHookPadding"] = new Thickness(12, 10, 12, 10);

                dict["PosBadgeBackground"] = CreateFrozenBrush(isDark ? "#342A22" : "#EFE6DC");
                dict["PosBadgeBorderBrush"] = Brushes.Transparent;
                dict["PosBadgeBorderThickness"] = new Thickness(0);
                dict["PosBadgeCornerRadius"] = new CornerRadius(8);
                dict["PosBadgeForeground"] = CreateFrozenBrush(isDark ? "#D4AE8C" : "#6B4C3B");

                dict["QuoteBoxBackground"] = CreateFrozenBrush(isDark ? "#2B2723" : "#F1ECE2");
                dict["QuoteBoxBorderBrush"] = Brushes.Transparent;
                dict["QuoteBoxBorderThickness"] = new Thickness(0);
                dict["QuoteBoxCornerRadius"] = new CornerRadius(10);

                dict["MemoryHookBackground"] = CreateFrozenBrush(isDark ? "#2D251E" : "#EDE4D6");
                dict["MemoryHookBorderBrush"] = Brushes.Transparent;
                dict["MemoryHookForeground"] = CreateFrozenBrush(isDark ? "#E0C4A8" : "#533B2C");
                dict["MemoryHookCornerRadius"] = new CornerRadius(10);
                dict["MemoryHookBorderThickness"] = new Thickness(0);
                dict["ThemeButtonCornerRadius"] = new CornerRadius(10);

                dict["PillCornerRadiusRatio"] = 0.40;
                dict["PillBorderThickness"] = new Thickness(1);
                dict["PillShadowBlur"] = 16.0;
                dict["PillShadowOpacity"] = isDark ? 0.36 : 0.12;
                dict["PillEmblemBrush"] = CreateFrozenBrush(isDark ? "#D4AE8C" : "#6B4C3B");
                dict["PillBracketBrush"] = CreateFrozenBrush(isDark ? "#9E8068" : "#B09782");
                break;

            case UiSettings.ThemePresetInk:
                dict["HeadwordFontFamily"] = new FontFamily("Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI");
                dict["PhoneticFontFamily"] = new FontFamily("Consolas, Segoe UI, Lucida Sans Unicode");
                dict["PopupCardCornerRadius"] = new CornerRadius(12);
                dict["PopupMinimalCornerRadius"] = new CornerRadius(10);
                dict["PopupCardBorderThickness"] = new Thickness(1);
                dict["PopupTopAccentHeight"] = 0.0;
                dict["PopupCardShadowBlur"] = 20.0;
                dict["PopupCardShadowOpacity"] = isDark ? 0.42 : 0.12;
                dict["PopupCardPadding"] = new Thickness(16, 13, 16, 13);
                dict["QuoteBoxPadding"] = new Thickness(12, 9, 12, 9);
                dict["MemoryHookPadding"] = new Thickness(12, 9, 12, 9);

                dict["PosBadgeBackground"] = CreateFrozenBrush(isDark ? "#2A2E37" : "#ECEEF2");
                dict["PosBadgeBorderBrush"] = Brushes.Transparent;
                dict["PosBadgeBorderThickness"] = new Thickness(0);
                dict["PosBadgeCornerRadius"] = new CornerRadius(6);
                dict["PosBadgeForeground"] = CreateFrozenBrush(isDark ? "#D1D5DB" : "#374151");

                dict["QuoteBoxBackground"] = CreateFrozenBrush(isDark ? "#20232A" : "#F5F6F8");
                dict["QuoteBoxBorderBrush"] = Brushes.Transparent;
                dict["QuoteBoxBorderThickness"] = new Thickness(0);
                dict["QuoteBoxCornerRadius"] = new CornerRadius(8);

                dict["MemoryHookBackground"] = CreateFrozenBrush(isDark ? "#252932" : "#EFF1F5");
                dict["MemoryHookBorderBrush"] = Brushes.Transparent;
                dict["MemoryHookForeground"] = CreateFrozenBrush(isDark ? "#D1D5DB" : "#374151");
                dict["MemoryHookCornerRadius"] = new CornerRadius(8);
                dict["MemoryHookBorderThickness"] = new Thickness(0);
                dict["ThemeButtonCornerRadius"] = new CornerRadius(9);

                dict["PillCornerRadiusRatio"] = 0.30;
                dict["PillBorderThickness"] = new Thickness(1);
                dict["PillShadowBlur"] = 16.0;
                dict["PillShadowOpacity"] = isDark ? 0.38 : 0.12;
                dict["PillEmblemBrush"] = CreateFrozenBrush(isDark ? "#F3F4F6" : "#1F2937");
                dict["PillBracketBrush"] = CreateFrozenBrush(isDark ? "#7C8391" : "#9CA3AF");
                break;

            default: // ThemePresetTeal (青瓷原生)
                dict["HeadwordFontFamily"] = new FontFamily("Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI");
                dict["PhoneticFontFamily"] = new FontFamily("Segoe UI Variable Text, Segoe UI, Lucida Sans Unicode");
                dict["PopupCardCornerRadius"] = new CornerRadius(14);
                dict["PopupMinimalCornerRadius"] = new CornerRadius(12);
                dict["PopupCardBorderThickness"] = new Thickness(1);
                dict["PopupTopAccentHeight"] = 0.0;
                dict["PopupCardShadowBlur"] = 22.0;
                dict["PopupCardShadowOpacity"] = isDark ? 0.38 : 0.13;
                dict["PopupCardPadding"] = new Thickness(16, 13, 16, 13);
                dict["QuoteBoxPadding"] = new Thickness(12, 9, 12, 9);
                dict["MemoryHookPadding"] = new Thickness(12, 9, 12, 9);

                dict["PosBadgeBackground"] = CreateFrozenBrush(isDark ? "#163632" : "#E4F3F0");
                dict["PosBadgeBorderBrush"] = Brushes.Transparent;
                dict["PosBadgeBorderThickness"] = new Thickness(0);
                dict["PosBadgeCornerRadius"] = new CornerRadius(8);
                dict["PosBadgeForeground"] = CreateFrozenBrush(isDark ? "#38D1BF" : "#0F766E");

                dict["QuoteBoxBackground"] = CreateFrozenBrush(isDark ? "#282E2E" : "#F3F7F6");
                dict["QuoteBoxBorderBrush"] = Brushes.Transparent;
                dict["QuoteBoxBorderThickness"] = new Thickness(0);
                dict["QuoteBoxCornerRadius"] = new CornerRadius(10);

                dict["MemoryHookBackground"] = CreateFrozenBrush(isDark ? "#1D2D2B" : "#EBF5F2");
                dict["MemoryHookBorderBrush"] = Brushes.Transparent;
                dict["MemoryHookForeground"] = CreateFrozenBrush(isDark ? "#7DD3C8" : "#115E59");
                dict["MemoryHookCornerRadius"] = new CornerRadius(10);
                dict["MemoryHookBorderThickness"] = new Thickness(0);
                dict["ThemeButtonCornerRadius"] = new CornerRadius(10);

                dict["PillCornerRadiusRatio"] = 0.34;
                dict["PillBorderThickness"] = new Thickness(1);
                dict["PillShadowBlur"] = 16.0;
                dict["PillShadowOpacity"] = isDark ? 0.34 : 0.14;
                dict["PillEmblemBrush"] = CreateFrozenBrush(isDark ? "#38D1BF" : "#0F766E");
                dict["PillBracketBrush"] = CreateFrozenBrush(isDark ? "#248A7E" : "#5FA89E");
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
