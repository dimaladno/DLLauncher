using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services;

public sealed class ThemeService : IThemeService
{
    // 16 modular minimalist & seasonal themes (Midnight matches the DL✦ brand icon)
    private static readonly Dictionary<ThemeType, ThemePalette> Palettes = new()
    {
        // ==================== 6 CORE MINIMALIST THEMES ====================
        [ThemeType.Midnight] = new ThemePalette(
            ThemeType.Midnight,
            "Midnight • Классика DL✦", "Midnight DL✦",
            BgTop: Color.Parse("#0B0E14"),
            BgBottom: Color.Parse("#11151F"),
            NebulaPrimary: Color.Parse("#3B82F6"),
            NebulaSecondary: Color.Parse("#1D4ED8"),
            CardColor: Color.Parse("#11151F"),
            AccentPrimary: Color.Parse("#2563EB"),
            AccentSecondary: Color.Parse("#60A5FA"),
            ParticlePrimary: Color.Parse("#93C5FD"),
            ParticleSecondary: Color.Parse("#3B82F6"),
            WallpaperUri: null
        ),
        [ThemeType.Nord] = new ThemePalette(
            ThemeType.Nord,
            "Nord • Скандинавия", "Nord Frost",
            BgTop: Color.Parse("#1E2430"),
            BgBottom: Color.Parse("#2E3440"),
            NebulaPrimary: Color.Parse("#88C0D0"),
            NebulaSecondary: Color.Parse("#5E81AC"),
            CardColor: Color.Parse("#292F3C"),
            AccentPrimary: Color.Parse("#5E81AC"),
            AccentSecondary: Color.Parse("#88C0D0"),
            ParticlePrimary: Color.Parse("#E5E9F0"),
            ParticleSecondary: Color.Parse("#88C0D0"),
            WallpaperUri: null
        ),
        [ThemeType.Dracula] = new ThemePalette(
            ThemeType.Dracula,
            "Dracula • Графит", "Dracula",
            BgTop: Color.Parse("#191A24"),
            BgBottom: Color.Parse("#21222C"),
            NebulaPrimary: Color.Parse("#BD93F9"),
            NebulaSecondary: Color.Parse("#FF79C6"),
            CardColor: Color.Parse("#242633"),
            AccentPrimary: Color.Parse("#8B5CF6"),
            AccentSecondary: Color.Parse("#BD93F9"),
            ParticlePrimary: Color.Parse("#F8F8F2"),
            ParticleSecondary: Color.Parse("#BD93F9"),
            WallpaperUri: null
        ),
        [ThemeType.Catppuccin] = new ThemePalette(
            ThemeType.Catppuccin,
            "Catppuccin • Mocha", "Catppuccin Mocha",
            BgTop: Color.Parse("#181825"),
            BgBottom: Color.Parse("#1E1E2E"),
            NebulaPrimary: Color.Parse("#89B4FA"),
            NebulaSecondary: Color.Parse("#CBA6F7"),
            CardColor: Color.Parse("#232436"),
            AccentPrimary: Color.Parse("#89B4FA"),
            AccentSecondary: Color.Parse("#B4BEFE"),
            ParticlePrimary: Color.Parse("#CDD6F4"),
            ParticleSecondary: Color.Parse("#89B4FA"),
            WallpaperUri: null
        ),
        [ThemeType.TokyoNight] = new ThemePalette(
            ThemeType.TokyoNight,
            "Tokyo Night • Индиго", "Tokyo Night",
            BgTop: Color.Parse("#13141F"),
            BgBottom: Color.Parse("#1A1B26"),
            NebulaPrimary: Color.Parse("#7AA2F7"),
            NebulaSecondary: Color.Parse("#BB9AF7"),
            CardColor: Color.Parse("#1D1F2E"),
            AccentPrimary: Color.Parse("#5B82E8"),
            AccentSecondary: Color.Parse("#7AA2F7"),
            ParticlePrimary: Color.Parse("#C0CAF5"),
            ParticleSecondary: Color.Parse("#7AA2F7"),
            WallpaperUri: null
        ),
        [ThemeType.Light] = new ThemePalette(
            ThemeType.Light,
            "Light • Дневной свет", "Clean Light",
            BgTop: Color.Parse("#F4F6FB"),
            BgBottom: Color.Parse("#E9EEF7"),
            NebulaPrimary: Color.Parse("#3B82F6"),
            NebulaSecondary: Color.Parse("#60A5FA"),
            CardColor: Color.Parse("#FFFFFF"),
            AccentPrimary: Color.Parse("#2563EB"),
            AccentSecondary: Color.Parse("#3B82F6"),
            ParticlePrimary: Color.Parse("#3B82F6"),
            ParticleSecondary: Color.Parse("#93C5FD"),
            WallpaperUri: null
        ),

        // ==================== 10 SEASONAL & THEMATIC THEMES ====================
        [ThemeType.Winter] = new ThemePalette(
            ThemeType.Winter,
            "Winter • Лёд и снег", "Winter Frost",
            BgTop: Color.Parse("#09111E"),
            BgBottom: Color.Parse("#101D33"),
            NebulaPrimary: Color.Parse("#38BDF8"),
            NebulaSecondary: Color.Parse("#60A5FA"),
            CardColor: Color.Parse("#111B2E"),
            AccentPrimary: Color.Parse("#0284C7"),
            AccentSecondary: Color.Parse("#7DD3FC"),
            ParticlePrimary: Color.Parse("#F0F9FF"),
            ParticleSecondary: Color.Parse("#BAE6FD"),
            WallpaperUri: null
        ),
        [ThemeType.Christmas] = new ThemePalette(
            ThemeType.Christmas,
            "Christmas • Хвоя и тепло", "Christmas Pine",
            BgTop: Color.Parse("#0B1612"),
            BgBottom: Color.Parse("#13241D"),
            NebulaPrimary: Color.Parse("#10B981"),
            NebulaSecondary: Color.Parse("#F59E0B"),
            CardColor: Color.Parse("#12201A"),
            AccentPrimary: Color.Parse("#059669"),
            AccentSecondary: Color.Parse("#FBBF24"),
            ParticlePrimary: Color.Parse("#ECFDF5"),
            ParticleSecondary: Color.Parse("#FDE68A"),
            WallpaperUri: null
        ),
        [ThemeType.Aurora] = new ThemePalette(
            ThemeType.Aurora,
            "Aurora • Сияние", "Aurora Borealis",
            BgTop: Color.Parse("#091118"),
            BgBottom: Color.Parse("#111D2B"),
            NebulaPrimary: Color.Parse("#2DD4BF"),
            NebulaSecondary: Color.Parse("#818CF8"),
            CardColor: Color.Parse("#111B26"),
            AccentPrimary: Color.Parse("#0D9488"),
            AccentSecondary: Color.Parse("#5EEAD4"),
            ParticlePrimary: Color.Parse("#CCFBF1"),
            ParticleSecondary: Color.Parse("#99F6E4"),
            WallpaperUri: null
        ),
        [ThemeType.Summer] = new ThemePalette(
            ThemeType.Summer,
            "Summer • Закат и солнце", "Golden Summer",
            BgTop: Color.Parse("#0E1520"),
            BgBottom: Color.Parse("#1C1A19"),
            NebulaPrimary: Color.Parse("#F59E0B"),
            NebulaSecondary: Color.Parse("#0EA5E9"),
            CardColor: Color.Parse("#161B24"),
            AccentPrimary: Color.Parse("#D97706"),
            AccentSecondary: Color.Parse("#FBBF24"),
            ParticlePrimary: Color.Parse("#FEF3C7"),
            ParticleSecondary: Color.Parse("#7DD3FC"),
            WallpaperUri: null
        ),
        [ThemeType.Autumn] = new ThemePalette(
            ThemeType.Autumn,
            "Autumn • Янтарный лес", "Amber Autumn",
            BgTop: Color.Parse("#140E0B"),
            BgBottom: Color.Parse("#221611"),
            NebulaPrimary: Color.Parse("#EA580C"),
            NebulaSecondary: Color.Parse("#D97706"),
            CardColor: Color.Parse("#1C1410"),
            AccentPrimary: Color.Parse("#C2410C"),
            AccentSecondary: Color.Parse("#FB923C"),
            ParticlePrimary: Color.Parse("#FDBA74"),
            ParticleSecondary: Color.Parse("#FBBF24"),
            WallpaperUri: null
        ),
        [ThemeType.Golden] = new ThemePalette(
            ThemeType.Golden,
            "Golden • Чёрное золото", "Black & Gold",
            BgTop: Color.Parse("#0A0A0D"),
            BgBottom: Color.Parse("#141316"),
            NebulaPrimary: Color.Parse("#D97706"),
            NebulaSecondary: Color.Parse("#FBBF24"),
            CardColor: Color.Parse("#141418"),
            AccentPrimary: Color.Parse("#B45309"),
            AccentSecondary: Color.Parse("#F59E0B"),
            ParticlePrimary: Color.Parse("#FDE68A"),
            ParticleSecondary: Color.Parse("#F59E0B"),
            WallpaperUri: null
        ),
        [ThemeType.Ocean] = new ThemePalette(
            ThemeType.Ocean,
            "Ocean • Глубокий океан", "Deep Ocean",
            BgTop: Color.Parse("#07111A"),
            BgBottom: Color.Parse("#0C1E2E"),
            NebulaPrimary: Color.Parse("#0284C7"),
            NebulaSecondary: Color.Parse("#06B6D4"),
            CardColor: Color.Parse("#0D1B28"),
            AccentPrimary: Color.Parse("#0284C7"),
            AccentSecondary: Color.Parse("#38BDF8"),
            ParticlePrimary: Color.Parse("#E0F2FE"),
            ParticleSecondary: Color.Parse("#22D3EE"),
            WallpaperUri: null
        ),
        [ThemeType.Forest] = new ThemePalette(
            ThemeType.Forest,
            "Forest • Изумрудный лес", "Emerald Forest",
            BgTop: Color.Parse("#09130F"),
            BgBottom: Color.Parse("#102119"),
            NebulaPrimary: Color.Parse("#10B981"),
            NebulaSecondary: Color.Parse("#059669"),
            CardColor: Color.Parse("#101D17"),
            AccentPrimary: Color.Parse("#059669"),
            AccentSecondary: Color.Parse("#34D399"),
            ParticlePrimary: Color.Parse("#D1FAE5"),
            ParticleSecondary: Color.Parse("#6EE7B7"),
            WallpaperUri: null
        ),
        [ThemeType.Sakura] = new ThemePalette(
            ThemeType.Sakura,
            "Sakura • Лепестки сакуры", "Cherry Sakura",
            BgTop: Color.Parse("#130E15"),
            BgBottom: Color.Parse("#1E1521"),
            NebulaPrimary: Color.Parse("#EC4899"),
            NebulaSecondary: Color.Parse("#A855F7"),
            CardColor: Color.Parse("#1A131D"),
            AccentPrimary: Color.Parse("#DB2777"),
            AccentSecondary: Color.Parse("#F472B6"),
            ParticlePrimary: Color.Parse("#FCE7F3"),
            ParticleSecondary: Color.Parse("#F9A8D4"),
            WallpaperUri: null
        ),
        [ThemeType.CyberNight] = new ThemePalette(
            ThemeType.CyberNight,
            "Cyber Night • Электрик", "Cyber Night",
            BgTop: Color.Parse("#080B14"),
            BgBottom: Color.Parse("#101426"),
            NebulaPrimary: Color.Parse("#6366F1"),
            NebulaSecondary: Color.Parse("#38BDF8"),
            CardColor: Color.Parse("#111526"),
            AccentPrimary: Color.Parse("#4F46E5"),
            AccentSecondary: Color.Parse("#60A5FA"),
            ParticlePrimary: Color.Parse("#E0E7FF"),
            ParticleSecondary: Color.Parse("#38BDF8"),
            WallpaperUri: null
        )
    };

