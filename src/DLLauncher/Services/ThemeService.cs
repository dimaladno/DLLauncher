using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services;

public sealed class ThemeService : IThemeService
{
    private static readonly Dictionary<ThemeType, ThemePalette> Palettes = new()
    {
        [ThemeType.Winter] = new ThemePalette(
            ThemeType.Winter,
            "Зима • Снежная тайга", "Winter Taiga",
            BgTop: Color.Parse("#0B1424"),
            BgBottom: Color.Parse("#162338"),
            NebulaPrimary: Color.Parse("#38E1FF"),
            NebulaSecondary: Color.Parse("#93C5FD"),
            CardColor: Color.Parse("#111A2B"),
            AccentPrimary: Color.Parse("#38BDF8"),
            AccentSecondary: Color.Parse("#A5F3FC"),
            ParticlePrimary: Color.Parse("#FFFFFF"),
            ParticleSecondary: Color.Parse("#BAE6FD"),
            WallpaperUri: "avares://DLLauncher/Assets/Wallpapers/winter.webp"
        ),
        [ThemeType.Spring] = new ThemePalette(
            ThemeType.Spring,
            "Весна • Вишнёвая роща", "Cherry Grove",
            BgTop: Color.Parse("#121A1B"),
            BgBottom: Color.Parse("#221728"),
            NebulaPrimary: Color.Parse("#F472B6"),
            NebulaSecondary: Color.Parse("#34D399"),
            CardColor: Color.Parse("#171D26"),
            AccentPrimary: Color.Parse("#F472B6"),
            AccentSecondary: Color.Parse("#6EE7B7"),
            ParticlePrimary: Color.Parse("#FBCFE8"),
            ParticleSecondary: Color.Parse("#A7F3D0"),
            WallpaperUri: "avares://DLLauncher/Assets/Wallpapers/spring.webp"
        ),
        [ThemeType.Summer] = new ThemePalette(
            ThemeType.Summer,
            "Лето • Закатный берег", "Sunset Coast",
            BgTop: Color.Parse("#081B24"),
            BgBottom: Color.Parse("#112F3B"),
            NebulaPrimary: Color.Parse("#06B6D4"),
            NebulaSecondary: Color.Parse("#FACC15"),
            CardColor: Color.Parse("#0E202B"),
            AccentPrimary: Color.Parse("#22D3EE"),
            AccentSecondary: Color.Parse("#FDE047"),
            ParticlePrimary: Color.Parse("#FEF08A"),
            ParticleSecondary: Color.Parse("#67E8F9"),
            WallpaperUri: "avares://DLLauncher/Assets/Wallpapers/summer.webp"
        ),
        [ThemeType.Autumn] = new ThemePalette(
            ThemeType.Autumn,
            "Осень • Золотая тайга", "Golden Taiga",
            BgTop: Color.Parse("#19100B"),
            BgBottom: Color.Parse("#2A1910"),
            NebulaPrimary: Color.Parse("#F97316"),
            NebulaSecondary: Color.Parse("#FBBF24"),
            CardColor: Color.Parse("#201510"),
            AccentPrimary: Color.Parse("#F97316"),
            AccentSecondary: Color.Parse("#FBBF24"),
            ParticlePrimary: Color.Parse("#FB923C"),
            ParticleSecondary: Color.Parse("#FDE047"),
            WallpaperUri: "avares://DLLauncher/Assets/Wallpapers/autumn.webp"
        ),
        [ThemeType.Campfire] = new ThemePalette(
            ThemeType.Campfire,
            "Уют • Костёр в тайге", "Cozy Campfire",
            BgTop: Color.Parse("#14111A"),
            BgBottom: Color.Parse("#241816"),
            NebulaPrimary: Color.Parse("#FB923C"),
            NebulaSecondary: Color.Parse("#FBBF24"),
            CardColor: Color.Parse("#1B1620"),
            AccentPrimary: Color.Parse("#FB923C"),
            AccentSecondary: Color.Parse("#FDE68A"),
            ParticlePrimary: Color.Parse("#FDBA74"),
            ParticleSecondary: Color.Parse("#FEF08A"),
            WallpaperUri: "avares://DLLauncher/Assets/Wallpapers/campfire.webp"
        ),
        [ThemeType.Space] = new ThemePalette(
            ThemeType.Space,
            "Ночь • Полярное сияние", "Aurora Night",
            BgTop: Color.Parse("#0B0E1A"),
            BgBottom: Color.Parse("#151A2E"),
            NebulaPrimary: Color.Parse("#7B5CFF"),
            NebulaSecondary: Color.Parse("#38E1FF"),
            CardColor: Color.Parse("#14192B"),
            AccentPrimary: Color.Parse("#7B5CFF"),
            AccentSecondary: Color.Parse("#38E1FF"),
            ParticlePrimary: Color.Parse("#E8ECF7"),
            ParticleSecondary: Color.Parse("#38E1FF"),
            WallpaperUri: "avares://DLLauncher/Assets/Wallpapers/space.webp"
        ),
        [ThemeType.EndCity] = new ThemePalette(
            ThemeType.EndCity,
            "Энд • Острова Края", "End Dimension",
            BgTop: Color.Parse("#11091F"),
            BgBottom: Color.Parse("#201136"),
            NebulaPrimary: Color.Parse("#A855F7"),
            NebulaSecondary: Color.Parse("#E879F9"),
            CardColor: Color.Parse("#19102B"),
            AccentPrimary: Color.Parse("#A855F7"),
            AccentSecondary: Color.Parse("#F0ABFC"),
            ParticlePrimary: Color.Parse("#E9D5FF"),
            ParticleSecondary: Color.Parse("#C084FC"),
            WallpaperUri: "avares://DLLauncher/Assets/Wallpapers/endcity.webp"
        ),
        [ThemeType.Nether] = new ThemePalette(
            ThemeType.Nether,
            "Незер • Багровый лес", "Crimson Nether",
            BgTop: Color.Parse("#1A0A0E"),
            BgBottom: Color.Parse("#2B1117"),
            NebulaPrimary: Color.Parse("#FF5C7A"),
            NebulaSecondary: Color.Parse("#FB923C"),
            CardColor: Color.Parse("#221016"),
            AccentPrimary: Color.Parse("#FF5C7A"),
            AccentSecondary: Color.Parse("#FB923C"),
            ParticlePrimary: Color.Parse("#FDBA74"),
            ParticleSecondary: Color.Parse("#FDA4AF"),
            WallpaperUri: "avares://DLLauncher/Assets/Wallpapers/nether.webp"
        ),
        [ThemeType.DeepDark] = new ThemePalette(
            ThemeType.DeepDark,
            "Deep Dark • Древний город", "Ancient City",
            BgTop: Color.Parse("#050D12"),
            BgBottom: Color.Parse("#091C24"),
            NebulaPrimary: Color.Parse("#06B6D4"),
            NebulaSecondary: Color.Parse("#14B8A6"),
            CardColor: Color.Parse("#0C1922"),
            AccentPrimary: Color.Parse("#06B6D4"),
            AccentSecondary: Color.Parse("#2DD4BF"),
            ParticlePrimary: Color.Parse("#5EEAD4"),
            ParticleSecondary: Color.Parse("#38BDF8"),
            WallpaperUri: "avares://DLLauncher/Assets/Wallpapers/deepdark.webp"
        ),
        [ThemeType.LushCaves] = new ThemePalette(
            ThemeType.LushCaves,
            "Пещеры • Светящиеся ягоды", "Lush Caves",
            BgTop: Color.Parse("#0E1912"),
            BgBottom: Color.Parse("#1E2414"),
            NebulaPrimary: Color.Parse("#4ADE80"),
            NebulaSecondary: Color.Parse("#FBBF24"),
            CardColor: Color.Parse("#142118"),
            AccentPrimary: Color.Parse("#4ADE80"),
            AccentSecondary: Color.Parse("#FBBF24"),
            ParticlePrimary: Color.Parse("#86EFAC"),
            ParticleSecondary: Color.Parse("#FDE047"),
            WallpaperUri: "avares://DLLauncher/Assets/Wallpapers/lushcaves.webp"
        ),
        [ThemeType.Emerald] = new ThemePalette(
            ThemeType.Emerald,
            "Изумруд • Тёмный неон", "Emerald Neon",
            BgTop: Color.Parse("#071310"),
            BgBottom: Color.Parse("#0D211B"),
            NebulaPrimary: Color.Parse("#10B981"),
            NebulaSecondary: Color.Parse("#34D399"),
            CardColor: Color.Parse("#101F1B"),
            AccentPrimary: Color.Parse("#10B981"),
            AccentSecondary: Color.Parse("#6EE7B7"),
            ParticlePrimary: Color.Parse("#6EE7B7"),
            ParticleSecondary: Color.Parse("#A7F3D0"),
            WallpaperUri: null
        ),
        [ThemeType.MinimalOled] = new ThemePalette(
            ThemeType.MinimalOled,
            "OLED • Чистый минимал", "OLED Minimal",
            BgTop: Color.Parse("#090A0E"),
            BgBottom: Color.Parse("#101218"),
            NebulaPrimary: Color.Parse("#F64B00"),
            NebulaSecondary: Color.Parse("#FF8A3D"),
            CardColor: Color.Parse("#13151C"),
            AccentPrimary: Color.Parse("#F64B00"),
            AccentSecondary: Color.Parse("#FF8A3D"),
            ParticlePrimary: Color.Parse("#FF8A3D"),
            ParticleSecondary: Color.Parse("#FFFFFF"),
            WallpaperUri: null
        ),
        [ThemeType.Light] = new ThemePalette(
            ThemeType.Light,
            "Светлая • Дневной минимал", "Light Minimal",
            BgTop: Color.Parse("#EEF2F8"),
            BgBottom: Color.Parse("#E2E8F0"),
            NebulaPrimary: Color.Parse("#6366F1"),
            NebulaSecondary: Color.Parse("#0EA5E9"),
            CardColor: Color.Parse("#FFFFFF"),
            AccentPrimary: Color.Parse("#6366F1"),
            AccentSecondary: Color.Parse("#0EA5E9"),
            ParticlePrimary: Color.Parse("#6366F1"),
            ParticleSecondary: Color.Parse("#0EA5E9"),
            WallpaperUri: null
        )
    };

