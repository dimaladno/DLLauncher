using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services;

/// <summary>
/// Self-contained JSON theme engine supporting:
/// - 16 built-in themes embedded as standalone JSON packages (Assets/Themes/*.json)
/// - Unlimited player-created custom themes in data/themes/ (.json, .dltheme.json, or <folder>/theme.json)
/// - Live zero-restart switching & real-time editor preview (colors, states, fonts, radii, shadows, animations)
/// - Strict schema validation, security sanitizing, and guaranteed fallback to Midnight on any error.
/// </summary>
public sealed class ThemeService : IThemeService
{
    private readonly List<ThemePalette> _builtInList = [];
    private readonly Dictionary<ThemeType, ThemePalette> _builtInByType = new();
    private readonly Dictionary<string, ThemePalette> _builtInById = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ThemePalette> _customList = [];
    private readonly Dictionary<string, ThemePalette> _customById = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<CustomThemeLoadIssue> _loadIssues = [];

    private ThemePalette _currentPalette;

    public ThemeType CurrentTheme { get; private set; } = ThemeType.Midnight;
    public string CurrentThemeId => _currentPalette.EffectiveId;
    public ThemePalette CurrentPalette => _currentPalette;
    public IReadOnlyList<CustomThemeLoadIssue> LoadIssues => _loadIssues;

    public event EventHandler<ThemePalette>? ThemeChanged;

    public ThemeService()
    {
        LoadBuiltInThemesFromEmbeddedJson();
        _currentPalette = _builtInByType.TryGetValue(ThemeType.Midnight, out var mid)
            ? mid
            : CreateEmergencyMidnightPalette();
    }