    public ThemeType CurrentTheme { get; private set; } = ThemeType.Midnight;
    public ThemePalette CurrentPalette => GetPalette(CurrentTheme);

    public event EventHandler<ThemePalette>? ThemeChanged;

    public static ThemeType NormalizeTheme(ThemeType theme) => theme switch
    {
        ThemeType.Spring => ThemeType.Sakura,
        ThemeType.Space => ThemeType.Aurora,
        ThemeType.Campfire => ThemeType.Autumn,
        ThemeType.EndCity => ThemeType.CyberNight,
        ThemeType.Nether => ThemeType.Dracula,
        ThemeType.DeepDark => ThemeType.Ocean,
        ThemeType.LushCaves => ThemeType.Forest,
        ThemeType.Emerald => ThemeType.Forest,
        ThemeType.MinimalOled => ThemeType.Midnight,
        _ => Palettes.ContainsKey(theme) ? theme : ThemeType.Midnight
    };

    public ThemePalette GetPalette(ThemeType theme)
    {
        var norm = NormalizeTheme(theme);
        return Palettes.TryGetValue(norm, out var p) ? p : Palettes[ThemeType.Midnight];
    }

    public IReadOnlyList<ThemePalette> GetAllPalettes() => [.. Palettes.Values];

    public void ApplyTheme(ThemeType theme, double cardOpacity, bool blurEnabled, UiDensity density)
    {
        CurrentTheme = NormalizeTheme(theme);
        var palette = Palettes[CurrentTheme];

        if (Application.Current is { Resources: var res })
        {
            var isLight = CurrentTheme == ThemeType.Light;
            var effectiveAlpha = blurEnabled
                ? (byte)Math.Clamp(cardOpacity * 255.0, 200, 250)
                : (byte)255;

            var cardGlass = Color.FromArgb(effectiveAlpha, palette.CardColor.R, palette.CardColor.G, palette.CardColor.B);
            var cardElevated = Color.FromArgb(
                blurEnabled ? (byte)Math.Min(255, effectiveAlpha + 12) : (byte)255,
                (byte)Math.Min(255, palette.CardColor.R + 10),
                (byte)Math.Min(255, palette.CardColor.G + 12),
                (byte)Math.Min(255, palette.CardColor.B + 16));

            var accentSoft = Color.FromArgb(38, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B);
            var accentBorder = Color.FromArgb(115, palette.AccentSecondary.R, palette.AccentSecondary.G, palette.AccentSecondary.B);
            var cyanSoft = Color.FromArgb(34, palette.AccentSecondary.R, palette.AccentSecondary.G, palette.AccentSecondary.B);

            res["ThemeBgTopColor"] = palette.BgTop;
            res["ThemeBgBottomColor"] = palette.BgBottom;
            res["ThemeAccentPrimaryColor"] = palette.AccentPrimary;
            res["ThemeAccentSecondaryColor"] = palette.AccentSecondary;

            res["ThemeAccentPrimaryBrush"] = new SolidColorBrush(palette.AccentPrimary);
            res["ThemeAccentSecondaryBrush"] = new SolidColorBrush(palette.AccentSecondary);
            res["ThemeCardGlassBrush"] = new SolidColorBrush(cardGlass);
            res["ThemeCardElevatedBrush"] = new SolidColorBrush(cardElevated);
            res["ThemeAccentSoftBrush"] = new SolidColorBrush(accentSoft);
            res["ThemeAccentBorderBrush"] = new SolidColorBrush(accentBorder);
            res["ThemeCyanSoftBrush"] = new SolidColorBrush(cyanSoft);

            res["ThemeTextPrimaryBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#0F172A" : "#F1F5F9"));
            res["ThemeTextSecondaryBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#475569" : "#94A3B8"));
            if (blurEnabled)
            {
                res["ThemeTopBarBrush"] = new SolidColorBrush(Color.FromArgb(228, palette.BgTop.R, palette.BgTop.G, palette.BgTop.B));
                res["ThemeSidebarBrush"] = new SolidColorBrush(Color.FromArgb(232, palette.BgTop.R, palette.BgTop.G, palette.BgTop.B));
                res["ThemeStatusBarBrush"] = new SolidColorBrush(Color.FromArgb(236, palette.BgTop.R, palette.BgTop.G, palette.BgTop.B));
                res["ThemeSurfaceInputBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#F8FFFFFF" : "#D6161B26"));
                res["ThemeSubCardBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#EFF1F5F9" : "#B8161B28"));
            }
            else
            {
                res["ThemeTopBarBrush"] = new SolidColorBrush(palette.BgTop);
                res["ThemeSidebarBrush"] = new SolidColorBrush(palette.BgTop);
                res["ThemeStatusBarBrush"] = new SolidColorBrush(palette.BgTop);
                res["ThemeSurfaceInputBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#FFFFFFFF" : "#FF161B26"));
                res["ThemeSubCardBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#FFF1F5F9" : "#FF161B28"));
            }
            res["ThemeSurfaceBorderBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#1E0F172A" : "#15FFFFFF"));
            res["ThemeToastBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#FAFFFFFF" : "#F511151F"));

            res["ThemeBackgroundBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(palette.BgTop, 0.0),
                    new GradientStop(palette.BgBottom, 1.0)
                ]
            };

            res["ThemePlayGradientBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(palette.AccentPrimary, 0.0),
                    new GradientStop(palette.AccentSecondary, 1.0)
                ]
            };

            res["ThemeNavActiveGradientBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(46, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B), 0.0),
                    new GradientStop(Color.FromArgb(14, palette.AccentSecondary.R, palette.AccentSecondary.G, palette.AccentSecondary.B), 1.0)
                ]
            };

            var cardPadding = density switch
            {
                UiDensity.Compact => new Thickness(14),
                UiDensity.Spacious => new Thickness(20),
                _ => new Thickness(16)
            };
            var sectionSpacing = density switch
            {
                UiDensity.Compact => 10.0,
                UiDensity.Spacious => 16.0,
                _ => 12.0
            };

            res["ThemeCardPadding"] = cardPadding;
            res["ThemeSectionSpacing"] = sectionSpacing;
        }

        ThemeChanged?.Invoke(this, palette);
    }

    public void ApplyFontPreset(FontPreset preset)
    {
        if (Application.Current is not { Resources: var res })
            return;

        var (display, heading, ui) = preset switch
        {
            FontPreset.Unbounded => (
                "avares://DLLauncher/Assets/Fonts#Unbounded, Inter, sans-serif",
                "avares://DLLauncher/Assets/Fonts#Unbounded, Inter, sans-serif",
                "Inter, Segoe UI, sans-serif"),
            FontPreset.Rubik => (
                "avares://DLLauncher/Assets/Fonts#Rubik, Inter, sans-serif",
                "avares://DLLauncher/Assets/Fonts#Rubik, Inter, sans-serif",
                "Inter, Segoe UI, sans-serif"),
            FontPreset.Inter => (
                "Inter, Segoe UI, sans-serif",
                "Inter, Segoe UI, sans-serif",
                "Inter, Segoe UI, sans-serif"),
            _ => (
                "avares://DLLauncher/Assets/Fonts#Manrope, Inter, sans-serif",
                "avares://DLLauncher/Assets/Fonts#Manrope, Inter, sans-serif",
                "avares://DLLauncher/Assets/Fonts#Manrope, Inter, sans-serif")
        };

        res["ThemeDisplayFont"] = FontFamily.Parse(display);
        res["ThemeHeadingFont"] = FontFamily.Parse(heading);
        res["ThemeUiFont"] = FontFamily.Parse(ui);
        res["ThemeMonoFont"] = FontFamily.Parse("avares://DLLauncher/Assets/Fonts#JetBrains Mono, Consolas, monospace");
    }
}
