using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DLLauncher.Models;

/// <summary>
/// Complete self-contained theme package (stored as a standalone .json / .dltheme.json file
/// for both the 16 built-in themes and player-created custom themes in data/themes/).
/// </summary>
public sealed class ThemeDefinition
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "midnight";
    public string Name { get; set; } = "Midnight • Обсидиан DL";
    public string NameEn { get; set; } = "Midnight Obsidian";
    public string Author { get; set; } = "DL Studio";
    public string Version { get; set; } = "1.0.0";
    public string Description { get; set; } = string.Empty;
    public bool IsLight { get; set; }

    /// <summary>
    /// Atmospheric procedural backdrop preset (e.g. Midnight, Winter, Golden, Forest, Sakura, Aurora, Light...).
    /// </summary>
    public string BaseAtmosphere { get; set; } = "Midnight";

    public ThemeColorTokens Colors { get; set; } = new();
    public ThemeTypographyTokens Typography { get; set; } = new();
    public ThemeShapeTokens Shape { get; set; } = new();
    public ThemeEffectsTokens Effects { get; set; } = new();

    [JsonIgnore]
    public bool IsBuiltIn { get; set; }

    [JsonIgnore]
    public string? SourcePath { get; set; }

    public ThemeDefinition DeepClone() => new()
    {
        SchemaVersion = SchemaVersion,
        Id = Id,
        Name = Name,
        NameEn = NameEn,
        Author = Author,
        Version = Version,
        Description = Description,
        IsLight = IsLight,
        BaseAtmosphere = BaseAtmosphere,
        IsBuiltIn = IsBuiltIn,
        SourcePath = SourcePath,
        Colors = new ThemeColorTokens
        {
            BgTop = Colors.BgTop,
            BgBottom = Colors.BgBottom,
            Surface = Colors.Surface,
            SurfaceElevated = Colors.SurfaceElevated,
            AccentPrimary = Colors.AccentPrimary,
            AccentSecondary = Colors.AccentSecondary,
            TextPrimary = Colors.TextPrimary,
            TextSecondary = Colors.TextSecondary,
            TextMuted = Colors.TextMuted,
            Border = Colors.Border,
            NebulaPrimary = Colors.NebulaPrimary,
            NebulaSecondary = Colors.NebulaSecondary,
            ParticlePrimary = Colors.ParticlePrimary,
            ParticleSecondary = Colors.ParticleSecondary,
            StateHover = Colors.StateHover,
            StateActive = Colors.StateActive,
            StateDisabled = Colors.StateDisabled
        },
        Typography = new ThemeTypographyTokens
        {
            FontPreset = Typography.FontPreset,
            Scale = Typography.Scale
        },
        Shape = new ThemeShapeTokens
        {
            CardRadius = Shape.CardRadius,
            ControlRadius = Shape.ControlRadius,
            DockRadius = Shape.DockRadius
        },
        Effects = new ThemeEffectsTokens
        {
            ShadowIntensity = Effects.ShadowIntensity,
            CardOpacity = Effects.CardOpacity,
            AnimationsEnabled = Effects.AnimationsEnabled,
            AnimationSpeed = Effects.AnimationSpeed,
            IconStyle = Effects.IconStyle
        }
    };
}

public sealed class ThemeColorTokens
{
    public string BgTop { get; set; } = "#070A11";
    public string BgBottom { get; set; } = "#0E1525";
    public string Surface { get; set; } = "#0F1523";
    public string? SurfaceElevated { get; set; }
    public string AccentPrimary { get; set; } = "#2563EB";
    public string AccentSecondary { get; set; } = "#60A5FA";
    public string? TextPrimary { get; set; }
    public string? TextSecondary { get; set; }
    public string? TextMuted { get; set; }
    public string? Border { get; set; }
    public string NebulaPrimary { get; set; } = "#3B82F6";
    public string NebulaSecondary { get; set; } = "#14B8A6";
    public string ParticlePrimary { get; set; } = "#93C5FD";
    public string ParticleSecondary { get; set; } = "#5EEAD4";
    public string? StateHover { get; set; }
    public string? StateActive { get; set; }
    public string? StateDisabled { get; set; }
}

public sealed class ThemeTypographyTokens
{
    public string FontPreset { get; set; } = "Manrope";
    public double Scale { get; set; } = 1.0;
}

public sealed class ThemeShapeTokens
{
    public double CardRadius { get; set; } = 16;
    public double ControlRadius { get; set; } = 10;
    public double DockRadius { get; set; } = 22;
}

public sealed class ThemeEffectsTokens
{
    public double ShadowIntensity { get; set; } = 1.0;
    public double CardOpacity { get; set; } = 0.85;
    public bool AnimationsEnabled { get; set; } = true;
    public double AnimationSpeed { get; set; } = 1.0;
    public string IconStyle { get; set; } = "filled";
}

public sealed record ThemeValidationResult(
    bool IsValid,
    ThemeDefinition? SanitizedTheme,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings)
{
    public string SummaryError => string.Join("\n", Errors);
}

public sealed record CustomThemeLoadIssue(
    string FileName,
    string ErrorMessage);