    private void LoadBuiltInThemesFromEmbeddedJson()
    {
        var asm = Assembly.GetExecutingAssembly();
        var resourceNames = asm.GetManifestResourceNames()
            .Where(n => n.Contains(".Assets.Themes.", StringComparison.OrdinalIgnoreCase) &&
                        n.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var resName in resourceNames)
        {
            try
            {
                using var stream = asm.GetManifestResourceStream(resName);
                if (stream is null) continue;
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var json = reader.ReadToEnd();

                var validation = ThemeValidator.ValidateJson(json);
                if (!validation.IsValid || validation.SanitizedTheme is null)
                {
                    LauncherLogger.Current?.Warn("Theme", $"Встроенная тема {resName} пропущена: {validation.SummaryError}");
                    continue;
                }

                var def = validation.SanitizedTheme;
                def.IsBuiltIn = true;
                def.SourcePath = resName;

                var palette = BuildPaletteFromDefinition(def);
                _builtInList.Add(palette);
                _builtInById[palette.EffectiveId] = palette;
                _builtInByType[palette.Theme] = palette;
            }
            catch (Exception ex)
            {
                LauncherLogger.Current?.Warn("Theme", $"Ошибка загрузки встроенной темы {resName}: {ex.Message}");
            }
        }

        if (!_builtInByType.ContainsKey(ThemeType.Midnight))
        {
            var emergency = CreateEmergencyMidnightPalette();
            _builtInList.Insert(0, emergency);
            _builtInByType[ThemeType.Midnight] = emergency;
            _builtInById[emergency.EffectiveId] = emergency;
        }
    }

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
        _ => theme
    };

    public ThemePalette GetPalette(ThemeType theme)
    {
        var norm = NormalizeTheme(theme);
        if (_builtInByType.TryGetValue(norm, out var p))
            return p;
        return _builtInByType[ThemeType.Midnight];
    }

    public ThemePalette? GetPaletteById(string? themeId)
    {
        if (string.IsNullOrWhiteSpace(themeId)) return null;
        if (_customById.TryGetValue(themeId, out var custom)) return custom;
        if (_builtInById.TryGetValue(themeId, out var builtIn)) return builtIn;
        if (Enum.TryParse<ThemeType>(themeId, ignoreCase: true, out var parsed))
            return GetPalette(parsed);
        return null;
    }

    public IReadOnlyList<ThemePalette> GetAllPalettes() => [.. _builtInList];
    public IReadOnlyList<ThemePalette> GetCustomPalettes() => [.. _customList];

    public IReadOnlyList<ThemePalette> GetAllAvailablePalettes()
    {
        var combined = new List<ThemePalette>(_builtInList.Count + _customList.Count);
        combined.AddRange(_builtInList);
        combined.AddRange(_customList);
        return combined;
    }

    public void ReloadCustomThemes(string themesDirectory)
    {
        _customList.Clear();
        _customById.Clear();
        _loadIssues.Clear();

        if (string.IsNullOrWhiteSpace(themesDirectory) || !Directory.Exists(themesDirectory))
            return;

        var candidateFiles = new List<string>();
        try
        {
            candidateFiles.AddRange(
                Directory.EnumerateFiles(themesDirectory, "*.json", SearchOption.TopDirectoryOnly)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase));

            // Also support self-contained folder packages: data/themes/<my-theme>/theme.json
            foreach (var subDir in Directory.EnumerateDirectories(themesDirectory).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var manifest = Path.Combine(subDir, "theme.json");
                if (File.Exists(manifest))
                    candidateFiles.Add(manifest);
            }
        }
        catch (Exception ex)
        {
            _loadIssues.Add(new CustomThemeLoadIssue(themesDirectory, $"Ошибка чтения папки тем: {ex.Message}"));
            return;
        }

        foreach (var file in candidateFiles)
        {
            var fileName = Path.GetRelativePath(themesDirectory, file);
            var validation = ThemeValidator.ValidateFile(file);
            if (!validation.IsValid || validation.SanitizedTheme is null)
            {
                _loadIssues.Add(new CustomThemeLoadIssue(fileName, validation.SummaryError));
                LauncherLogger.Current?.Warn("Theme", $"Невалидная пользовательская тема «{fileName}»: {validation.SummaryError}");
                continue;
            }

            var def = validation.SanitizedTheme;
            def.IsBuiltIn = false;
            def.SourcePath = file;

            // Avoid shadowing built-in theme IDs
            if (_builtInById.ContainsKey(def.Id))
                def.Id = $"custom-{def.Id}";

            var palette = BuildPaletteFromDefinition(def);
            if (_customById.ContainsKey(palette.EffectiveId))
            {
                _customList.RemoveAll(t => t.EffectiveId.Equals(palette.EffectiveId, StringComparison.OrdinalIgnoreCase));
            }

            _customList.Add(palette);
            _customById[palette.EffectiveId] = palette;
        }
    }

    public void ApplyTheme(ThemeType theme, double cardOpacity, bool blurEnabled, UiDensity density)
    {
        var palette = GetPalette(theme);
        ApplyPaletteInternal(palette, cardOpacity, blurEnabled, density, applyThemeFont: false);
    }

    public bool ApplyThemeById(
        string? customThemeId,
        ThemeType fallbackTheme,
        double cardOpacity,
        bool blurEnabled,
        UiDensity density,
        out string? fallbackWarning)
    {
        fallbackWarning = null;

        if (!string.IsNullOrWhiteSpace(customThemeId))
        {
            var match = GetPaletteById(customThemeId);
            if (match is not null)
            {
                ApplyPaletteInternal(match, cardOpacity, blurEnabled, density, applyThemeFont: !match.IsBuiltIn);
                return true;
            }

            // Guaranteed fallback to built-in theme (or Midnight) if custom theme was deleted/corrupted
            var safeFallback = GetPalette(fallbackTheme);
            fallbackWarning = $"Тема «{customThemeId}» не найдена или повреждена — применён фолбэк «{safeFallback.DisplayNameRu}».";
            LauncherLogger.Current?.Warn("Theme", fallbackWarning);
            ApplyPaletteInternal(safeFallback, cardOpacity, blurEnabled, density, applyThemeFont: false);
            return false;
        }

        ApplyTheme(fallbackTheme, cardOpacity, blurEnabled, density);
        return true;
    }

    public void PreviewThemeDefinition(ThemeDefinition definition, double cardOpacity, bool blurEnabled, UiDensity density)
    {
        var validation = ThemeValidator.ValidateDefinition(definition);
        if (!validation.IsValid || validation.SanitizedTheme is null)
            return;

        var previewPalette = BuildPaletteFromDefinition(validation.SanitizedTheme);
        ApplyPaletteInternal(previewPalette, cardOpacity, blurEnabled, density, applyThemeFont: true);
    }

    public async Task<ThemeValidationResult> ImportThemeFromFileAsync(string sourcePath, string themesDirectory)
    {
        var validation = ThemeValidator.ValidateFile(sourcePath);
        if (!validation.IsValid || validation.SanitizedTheme is null)
            return validation;

        var def = validation.SanitizedTheme;
        def.IsBuiltIn = false;

        if (_builtInById.ContainsKey(def.Id))
            def.Id = $"custom-{def.Id}";

        return await SaveCustomThemeAsync(def, themesDirectory);
    }

    public async Task<ThemeValidationResult> SaveCustomThemeAsync(ThemeDefinition definition, string themesDirectory)
    {
        var validation = ThemeValidator.ValidateDefinition(definition);
        if (!validation.IsValid || validation.SanitizedTheme is null)
            return validation;

        var def = validation.SanitizedTheme;
        def.IsBuiltIn = false;
        if (_builtInById.ContainsKey(def.Id))
            def.Id = $"custom-{def.Id}";

        Directory.CreateDirectory(themesDirectory);
        var targetPath = Path.Combine(themesDirectory, $"{def.Id}.dltheme.json");
        var tempPath = targetPath + ".tmp";

        var json = JsonSerializer.Serialize(def, ThemeValidator.ExportWriteOptions);
        await File.WriteAllTextAsync(tempPath, json, new UTF8Encoding(false));
        File.Move(tempPath, targetPath, overwrite: true);

        def.SourcePath = targetPath;
        ReloadCustomThemes(themesDirectory);
        return new ThemeValidationResult(true, def, [], validation.Warnings);
    }

    public async Task ExportThemeToFileAsync(ThemeDefinition definition, string destinationPath)
    {
        var validation = ThemeValidator.ValidateDefinition(definition);
        var toExport = validation.SanitizedTheme ?? definition;
        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(toExport, ThemeValidator.ExportWriteOptions);
        await File.WriteAllTextAsync(destinationPath, json, new UTF8Encoding(false));
    }

    public bool DeleteCustomTheme(string themeId, string themesDirectory)
    {
        if (string.IsNullOrWhiteSpace(themeId) || !_customById.TryGetValue(themeId, out var palette))
            return false;

        var path = palette.Definition?.SourcePath;
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex)
            {
                LauncherLogger.Current?.Warn("Theme", $"Не удалось удалить файл темы «{path}»: {ex.Message}");
                return false;
            }
        }

        ReloadCustomThemes(themesDirectory);
        return true;
    }

    private void ApplyPaletteInternal(
        ThemePalette palette,
        double cardOpacity,
        bool blurEnabled,
        UiDensity density,
        bool applyThemeFont)
    {
        _currentPalette = palette;
        CurrentTheme = NormalizeTheme(palette.Theme);

        if (Application.Current is { Resources: var res } app)
        {
            var def = palette.Definition;
            var isLight = palette.IsLight || CurrentTheme == ThemeType.Light;
            app.RequestedThemeVariant = isLight
                ? Avalonia.Styling.ThemeVariant.Light
                : Avalonia.Styling.ThemeVariant.Dark;

            var effectiveOpacity = def is { IsBuiltIn: false }
                ? Math.Clamp(def.Effects.CardOpacity, 0.55, 0.98)
                : Math.Clamp(cardOpacity, 0.55, 0.98);

            var effectiveAlpha = blurEnabled
                ? (byte)Math.Clamp(effectiveOpacity * 255.0, 228, 250)
                : (byte)255;

            var cardGlass = Color.FromArgb(effectiveAlpha, palette.CardColor.R, palette.CardColor.G, palette.CardColor.B);
            var cardElevated = TryParseOptionalColor(def?.Colors.SurfaceElevated, out var customElev)
                ? Color.FromArgb(blurEnabled ? (byte)Math.Min(255, effectiveAlpha + 16) : (byte)255, customElev.R, customElev.G, customElev.B)
                : Color.FromArgb(
                    blurEnabled ? (byte)Math.Min(255, effectiveAlpha + 16) : (byte)255,
                    (byte)Math.Clamp(palette.CardColor.R + (isLight ? -4 : 12), 0, 255),
                    (byte)Math.Clamp(palette.CardColor.G + (isLight ? -4 : 14), 0, 255),
                    (byte)Math.Clamp(palette.CardColor.B + (isLight ? -2 : 19), 0, 255));

            var accentSoft = Color.FromArgb(isLight ? (byte)24 : (byte)40, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B);
            var accentBorder = Color.FromArgb(isLight ? (byte)112 : (byte)136, palette.AccentSecondary.R, palette.AccentSecondary.G, palette.AccentSecondary.B);
            var cyanSoft = Color.FromArgb(isLight ? (byte)24 : (byte)36, palette.AccentSecondary.R, palette.AccentSecondary.G, palette.AccentSecondary.B);

            res["ThemeBgTopColor"] = palette.BgTop;
            res["ThemeBgBottomColor"] = palette.BgBottom;
            res["ThemeAccentPrimaryColor"] = palette.AccentPrimary;
            res["ThemeAccentSecondaryColor"] = palette.AccentSecondary;

            res["ThemeAccentPrimaryBrush"] = new SolidColorBrush(palette.AccentPrimary);
            res["ThemeAccentSecondaryBrush"] = new SolidColorBrush(isLight ? palette.AccentPrimary : palette.AccentSecondary);
            res["SliderThumbBackground"] = new SolidColorBrush(isLight ? palette.AccentPrimary : palette.AccentSecondary);
            res["SliderThumbBackgroundPointerOver"] = new SolidColorBrush(palette.AccentSecondary);
            res["SliderThumbBackgroundPressed"] = new SolidColorBrush(palette.AccentPrimary);
            res["SliderTrackValueFill"] = new SolidColorBrush(palette.AccentPrimary);
            res["SliderTrackValueFillPointerOver"] = new SolidColorBrush(palette.AccentSecondary);
            res["SliderTrackValueFillPressed"] = new SolidColorBrush(palette.AccentPrimary);
            res["ToggleSwitchFillOn"] = new SolidColorBrush(palette.AccentPrimary);
            res["ToggleSwitchFillOnPointerOver"] = new SolidColorBrush(palette.AccentSecondary);
            res["CheckBoxCheckBackgroundFillChecked"] = new SolidColorBrush(palette.AccentPrimary);
            res["CheckBoxCheckBackgroundFillCheckedPointerOver"] = new SolidColorBrush(palette.AccentSecondary);

            var rimAccent = BlendColor(isLight ? Color.Parse("#94A3B8") : Colors.White, palette.AccentSecondary, 0.36);

            // Override Avalonia FluentTheme popup / ComboBox / Menu / ToolTip brushes so ZERO raw grey/blue leaks!
            var popupBase = isLight
                ? Color.Parse("#FFFFFF")
                : BlendColor(palette.CardColor, Colors.White, 0.055);
            var popupBg = isLight
                ? Color.FromArgb(252, 255, 255, 255)
                : Color.FromArgb(250, popupBase.R, popupBase.G, popupBase.B);
            var popupBorder = isLight
                ? Color.FromArgb(46, 15, 23, 42)
                : Color.FromArgb(56, rimAccent.R, rimAccent.G, rimAccent.B);
            var itemHover = isLight
                ? Color.FromArgb(18, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B)
                : Color.FromArgb(26, 255, 255, 255);
            var itemSelected = Color.FromArgb(isLight ? (byte)32 : (byte)58, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B);
            var itemSelectedHover = Color.FromArgb(isLight ? (byte)46 : (byte)78, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B);
            var primaryTextBrush = new SolidColorBrush(TryParseOptionalColor(def?.Colors.TextPrimary, out var ptp)
                ? ptp
                : Color.Parse(isLight ? "#0F172A" : "#F8FAFC"));

            res["ComboBoxDropDownBackground"] = new SolidColorBrush(popupBg);
            res["ComboBoxDropDownBorderBrush"] = new SolidColorBrush(popupBorder);
            res["ComboBoxItemBackground"] = Brushes.Transparent;
            res["ComboBoxItemBackgroundPointerOver"] = new SolidColorBrush(itemHover);
            res["ComboBoxItemBackgroundPressed"] = new SolidColorBrush(itemSelected);
            res["ComboBoxItemBackgroundSelected"] = new SolidColorBrush(itemSelected);
            res["ComboBoxItemBackgroundSelectedPointerOver"] = new SolidColorBrush(itemSelectedHover);
            res["ComboBoxItemBackgroundSelectedPressed"] = new SolidColorBrush(itemSelectedHover);
            res["ComboBoxItemForeground"] = primaryTextBrush;
            res["ComboBoxItemForegroundPointerOver"] = primaryTextBrush;
            res["ComboBoxItemForegroundSelected"] = primaryTextBrush;
            res["ComboBoxItemForegroundSelectedPointerOver"] = primaryTextBrush;
            res["FlyoutPresenterBackground"] = Brushes.Transparent;
            res["FlyoutBorderThemeBrush"] = Brushes.Transparent;
            res["ToolTipBackground"] = new SolidColorBrush(popupBg);
            res["ToolTipBorderBrush"] = new SolidColorBrush(popupBorder);
            res["ToolTipForeground"] = primaryTextBrush;
            res["ThemeCardGlassBrush"] = new SolidColorBrush(cardGlass);
            res["ThemeCardElevatedBrush"] = new SolidColorBrush(cardElevated);
            res["ThemeAccentSoftBrush"] = new SolidColorBrush(accentSoft);
            res["ThemeAccentBorderBrush"] = new SolidColorBrush(accentBorder);
            res["ThemeCyanSoftBrush"] = new SolidColorBrush(cyanSoft);

            // Double-Bezel & Specular Glass Rim Gradients (physical top-light refraction)
            res["ThemeCardBorderBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(isLight ? (byte)54 : (byte)52, rimAccent.R, rimAccent.G, rimAccent.B), 0.0),
                    new GradientStop(Color.FromArgb(isLight ? (byte)26 : (byte)22, rimAccent.R, rimAccent.G, rimAccent.B), 0.45),
                    new GradientStop(Color.FromArgb(isLight ? (byte)18 : (byte)12, rimAccent.R, rimAccent.G, rimAccent.B), 1.0)
                ]
            };

            res["ThemeDockBorderBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(64, rimAccent.R, rimAccent.G, rimAccent.B), 0.0),
                    new GradientStop(Color.FromArgb(isLight ? (byte)28 : (byte)26, rimAccent.R, rimAccent.G, rimAccent.B), 0.50),
                    new GradientStop(Color.FromArgb(isLight ? (byte)20 : (byte)16, rimAccent.R, rimAccent.G, rimAccent.B), 1.0)
                ]
            };

            res["ThemeOuterBezelBrush"] = new SolidColorBrush(isLight
                ? Color.Parse("#0B0F172A")
                : Color.FromArgb(14, rimAccent.R, rimAccent.G, rimAccent.B));
            res["ThemeOuterBezelBorderBrush"] = new SolidColorBrush(isLight
                ? Color.Parse("#1A0F172A")
                : Color.FromArgb(28, rimAccent.R, rimAccent.G, rimAccent.B));
            res["ThemeInnerHighlightBrush"] = res["ThemeCardBorderBrush"];

            var hoverColor = TryParseOptionalColor(def?.Colors.StateHover, out var cHover)
                ? cHover
                : Color.Parse(isLight ? "#0E0F172A" : "#14FFFFFF");
            var activeColor = TryParseOptionalColor(def?.Colors.StateActive, out var cActive)
                ? cActive
                : palette.AccentPrimary;
            var disabledColor = TryParseOptionalColor(def?.Colors.StateDisabled, out var cDisabled)
                ? cDisabled
                : Color.Parse(isLight ? "#6694A3B8" : "#55475569");
            var borderColor = TryParseOptionalColor(def?.Colors.Border, out var cBorder)
                ? cBorder
                : Color.Parse(isLight ? "#200F172A" : "#1AFFFFFF");

            res["ThemeSurfaceHoverBrush"] = new SolidColorBrush(hoverColor);
            res["ThemeStateActiveBrush"] = new SolidColorBrush(activeColor);
            res["ThemeSurfaceDisabledBrush"] = new SolidColorBrush(disabledColor);
            res["ThemeDividerBrush"] = new SolidColorBrush(isLight ? Color.Parse("#160F172A") : Color.Parse("#16FFFFFF"));
            res["ThemeBadgeBgBrush"] = new SolidColorBrush(isLight ? Color.Parse("#0E0F172A") : Color.Parse("#14FFFFFF"));
            res["ThemeBadgeBorderBrush"] = new SolidColorBrush(isLight ? Color.Parse("#1D0F172A") : Color.Parse("#20FFFFFF"));
            res["ThemeModalBgBrush"] = new SolidColorBrush(Color.FromArgb(248, palette.CardColor.R, palette.CardColor.G, palette.CardColor.B));
            res["ThemeDropZoneBrush"] = new SolidColorBrush(isLight
                ? Color.FromArgb(24, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B)
                : Color.FromArgb(46, palette.CardColor.R, palette.CardColor.G, palette.CardColor.B));

            var textPrimary = TryParseOptionalColor(def?.Colors.TextPrimary, out var cTp)
                ? cTp
                : Color.Parse(isLight ? "#0F172A" : "#F8FAFC");
            var textSecondary = TryParseOptionalColor(def?.Colors.TextSecondary, out var cTs)
                ? cTs
                : Color.Parse(isLight ? "#475569" : "#94A3B8");
            var textMuted = TryParseOptionalColor(def?.Colors.TextMuted, out var cTm)
                ? cTm
                : Color.Parse("#64748B");

            res["ThemeTextPrimaryBrush"] = new SolidColorBrush(textPrimary);
            res["ThemeTextSecondaryBrush"] = new SolidColorBrush(textSecondary);
            res["ThemeTextMutedBrush"] = new SolidColorBrush(textMuted);

            var inputTint = Color.FromArgb(
                blurEnabled ? (byte)214 : (byte)255,
                (byte)Math.Clamp(palette.BgTop.R + (isLight ? 10 : 6), 0, 255),
                (byte)Math.Clamp(palette.BgTop.G + (isLight ? 10 : 8), 0, 255),
                (byte)Math.Clamp(palette.BgTop.B + (isLight ? 8 : 12), 0, 255));
            var subCardTint = Color.FromArgb(
                blurEnabled ? (byte)(isLight ? 236 : 186) : (byte)255,
                (byte)Math.Clamp(palette.BgTop.R + (isLight ? 4 : 7), 0, 255),
                (byte)Math.Clamp(palette.BgTop.G + (isLight ? 4 : 9), 0, 255),
                (byte)Math.Clamp(palette.BgTop.B + (isLight ? 4 : 14), 0, 255));

            var sidebarBase = isLight
                ? BlendColor(palette.BgTop, Colors.White, 0.65)
                : DarkenColor(palette.BgTop, 0.14);
            var topBarBase = isLight
                ? BlendColor(palette.BgTop, Colors.White, 0.72)
                : BlendColor(palette.BgTop, palette.CardColor, 0.28);
            var panelBase = isLight
                ? Colors.White
                : BlendColor(palette.BgTop, palette.CardColor, 0.72);

            res["ThemeHairlineBrush"] = new SolidColorBrush(isLight ? Color.Parse("#160F172A") : Color.Parse("#14FFFFFF"));
            res["ThemePanelBgBrush"] = new SolidColorBrush(Color.FromArgb(blurEnabled ? (byte)(isLight ? 246 : 240) : (byte)255, panelBase.R, panelBase.G, panelBase.B));

            if (blurEnabled)
            {
                res["ThemeTopBarBrush"] = new SolidColorBrush(Color.FromArgb(isLight ? (byte)242 : (byte)238, topBarBase.R, topBarBase.G, topBarBase.B));
                res["ThemeSidebarBrush"] = new SolidColorBrush(Color.FromArgb(isLight ? (byte)246 : (byte)248, sidebarBase.R, sidebarBase.G, sidebarBase.B));
                res["ThemeStatusBarBrush"] = new SolidColorBrush(Color.FromArgb(248, sidebarBase.R, sidebarBase.G, sidebarBase.B));
                res["ThemeSurfaceInputBrush"] = new SolidColorBrush(isLight ? Color.Parse("#F8FFFFFF") : inputTint);
                res["ThemeSurfaceInputHoverBrush"] = new SolidColorBrush(isLight ? Color.Parse("#FFFFFFFF") : cardElevated);
                res["ThemeSubCardBrush"] = new SolidColorBrush(isLight ? Color.Parse("#F2F1F5F9") : Color.FromArgb(220, subCardTint.R, subCardTint.G, subCardTint.B));
                res["ThemeSegmentedTrackBrush"] = new SolidColorBrush(isLight ? Color.Parse("#E4E8F0") : Color.FromArgb(232, sidebarBase.R, sidebarBase.G, sidebarBase.B));
            }
            else
            {
                res["ThemeTopBarBrush"] = new SolidColorBrush(topBarBase);
                res["ThemeSidebarBrush"] = new SolidColorBrush(sidebarBase);
                res["ThemeStatusBarBrush"] = new SolidColorBrush(sidebarBase);
                res["ThemeSurfaceInputBrush"] = new SolidColorBrush(isLight ? Color.Parse("#FFFFFFFF") : inputTint);
                res["ThemeSurfaceInputHoverBrush"] = new SolidColorBrush(isLight ? Color.Parse("#FFF8FAFC") : cardElevated);
                res["ThemeSubCardBrush"] = new SolidColorBrush(isLight ? Color.Parse("#FFF1F5F9") : subCardTint);
                res["ThemeSegmentedTrackBrush"] = new SolidColorBrush(isLight ? Color.Parse("#FFE2E8F0") : sidebarBase);
            }
            res["ThemeSurfaceBorderBrush"] = new SolidColorBrush(borderColor);
            res["ThemeToastBrush"] = new SolidColorBrush(popupBg);
            res["ThemeFlyoutBorderBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(isLight ? (byte)58 : (byte)64, rimAccent.R, rimAccent.G, rimAccent.B), 0.0),
                    new GradientStop(Color.FromArgb(isLight ? (byte)32 : (byte)30, rimAccent.R, rimAccent.G, rimAccent.B), 0.48),
                    new GradientStop(Color.FromArgb(isLight ? (byte)24 : (byte)20, rimAccent.R, rimAccent.G, rimAccent.B), 1.0)
                ]
            };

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

            // Craftarium-style dramatic left-to-right scrim & corner accent light inside Hero Banner
            res["ThemeHeroScrimBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                GradientStops = isLight
                    ? [
                        new GradientStop(Color.FromArgb(242, 248, 250, 252), 0.0),
                        new GradientStop(Color.FromArgb(215, 241, 245, 249), 0.48),
                        new GradientStop(Color.FromArgb(142, 226, 232, 240), 0.80),
                        new GradientStop(Color.FromArgb(196, 241, 245, 249), 1.0)
                      ]
                    : [
                        new GradientStop(Color.FromArgb(245, sidebarBase.R, sidebarBase.G, sidebarBase.B), 0.0),
                        new GradientStop(Color.FromArgb(222, palette.BgTop.R, palette.BgTop.G, palette.BgTop.B), 0.48),
                        new GradientStop(Color.FromArgb(94, palette.CardColor.R, palette.CardColor.G, palette.CardColor.B), 0.78),
                        new GradientStop(Color.FromArgb(156, sidebarBase.R, sidebarBase.G, sidebarBase.B), 1.0)
                      ]
            };

            res["ThemeHeroGlowBrush"] = new RadialGradientBrush
            {
                Center = new RelativePoint(0.84, 0.18, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.84, 0.18, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.55, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.65, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(isLight ? (byte)34 : (byte)64, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B), 0.0),
                    new GradientStop(Color.FromArgb(isLight ? (byte)14 : (byte)26, palette.AccentSecondary.R, palette.AccentSecondary.G, palette.AccentSecondary.B), 0.50),
                    new GradientStop(Color.FromArgb(0, palette.BgTop.R, palette.BgTop.G, palette.BgTop.B), 1.0)
                ]
            };
            var heroCorner = BlendColor(palette.CardColor, palette.AccentPrimary, isLight ? 0.08 : 0.22);
            res["ThemeHeroBannerBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(effectiveAlpha, heroCorner.R, heroCorner.G, heroCorner.B), 0.0),
                    new GradientStop(cardGlass, 0.56),
                    new GradientStop(Color.FromArgb(effectiveAlpha, palette.CardColor.R, palette.CardColor.G, palette.CardColor.B), 1.0)
                ]
            };

            // Theme-aware vertical floor & top edge fade for full-bleed minimalist Home
            res["ThemeHeroFloorBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0.0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1.0, RelativeUnit.Relative),
                GradientStops = isLight
                    ? [
                        new GradientStop(Color.FromArgb(148, 248, 250, 252), 0.0),
                        new GradientStop(Color.FromArgb(0, 248, 250, 252), 0.24),
                        new GradientStop(Color.FromArgb(32, 241, 245, 249), 0.62),
                        new GradientStop(Color.FromArgb(242, 241, 245, 249), 1.0)
                      ]
                    : [
                        new GradientStop(Color.FromArgb(92, sidebarBase.R, sidebarBase.G, sidebarBase.B), 0.0),
                        new GradientStop(Color.FromArgb(0, sidebarBase.R, sidebarBase.G, sidebarBase.B), 0.24),
                        new GradientStop(Color.FromArgb(24, sidebarBase.R, sidebarBase.G, sidebarBase.B), 0.62),
                        new GradientStop(Color.FromArgb(246, sidebarBase.R, sidebarBase.G, sidebarBase.B), 1.0)
                      ]
            };

            // Whisper-soft ambient backlight wash behind 3D Character (zero hard circle edge)
            res["ThemeStageBackdropBrush"] = new RadialGradientBrush
            {
                Center = new RelativePoint(0.5, 0.46, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.5, 0.44, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.76, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.72, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(isLight ? (byte)18 : (byte)32, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B), 0.0),
                    new GradientStop(Color.FromArgb(isLight ? (byte)6 : (byte)11, palette.AccentSecondary.R, palette.AccentSecondary.G, palette.AccentSecondary.B), 0.45),
                    new GradientStop(Color.FromArgb(0, palette.BgTop.R, palette.BgTop.G, palette.BgTop.B), 1.0)
                ]
            };

            // High-contrast calibrated PLAY CTA gradient
            var playStart = DarkenColor(palette.AccentPrimary, 0.14);
            var playMid = palette.AccentPrimary;
            var playEnd = BlendColor(palette.AccentPrimary, palette.AccentSecondary, 0.44);
            res["ThemePlayGradientBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(playStart, 0.0),
                    new GradientStop(playMid, 0.52),
                    new GradientStop(playEnd, 1.0)
                ]
            };

            res["ThemeNavActiveGradientBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(isLight ? (byte)34 : (byte)54, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B), 0.0),
                    new GradientStop(Color.FromArgb(isLight ? (byte)12 : (byte)16, palette.AccentSecondary.R, palette.AccentSecondary.G, palette.AccentSecondary.B), 1.0)
                ]
            };

            // Dynamic Shape Radii & Calibrated Depth Shadows from ThemeDefinition
            var cardR = def?.Shape.CardRadius ?? 16.0;
            var ctrlR = def?.Shape.ControlRadius ?? 10.0;
            var dockR = def?.Shape.DockRadius ?? 22.0;
            res["ThemeCardRadius"] = new CornerRadius(cardR);
            res["ThemeBezelOuterRadius"] = new CornerRadius(cardR + 5);
            res["ThemeBezelInnerRadius"] = new CornerRadius(Math.Max(6, cardR));
            res["ThemeControlRadius"] = new CornerRadius(ctrlR);
            res["ThemeDockRadius"] = new CornerRadius(dockR);

            var shadowMul = Math.Clamp(def?.Effects.ShadowIntensity ?? 1.0, 0.0, 1.5);
            var cardShadowAlpha = (byte)Math.Clamp(Math.Round((isLight ? 30 : 54) * shadowMul), 0, 130);
            var dockShadowAlpha = (byte)Math.Clamp(Math.Round((isLight ? 38 : 74) * shadowMul), 0, 150);
            var flyoutShadowAlpha = (byte)Math.Clamp(Math.Round((isLight ? 44 : 112) * shadowMul), 0, 165);
            res["ThemeCardShadow"] = new BoxShadows(new BoxShadow
            {
                OffsetX = 0,
                OffsetY = 12 * Math.Max(0.4, shadowMul),
                Blur = 32 * Math.Max(0.3, shadowMul),
                Spread = 0,
                Color = Color.FromArgb(cardShadowAlpha, 0, 0, 0)
            });
            res["ThemeDockShadow"] = new BoxShadows(new BoxShadow
            {
                OffsetX = 0,
                OffsetY = 18 * Math.Max(0.4, shadowMul),
                Blur = 46 * Math.Max(0.3, shadowMul),
                Spread = 0,
                Color = Color.FromArgb(dockShadowAlpha, 0, 0, 0)
            });
            res["ThemeFlyoutShadow"] = new BoxShadows(new BoxShadow
            {
                OffsetX = 0,
                OffsetY = 12 * Math.Max(0.4, shadowMul),
                Blur = 28 * Math.Max(0.3, shadowMul),
                Spread = 0,
                Color = Color.FromArgb(flyoutShadowAlpha, 0, 0, 0)
            });

            // Vibrant Theme-Colored Accent Glow Shadows for PLAY CTA & Active Dock Orb
            var playGlowAlpha = (byte)Math.Clamp(Math.Round((isLight ? 72 : 114) * Math.Max(0.5, shadowMul)), 0, 165);
            var playHoverGlowAlpha = (byte)Math.Clamp(Math.Round((isLight ? 102 : 154) * Math.Max(0.5, shadowMul)), 0, 210);
            var dockOrbGlowAlpha = (byte)Math.Clamp(Math.Round((isLight ? 68 : 118) * Math.Max(0.5, shadowMul)), 0, 170);

            res["ThemePlayGlowShadow"] = new BoxShadows(new BoxShadow
            {
                OffsetX = 0,
                OffsetY = 10,
                Blur = 30,
                Spread = 0,
                Color = Color.FromArgb(playGlowAlpha, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B)
            });
            res["ThemePlayGlowHoverShadow"] = new BoxShadows(new BoxShadow
            {
                OffsetX = 0,
                OffsetY = 14,
                Blur = 40,
                Spread = 0,
                Color = Color.FromArgb(playHoverGlowAlpha, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B)
            });
            res["ThemeDockOrbGlowShadow"] = new BoxShadows(new BoxShadow
            {
                OffsetX = 0,
                OffsetY = 6,
                Blur = 22,
                Spread = 0,
                Color = Color.FromArgb(dockOrbGlowAlpha, palette.AccentPrimary.R, palette.AccentPrimary.G, palette.AccentPrimary.B)
            });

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

            if (applyThemeFont && def is not null &&
                Enum.TryParse<FontPreset>(def.Typography.FontPreset, ignoreCase: true, out var themeFont))
            {
                ApplyFontPreset(themeFont);
            }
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

    private static ThemePalette BuildPaletteFromDefinition(ThemeDefinition def)
    {
        if (!Enum.TryParse<ThemeType>(def.BaseAtmosphere, ignoreCase: true, out var atmo))
            atmo = def.IsLight ? ThemeType.Light : ThemeType.Midnight;

        return new ThemePalette(
            Theme: atmo,
            DisplayNameRu: def.Name,
            DisplayNameEn: def.NameEn,
            BgTop: ParseColorOrFallback(def.Colors.BgTop, "#070A11"),
            BgBottom: ParseColorOrFallback(def.Colors.BgBottom, "#0E1525"),
            NebulaPrimary: ParseColorOrFallback(def.Colors.NebulaPrimary, def.Colors.AccentPrimary),
            NebulaSecondary: ParseColorOrFallback(def.Colors.NebulaSecondary, def.Colors.AccentSecondary),
            CardColor: ParseColorOrFallback(def.Colors.Surface, "#0F1523"),
            AccentPrimary: ParseColorOrFallback(def.Colors.AccentPrimary, "#2563EB"),
            AccentSecondary: ParseColorOrFallback(def.Colors.AccentSecondary, "#60A5FA"),
            ParticlePrimary: ParseColorOrFallback(def.Colors.ParticlePrimary, "#93C5FD"),
            ParticleSecondary: ParseColorOrFallback(def.Colors.ParticleSecondary, "#5EEAD4"),
            WallpaperUri: null,
            Id: def.Id,
            IsBuiltIn: def.IsBuiltIn,
            IsLight: def.IsLight,
            Definition: def);
    }

    private static ThemePalette CreateEmergencyMidnightPalette()
    {
        var def = new ThemeDefinition { IsBuiltIn = true };
        return BuildPaletteFromDefinition(def);
    }

    private static Color ParseColorOrFallback(string? hex, string fallbackHex) =>
        ThemeValidator.TryParseHexColor(hex, out var parsed) ? parsed : Color.Parse(fallbackHex);

    private static bool TryParseOptionalColor(string? hex, out Color color) =>
        ThemeValidator.TryParseHexColor(hex, out color);

    private static Color BlendColor(Color a, Color b, double amount)
    {
        var t = Math.Clamp(amount, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round(a.R + (b.R - a.R) * t), 0, 255),
            (byte)Math.Clamp(Math.Round(a.G + (b.G - a.G) * t), 0, 255),
            (byte)Math.Clamp(Math.Round(a.B + (b.B - a.B) * t), 0, 255));
    }

    private static Color DarkenColor(Color c, double factor)
    {
        var s = Math.Clamp(1.0 - factor, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round(c.R * s), 0, 255),
            (byte)Math.Clamp(Math.Round(c.G * s), 0, 255),
            (byte)Math.Clamp(Math.Round(c.B * s), 0, 255));
    }
}
