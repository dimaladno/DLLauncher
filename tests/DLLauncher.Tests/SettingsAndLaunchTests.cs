using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services;
using Xunit;

namespace DLLauncher.Tests;

public sealed class SettingsAndLaunchTests : IDisposable
{
    private readonly string _tempRoot;

    public SettingsAndLaunchTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dl-settings-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch { /* ignore */ }
    }

    [Fact]
    public async Task SettingsService_CreatesThemesDirAndMigratesLegacyConfig()
    {
        var dataDir = Path.Combine(_tempRoot, "data");
        Directory.CreateDirectory(dataDir);

        // Write legacy v1/v2 config without configVersion or customThemeId, with out-of-range RAM
        var legacyJson = """
        {
          "game": {
            "minRamMb": 128,
            "maxRamMb": 999999
          },
          "appearance": {
            "theme": "Winter",
            "cardOpacity": 2.5,
            "targetFps": 144,
            "autoDetectHardware": false
          },
          "accounts": [
            {
              "id": "acc-1",
              "username": "Tester",
              "type": "Offline",
              "isPrimary": true
            }
          ]
        }
        """;
        await File.WriteAllTextAsync(Path.Combine(dataDir, "config.json"), legacyJson);

        var settings = new SettingsService(_tempRoot);
        await settings.LoadAsync();

        Assert.True(Directory.Exists(settings.ThemesDirectory));
        Assert.True(File.Exists(Path.Combine(settings.ThemesDirectory, "README.txt")));
        Assert.Equal(3, settings.Config.ConfigVersion);
        Assert.Equal(ThemeType.Winter, settings.Config.Appearance.Theme);
        Assert.Equal(512, settings.Config.Game.MinRamMb);
        Assert.Equal(65536, settings.Config.Game.MaxRamMb);
        Assert.Equal(0.98, settings.Config.Appearance.CardOpacity);
        Assert.Equal(60, settings.Config.Appearance.TargetFps);
        Assert.Contains(settings.Config.Accounts, a => a.Username == "Tester");
    }

    [Fact]
    public async Task SettingsService_RecoversGracefullyFromCorruptedConfigJson()
    {
        var dataDir = Path.Combine(_tempRoot, "data");
        Directory.CreateDirectory(dataDir);
        await File.WriteAllTextAsync(Path.Combine(dataDir, "config.json"), "{{{ broken json");

        var settings = new SettingsService(_tempRoot);
        await settings.LoadAsync();

        Assert.NotEmpty(settings.Config.Accounts);
        Assert.NotEmpty(settings.Config.Profiles);
        Assert.Equal(Path.Combine(_tempRoot, "game"), settings.Config.Game.GameDirectory);
        Assert.False(Directory.Exists(Path.Combine(_tempRoot, "mods")));
        Assert.True(Directory.Exists(Path.Combine(_tempRoot, "game", "mods")));
    }

    [Fact]
    public void GameLaunchService_SplitArgumentsHandlesQuotedPaths()
    {
        var raw = "-XX:+UseG1GC \"-Djava.library.path=C:\\My Games\\DL Launcher\\natives\" -Dfoo=bar";
        var args = GameLaunchService.SplitArguments(raw).ToList();

        Assert.Equal(3, args.Count);
        Assert.Equal("-XX:+UseG1GC", args[0]);
        Assert.Equal("-Djava.library.path=C:\\My Games\\DL Launcher\\natives", args[1]);
        Assert.Equal("-Dfoo=bar", args[2]);
    }

    [Fact]
    public void GameLaunchService_ApplyTokensSubstitutesAllPlaceholders()
    {
        var tokens = new Dictionary<string, string>
        {
            ["${auth_player_name}"] = "dimaladno",
            ["${version_name}"] = "1.21.4-fabric",
            ["${launcher_version}"] = "3.2.0"
        };

        var result = GameLaunchService.ApplyTokens("--user ${auth_player_name} --ver ${version_name} --lv ${launcher_version}", tokens);
        Assert.Equal("--user dimaladno --ver 1.21.4-fabric --lv 3.2.0", result);
    }

    [Theory]
    [InlineData("org.lwjgl:lwjgl:3.3.3", "org.lwjgl:lwjgl")]
    [InlineData("org.lwjgl:lwjgl:3.3.3:natives-windows", "org.lwjgl:lwjgl:natives-windows")]
    [InlineData("simple-lib", "simple-lib")]
    public void GameLaunchService_ExtractGroupArtifactKeyDeduplicatesProperly(string mavenName, string expected)
    {
        Assert.Equal(expected, GameLaunchService.ExtractGroupArtifactKey(mavenName));
    }

    [Theory]
    [InlineData("1.12.2", 8)]
    [InlineData("1.16.5", 8)]
    [InlineData("1.18.2", 17)]
    [InlineData("1.20.4", 17)]
    [InlineData("1.20.5", 21)]
    [InlineData("1.21.4", 21)]
    public void GameLaunchService_GuessJavaVersionMatchesMinecraftRequirements(string mcVersion, int expectedJava)
    {
        Assert.Equal(expectedJava, GameLaunchService.GuessJavaVersion(mcVersion));
    }

    [Fact]
    public void GameLaunchService_SafeMaxRamClampsToSystemLimits()
    {
        Assert.Equal(512, GameLaunchService.GetSafeMaxRamMb(64));
        var huge = GameLaunchService.GetSafeMaxRamMb(1024 * 1024);
        Assert.InRange(huge, 2048, GameLaunchService.GetSafeSystemRamLimitMb());
    }

    [Fact]
    public void AccountProfile_CreateDefault_GeneratesUniqueRandomDlNickname()
    {
        var a = AccountProfile.CreateDefault();
        var b = AccountProfile.CreateDefault();

        Assert.Matches(@"^DL_\d{9}$", a.Username);
        Assert.Matches(@"^DL_\d{9}$", b.Username);
        Assert.NotEqual(a.Username, b.Username);
        Assert.Equal(AccountProfile.GenerateOfflineUuid(a.Username), a.Uuid);
        Assert.Equal($"offline-{a.Uuid}", a.Id);
    }
}