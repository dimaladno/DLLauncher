using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services;
using Xunit;

namespace DLLauncher.Tests;

public sealed class ThemeSystemTests : IDisposable
{
    private readonly string _tempDir;

    public ThemeSystemTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"dl-theme-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { /* ignore cleanup errors */ }
    }

    [Fact]
    public void BuiltInThemes_LoadsAll16SelfContainedJsonThemes()
    {
        var svc = new ThemeService();
        var palettes = svc.GetAllPalettes();

        Assert.Equal(16, palettes.Count);
        Assert.All(palettes, p =>
        {
            Assert.True(p.IsBuiltIn);
            Assert.NotNull(p.Definition);
            Assert.False(string.IsNullOrWhiteSpace(p.EffectiveId));
            Assert.False(string.IsNullOrWhiteSpace(p.DisplayNameRu));
            Assert.False(string.IsNullOrWhiteSpace(p.DisplayNameEn));
            Assert.InRange(p.Definition!.Shape.CardRadius, 6, 28);
            Assert.InRange(p.Definition.Effects.AnimationSpeed, 0.4, 1.6);
        });

        Assert.True(svc.GetPalette(ThemeType.Light).IsLight);
        Assert.False(svc.GetPalette(ThemeType.Midnight).IsLight);
    }

    [Theory]
    [InlineData(ThemeType.Spring, ThemeType.Sakura)]
    [InlineData(ThemeType.Space, ThemeType.Aurora)]
    [InlineData(ThemeType.Emerald, ThemeType.Forest)]
    [InlineData(ThemeType.MinimalOled, ThemeType.Midnight)]
    public void LegacyThemeAliases_NormalizeCleanly(ThemeType legacy, ThemeType expected)
    {
        Assert.Equal(expected, ThemeService.NormalizeTheme(legacy));
    }

    [Fact]
    public void Validator_RejectsInvalidHexColorWithClearFieldError()
    {
        var json = """
        {
          "schemaVersion": 1,
          "id": "broken-hex",
          "name": "Broken Theme",
          "colors": {
            "bgTop": "#070A11",
            "bgBottom": "#0E1525",
            "surface": "#0F1523",
            "accentPrimary": "not-a-color",
            "accentSecondary": "#60A5FA"
          }
        }
        """;

        var res = ThemeValidator.ValidateJson(json);

        Assert.False(res.IsValid);
        Assert.Null(res.SanitizedTheme);
        Assert.Contains(res.Errors, e => e.Contains("colors.accentPrimary", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validator_RejectsOversizedThemePayload()
    {
        var oversized = "{\"name\":\"" + new string('a', ThemeValidator.MaxThemeFileBytes + 128) + "\"}";
        var res = ThemeValidator.ValidateJson(oversized);

        Assert.False(res.IsValid);
        Assert.Contains(res.Errors, e => e.Contains("64", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_SanitizesHtmlInjectionPathTraversalAndOutOfRangeValues()
    {
        var json = """
        {
          "schemaVersion": 1,
          "id": "../../Evil Theme!!",
          "name": "<script>alert(1)</script>Cyber Neon",
          "author": "<b>Hacker</b>",
          "baseAtmosphere": "UnknownAtmo",
          "colors": {
            "bgTop": "#080910",
            "bgBottom": "#101420",
            "surface": "#121728",
            "accentPrimary": "#FF00AA",
            "accentSecondary": "#00EEFF"
          },
          "shape": {
            "cardRadius": 999,
            "controlRadius": -50,
            "dockRadius": 500
          },
          "effects": {
            "shadowIntensity": 50,
            "cardOpacity": 0.1,
            "animationSpeed": 99
          }
        }
        """;

        var res = ThemeValidator.ValidateJson(json);

        Assert.True(res.IsValid);
        var t = res.SanitizedTheme!;
        Assert.DoesNotContain("..", t.Id);
        Assert.DoesNotContain("/", t.Id);
        Assert.Equal("evil-theme", t.Id);
        Assert.DoesNotContain("<script>", t.Name);
        Assert.Equal("alert(1)Cyber Neon", t.Name);
        Assert.Equal("Hacker", t.Author);
        Assert.Equal(28, t.Shape.CardRadius);
        Assert.Equal(4, t.Shape.ControlRadius);
        Assert.Equal(0.55, t.Effects.CardOpacity);
        Assert.Equal(1.5, t.Effects.ShadowIntensity);
        Assert.Equal(1.6, t.Effects.AnimationSpeed);
        Assert.NotEmpty(res.Warnings);
    }

    [Fact]
    public void Validator_RejectsReservedWindowsSlugNames()
    {
        Assert.Equal(string.Empty, ThemeValidator.SanitizeSlug("CON"));
        Assert.Equal(string.Empty, ThemeValidator.SanitizeSlug("nul"));
        Assert.Equal(string.Empty, ThemeValidator.SanitizeSlug("../.."));
    }

    [Fact]
    public async Task CustomTheme_ImportExportFolderDiscoveryAndDelete_WorksEndToEnd()
    {
        var svc = new ThemeService();
        var themesDir = Path.Combine(_tempDir, "themes");
        Directory.CreateDirectory(themesDir);

        // 1. Export a custom theme definition to an external file
        var sourceFile = Path.Combine(_tempDir, "neon-emerald.dltheme.json");
        var draft = new ThemeDefinition
        {
            Id = "neon-emerald",
            Name = "Neon Emerald",
            NameEn = "Neon Emerald",
            Author = "Tester",
            BaseAtmosphere = "Forest",
            Colors = new ThemeColorTokens
            {
                BgTop = "#05100B",
                BgBottom = "#0C2218",
                Surface = "#0E1D16",
                AccentPrimary = "#10B981",
                AccentSecondary = "#34D399"
            }
        };
        await svc.ExportThemeToFileAsync(draft, sourceFile);
        Assert.True(File.Exists(sourceFile));

        // 2. Import from external file into data/themes/
        var importRes = await svc.ImportThemeFromFileAsync(sourceFile, themesDir);
        Assert.True(importRes.IsValid);
        Assert.Single(svc.GetCustomPalettes());
        Assert.NotNull(svc.GetPaletteById("neon-emerald"));

        // 3. Also test self-contained folder package: data/themes/<folder>/theme.json
        var folderPkgDir = Path.Combine(themesDir, "solar-flare");
        Directory.CreateDirectory(folderPkgDir);
        var folderTheme = draft.DeepClone();
        folderTheme.Id = "solar-flare";
        folderTheme.Name = "Solar Flare";
        await svc.ExportThemeToFileAsync(folderTheme, Path.Combine(folderPkgDir, "theme.json"));

        // 4. Put a corrupted JSON file beside valid ones — must be gracefully reported, never crash
        await File.WriteAllTextAsync(Path.Combine(themesDir, "corrupt.json"), "{ invalid json !!!", Encoding.UTF8);

        svc.ReloadCustomThemes(themesDir);
        Assert.Equal(2, svc.GetCustomPalettes().Count);
        Assert.Single(svc.LoadIssues);
        Assert.Contains("corrupt.json", svc.LoadIssues[0].FileName);

        // 5. Delete custom theme cleanly
        Assert.True(svc.DeleteCustomTheme("neon-emerald", themesDir));
        Assert.Single(svc.GetCustomPalettes());
    }

    [Fact]
    public void ApplyThemeById_FallsBackToDefaultWhenCustomThemeMissing()
    {
        var svc = new ThemeService();

        var ok = svc.ApplyThemeById("non-existent-theme-42", ThemeType.Midnight, 0.85, true, UiDensity.Compact, out var warning);

        Assert.False(ok);
        Assert.NotNull(warning);
        Assert.Equal(ThemeType.Midnight, svc.CurrentTheme);
        Assert.Equal("midnight", svc.CurrentThemeId);
    }
}
