using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Media;
using DLLauncher.Models;

namespace DLLauncher.Services;

/// <summary>
/// Strict schema validator and security sanitizer for self-contained JSON theme files.
/// Guards against oversized payloads, deep JSON bombs, HTML/script injection, invalid hex colors,
/// out-of-range geometry/effect values, and filesystem path-traversal slugs.
/// </summary>
public static partial class ThemeValidator
{
    public const int MaxThemeFileBytes = 64 * 1024; // 64 KB hard security cap
    public const int MaxJsonDepth = 8;

    private static readonly HashSet<string> AllowedFontPresets = new(StringComparer.OrdinalIgnoreCase)
    {
        "Manrope", "Unbounded", "Rubik", "Inter"
    };

    private static readonly HashSet<string> AllowedIconStyles = new(StringComparer.OrdinalIgnoreCase)
    {
        "filled", "soft", "outline"
    };

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly JsonSerializerOptions StrictReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        MaxDepth = MaxJsonDepth
    };

    public static readonly JsonSerializerOptions ExportWriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [GeneratedRegex(@"^#([0-9A-Fa-f]{3}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$")]
    private static partial Regex HexColorRegex();

    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"[^a-z0-9\-]")]
    private static partial Regex NonSlugCharsRegex();

    public static ThemeValidationResult ValidateFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return Fail("Файл темы не найден.");

        var info = new FileInfo(filePath);
        if (info.Length == 0)
            return Fail("Файл темы пустой.");

        if (info.Length > MaxThemeFileBytes)
            return Fail($"Файл темы слишком большой ({info.Length / 1024.0:0.1} КБ). Максимально допустимый размер — {MaxThemeFileBytes / 1024} КБ.");

        string json;
        try
        {
            json = File.ReadAllText(filePath, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            return Fail($"Не удалось прочитать файл темы: {ex.Message}");
        }

        return ValidateJson(json, Path.GetFileNameWithoutExtension(filePath));
    }

    public static ThemeValidationResult ValidateJson(string json, string? fallbackSlug = null)
    {
        if (string.IsNullOrEmpty(json))
            return Fail("JSON темы пустой.");

        var byteLength = Encoding.UTF8.GetByteCount(json);
        if (byteLength > MaxThemeFileBytes)
            return Fail($"Размер JSON темы превышает лимит ({MaxThemeFileBytes / 1024} КБ).");

        if (string.IsNullOrWhiteSpace(json))
            return Fail("JSON темы пустой.");

        // Reject obvious binary/null-byte smuggling
        if (json.Contains('\0'))
            return Fail("Файл темы содержит недопустимые бинарные символы.");

        ThemeDefinition? raw;
        try
        {
            raw = JsonSerializer.Deserialize<ThemeDefinition>(json, StrictReadOptions);
        }
        catch (JsonException ex)
        {
            return Fail($"Синтаксическая ошибка JSON (строка {ex.LineNumber + 1}): {ex.Message}");
        }
        catch (Exception ex)
        {
            return Fail($"Не удалось разобрать тему: {ex.Message}");
        }

        if (raw is null)
            return Fail("Некорректный JSON-объект темы.");

        return ValidateDefinition(raw, fallbackSlug);
    }

    public static ThemeValidationResult ValidateDefinition(ThemeDefinition raw, string? fallbackSlug = null)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (raw.SchemaVersion is < 1 or > 2)
            errors.Add($"Неподдерживаемая версия схемы schemaVersion={raw.SchemaVersion} (ожидается 1).");

        var cleanName = SanitizeText(raw.Name, maxLength: 56);
        if (string.IsNullOrWhiteSpace(cleanName))
            errors.Add("Поле «name» обязательно и не может быть пустым.");

        var cleanNameEn = SanitizeText(raw.NameEn, maxLength: 56);
        if (string.IsNullOrWhiteSpace(cleanNameEn))
            cleanNameEn = cleanName;

        var cleanAuthor = SanitizeText(raw.Author, maxLength: 40);
        if (string.IsNullOrWhiteSpace(cleanAuthor))
            cleanAuthor = "Player";

        var cleanVersion = SanitizeText(raw.Version, maxLength: 20);
        if (string.IsNullOrWhiteSpace(cleanVersion))
            cleanVersion = "1.0.0";

        var cleanDesc = SanitizeText(raw.Description, maxLength: 180);

        // Slug sanitization & path traversal protection
        var rawId = string.IsNullOrWhiteSpace(raw.Id) ? (fallbackSlug ?? cleanName) : raw.Id;
        var cleanId = SanitizeSlug(rawId);
        if (string.IsNullOrWhiteSpace(cleanId))
            errors.Add("Поле «id» должно содержать латинские буквы или цифры (например: my-neon-theme).");

        if (raw.Colors is null)
        {
            errors.Add("Отсутствует обязательный блок «colors».");
            return new ThemeValidationResult(false, null, errors, warnings);
        }

        var c = raw.Colors;
        var bgTop = ValidateRequiredHex(c.BgTop, "colors.bgTop", errors);
        var bgBottom = ValidateRequiredHex(c.BgBottom, "colors.bgBottom", errors);
        var surface = ValidateRequiredHex(c.Surface, "colors.surface", errors);
        var accentPrimary = ValidateRequiredHex(c.AccentPrimary, "colors.accentPrimary", errors);
        var accentSecondary = ValidateRequiredHex(c.AccentSecondary, "colors.accentSecondary", errors);

        var nebulaPrimary = ValidateOptionalHex(c.NebulaPrimary, "colors.nebulaPrimary", accentPrimary, errors);
        var nebulaSecondary = ValidateOptionalHex(c.NebulaSecondary, "colors.nebulaSecondary", accentSecondary, errors);
        var particlePrimary = ValidateOptionalHex(c.ParticlePrimary, "colors.particlePrimary", accentSecondary, errors);
        var particleSecondary = ValidateOptionalHex(c.ParticleSecondary, "colors.particleSecondary", accentPrimary, errors);

        var surfaceElevated = ValidateOptionalHex(c.SurfaceElevated, "colors.surfaceElevated", null, errors);
        var textPrimary = ValidateOptionalHex(c.TextPrimary, "colors.textPrimary", raw.IsLight ? "#0F172A" : "#F8FAFC", errors);
        var textSecondary = ValidateOptionalHex(c.TextSecondary, "colors.textSecondary", raw.IsLight ? "#475569" : "#94A3B8", errors);
        var textMuted = ValidateOptionalHex(c.TextMuted, "colors.textMuted", "#64748B", errors);
        var border = ValidateOptionalHex(c.Border, "colors.border", raw.IsLight ? "#200F172A" : "#1AFFFFFF", errors);
        var stateHover = ValidateOptionalHex(c.StateHover, "colors.stateHover", raw.IsLight ? "#0E0F172A" : "#14FFFFFF", errors);
        var stateActive = ValidateOptionalHex(c.StateActive, "colors.stateActive", null, errors);
        var stateDisabled = ValidateOptionalHex(c.StateDisabled, "colors.stateDisabled", raw.IsLight ? "#6694A3B8" : "#55475569", errors);

        // Validate base atmosphere enum fallback
        var baseAtmo = SanitizeText(raw.BaseAtmosphere, 32);
        if (!Enum.TryParse<ThemeType>(baseAtmo, ignoreCase: true, out var parsedAtmo))
        {
            baseAtmo = raw.IsLight ? nameof(ThemeType.Light) : nameof(ThemeType.Midnight);
            warnings.Add($"Неизвестная атмосфера «{raw.BaseAtmosphere}», применён фолбэк «{baseAtmo}».");
        }
        else
        {
            baseAtmo = parsedAtmo.ToString();
        }

        // Typography validation
        var typo = raw.Typography ?? new ThemeTypographyTokens();
        var fontPreset = AllowedFontPresets.Contains(typo.FontPreset ?? string.Empty)
            ? AllowedFontPresets.First(f => f.Equals(typo.FontPreset, StringComparison.OrdinalIgnoreCase))
            : "Manrope";
        var scale = Math.Clamp(double.IsFinite(typo.Scale) ? typo.Scale : 1.0, 0.9, 1.15);

        // Shape tokens clamping
        var shape = raw.Shape ?? new ThemeShapeTokens();
        var cardRadius = Math.Clamp(double.IsFinite(shape.CardRadius) ? shape.CardRadius : 16, 6, 28);
        var controlRadius = Math.Clamp(double.IsFinite(shape.ControlRadius) ? shape.ControlRadius : 10, 4, 20);
        var dockRadius = Math.Clamp(double.IsFinite(shape.DockRadius) ? shape.DockRadius : 22, 10, 30);

        // Effects clamping
        var effects = raw.Effects ?? new ThemeEffectsTokens();
        var shadowIntensity = Math.Clamp(double.IsFinite(effects.ShadowIntensity) ? effects.ShadowIntensity : 1.0, 0.0, 1.5);
        var cardOpacity = Math.Clamp(double.IsFinite(effects.CardOpacity) ? effects.CardOpacity : 0.85, 0.55, 0.98);
        var animSpeed = Math.Clamp(double.IsFinite(effects.AnimationSpeed) ? effects.AnimationSpeed : 1.0, 0.4, 1.6);
        var iconStyle = !string.IsNullOrWhiteSpace(effects.IconStyle) && AllowedIconStyles.Contains(effects.IconStyle)
            ? effects.IconStyle.ToLowerInvariant()
            : "filled";

        if (errors.Count > 0)
            return new ThemeValidationResult(false, null, errors, warnings);

        var sanitized = new ThemeDefinition
        {
            SchemaVersion = 1,
            Id = cleanId,
            Name = cleanName,
            NameEn = cleanNameEn,
            Author = cleanAuthor,
            Version = cleanVersion,
            Description = cleanDesc,
            IsLight = raw.IsLight,
            BaseAtmosphere = baseAtmo,
            IsBuiltIn = raw.IsBuiltIn,
            SourcePath = raw.SourcePath,
            Colors = new ThemeColorTokens
            {
                BgTop = bgTop!,
                BgBottom = bgBottom!,
                Surface = surface!,
                SurfaceElevated = surfaceElevated,
                AccentPrimary = accentPrimary!,
                AccentSecondary = accentSecondary!,
                TextPrimary = textPrimary,
                TextSecondary = textSecondary,
                TextMuted = textMuted,
                Border = border,
                NebulaPrimary = nebulaPrimary!,
                NebulaSecondary = nebulaSecondary!,
                ParticlePrimary = particlePrimary!,
                ParticleSecondary = particleSecondary!,
                StateHover = stateHover,
                StateActive = stateActive,
                StateDisabled = stateDisabled
            },
            Typography = new ThemeTypographyTokens
            {
                FontPreset = fontPreset,
                Scale = scale
            },
            Shape = new ThemeShapeTokens
            {
                CardRadius = cardRadius,
                ControlRadius = controlRadius,
                DockRadius = dockRadius
            },
            Effects = new ThemeEffectsTokens
            {
                ShadowIntensity = shadowIntensity,
                CardOpacity = cardOpacity,
                AnimationsEnabled = effects.AnimationsEnabled,
                AnimationSpeed = animSpeed,
                IconStyle = iconStyle
            }
        };

        return new ThemeValidationResult(true, sanitized, errors, warnings);
    }

    public static string SanitizeSlug(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

        // Strip any path separators or parent segments first
        var clean = raw.Replace('\\', '-').Replace('/', '-').Replace("..", string.Empty).Trim().ToLowerInvariant();
        clean = NonSlugCharsRegex().Replace(clean, "-");
        while (clean.Contains("--", StringComparison.Ordinal))
            clean = clean.Replace("--", "-", StringComparison.Ordinal);
        clean = clean.Trim('-');

        if (clean.Length > 42)
            clean = clean[..42].TrimEnd('-');

        if (string.IsNullOrWhiteSpace(clean) || ReservedWindowsNames.Contains(clean))
            return string.Empty;

        return clean;
    }

    public static string SanitizeText(string? input, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        // Remove HTML/XML tags and non-printable control characters
        var noHtml = HtmlTagRegex().Replace(input, string.Empty);
        var sb = new StringBuilder(Math.Min(noHtml.Length, maxLength));
        foreach (var ch in noHtml)
        {
            if (char.IsControl(ch)) continue;
            sb.Append(ch);
            if (sb.Length >= maxLength) break;
        }

        return sb.ToString().Trim();
    }

    public static bool TryParseHexColor(string? value, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim();
        if (!HexColorRegex().IsMatch(trimmed)) return false;
        return Color.TryParse(trimmed, out color);
    }

    private static string? ValidateRequiredHex(string? value, string fieldName, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"Поле «{fieldName}» обязательно (ожидается HEX-цвет, например #2563EB).");
            return null;
        }

        if (!TryParseHexColor(value, out _))
        {
            errors.Add($"Поле «{fieldName}»: некорректный HEX-цвет «{SanitizeText(value, 24)}» (формат #RGB, #RRGGBB или #AARRGGBB).");
            return null;
        }

        return value.Trim().ToUpperInvariant();
    }

    private static string? ValidateOptionalHex(string? value, string fieldName, string? fallback, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        if (!TryParseHexColor(value, out _))
        {
            errors.Add($"Поле «{fieldName}»: некорректный HEX-цвет «{SanitizeText(value, 24)}».");
            return fallback;
        }

        return value.Trim().ToUpperInvariant();
    }

    private static ThemeValidationResult Fail(string message) =>
        new(false, null, [message], []);
}