    public ThemeType CurrentTheme { get; private set; } = ThemeType.Winter;
    public ThemePalette CurrentPalette => Palettes[CurrentTheme];

    public event EventHandler<ThemePalette>? ThemeChanged;

    public ThemePalette GetPalette(ThemeType theme)
        => Palettes.TryGetValue(theme, out var p) ? p : Palettes[ThemeType.Winter];

    public IReadOnlyList<ThemePalette> GetAllPalettes() => [.. Palettes.Values];

    public void ApplyTheme(ThemeType theme, double cardOpacity, bool blurEnabled, UiDensity density)
    {
        CurrentTheme = Palettes.ContainsKey(theme) ? theme : ThemeType.Winter;
        var palette = Palettes[CurrentTheme];

        if (Application.Current is { Resources: var res })
        {
            var isLight = CurrentTheme == ThemeType.Light;
            var effectiveAlpha = blurEnabled
                ? (byte)Math.Clamp(cardOpacity * 255.0, 180, 250)
                : (byte)255; // Solid zero-blend fallback when blur / Low-End mode disables transparency

            var cardGlass = Color.FromArgb(effectiveAlpha, palette.CardColor.R, palette.CardColor.G, palette.CardColor.B);
            var cardElevated = Color.FromArgb(
                blurEnabled ? (byte)Math.Min(255, effectiveAlpha + 16) : (byte)255,
                (byte)Math.Min(255, palette.CardColor.R + 12),
                (byte)Math.Min(255, palette.CardColor.G + 14),
                (byte)Math.Min(255, palette.CardColor.B + 18));

            var accentSoft = Color.FromArgb(52, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B);
            var accentBorder = Color.FromArgb(115, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B);
            var cyanSoft = Color.FromArgb(46, palette.AccentSecondary.R, palette.AccentSecondary.G, palette.AccentSecondary.B);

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

            res["ThemeTextPrimaryBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#0F172A" : "#E2E8F0"));
            res["ThemeTextSecondaryBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#475569" : "#94A3B8"));
            if (blurEnabled)
            {
                res["ThemeTopBarBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#EBF8FAFC" : "#CC0F1117"));
                res["ThemeSidebarBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#EFF1F5F9" : "#B30F1117"));
                res["ThemeStatusBarBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#F2E2E8F0" : "#D40B0E14"));
                res["ThemeSurfaceInputBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#F2FFFFFF" : "#BA161B26"));
                res["ThemeSubCardBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#D8F8FAFC" : "#A6161B26"));
            }
            else
            {
                res["ThemeTopBarBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#FFF8FAFC" : "#FF0F1117"));
                res["ThemeSidebarBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#FFF1F5F9" : "#FF0F1117"));
                res["ThemeStatusBarBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#FFE2E8F0" : "#FF0B0E14"));
                res["ThemeSurfaceInputBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#FFFFFFFF" : "#FF161B26"));
                res["ThemeSubCardBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#FFF8FAFC" : "#FF161B26"));
            }
            res["ThemeSurfaceBorderBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#220F172A" : "#28FFFFFF"));
            res["ThemeToastBrush"] = new SolidColorBrush(Color.Parse(isLight ? "#F5FFFFFF" : "#F2121620"));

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
                    new GradientStop(Color.FromArgb(80, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B), 0.0),
                    new GradientStop(Color.FromArgb(20, palette.AccentSecondary.R, palette.AccentSecondary.G, palette.AccentSecondary.B), 1.0)
                ]
            };

            var cardPadding = density switch
            {
                UiDensity.Compact => new Thickness(14),
                UiDensity.Spacious => new Thickness(22),
                _ => new Thickness(16)
            };
            var sectionSpacing = density switch
            {
                UiDensity.Compact => 10.0,
                UiDensity.Spacious => 18.0,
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
                "avares://DLLauncher/Assets/Fonts#Rubik, Inter, sans-serif"),
            FontPreset.Inter => (
                "Inter, Segoe UI, sans-serif",
                "Inter, Segoe UI, sans-serif",
                "Inter, Segoe UI, sans-serif"),
            _ => (
                "avares://DLLauncher/Assets/Fonts#Unbounded, Inter, sans-serif",
                "avares://DLLauncher/Assets/Fonts#Manrope, Inter, sans-serif",
                "avares://DLLauncher/Assets/Fonts#Manrope, Inter, sans-serif")
        };

        res["ThemeDisplayFont"] = FontFamily.Parse(display);
        res["ThemeHeadingFont"] = FontFamily.Parse(heading);
        res["ThemeUiFont"] = FontFamily.Parse(ui);
        res["ThemeMonoFont"] = FontFamily.Parse("avares://DLLauncher/Assets/Fonts#JetBrains Mono, Consolas, monospace");
    }
}
