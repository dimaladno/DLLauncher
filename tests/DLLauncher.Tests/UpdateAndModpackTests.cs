using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services;
using Xunit;

namespace DLLauncher.Tests;

public sealed class UpdateAndModpackTests : IDisposable
{
    private readonly string _tempRoot;

    public UpdateAndModpackTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dl-upd-pack-tests-{Guid.NewGuid():N}");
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

    [Theory]
    [InlineData("3.2.0", "v3.3.0", true)]
    [InlineData("3.2.0", "3.2.1", true)]
    [InlineData("3.3.0", "v3.3.0", false)]
    [InlineData("3.3.0", "v3.2.9", false)]
    [InlineData("3.2.0", "v3.3.0-beta.1", true)]
    [InlineData("3.2.0", "invalid-tag", false)]
    public void UpdateService_IsNewerVersionEvaluatesSemVerCorrectly(string curStr, string tag, bool expectedNewer)
    {
        var cur = Version.Parse(curStr);
        var actual = UpdateService.IsNewerVersion(cur, tag, out _);
        Assert.Equal(expectedNewer, actual);
    }

    [Fact]
    public void UpdateService_PickBestAssetSelectsCorrectBinaryPerPlatform()
    {
        var assets = new List<GitHubAssetInfo>
        {
            new("DL-Launcher-Setup.exe", "https://example.test/setup.exe", 18_000_000),
            new("DLLauncher-win-x64.exe", "https://example.test/win.exe", 23_000_000),
            new("DL-Launcher-x86_64.AppImage", "https://example.test/linux.AppImage", 24_000_000),
            new("DL-Launcher-macOS-arm64.dmg", "https://example.test/mac-arm64.dmg", 25_000_000),
            new("DL-Launcher-macOS-x64.dmg", "https://example.test/mac-x64.dmg", 25_000_000)
        };

        var win = UpdateService.PickBestAsset(assets, isWindows: true, isMacOs: false, isArm64: false);
        var linux = UpdateService.PickBestAsset(assets, isWindows: false, isMacOs: false, isArm64: false);
        var macArm = UpdateService.PickBestAsset(assets, isWindows: false, isMacOs: true, isArm64: true);
        var macX64 = UpdateService.PickBestAsset(assets, isWindows: false, isMacOs: true, isArm64: false);

        Assert.Equal("DLLauncher-win-x64.exe", win?.Name);
        Assert.Equal("DL-Launcher-x86_64.AppImage", linux?.Name);
        Assert.Equal("DL-Launcher-macOS-arm64.dmg", macArm?.Name);
        Assert.Equal("DL-Launcher-macOS-x64.dmg", macX64?.Name);
    }

    [Fact]
    public void UpdateService_WindowsFallsBackToSetupExeWhenPortableMissing()
    {
        var assets = new List<GitHubAssetInfo>
        {
            new("DL-Launcher-Setup.exe", "https://example.test/setup.exe", 18_000_000),
            new("DL-Launcher-x86_64.AppImage", "https://example.test/linux.AppImage", 24_000_000)
        };

        var win = UpdateService.PickBestAsset(assets, isWindows: true, isMacOs: false, isArm64: false);
        Assert.Equal("DL-Launcher-Setup.exe", win?.Name);
    }

    [Fact]
    public void UpdateService_ParseExpectedSha256MatchesAssetCorrectly()
    {
        var hash = new string('a', 64);
        var sums = $"{new string('b', 64)}  DL-Launcher-Setup.exe\n{hash}  DLLauncher-win-x64.exe\n";
        Assert.Equal(hash, UpdateService.ParseExpectedSha256(sums, "DLLauncher-win-x64.exe"));
        Assert.Null(UpdateService.ParseExpectedSha256(sums, "missing.exe"));
    }

    [Theory]
    [InlineData("https://github.com/dimaladno/DLLauncher/releases/tag/v4.0.2", "v4.0.2")]
    [InlineData("https://github.com/dimaladno/DLLauncher/releases/tag/v4.1.0?foo=bar", "v4.1.0")]
    [InlineData("https://github.com/dimaladno/DLLauncher/releases", null)]
    public void UpdateService_ParseTagFromReleaseUrlExtractsReleaseTag(string url, string? expected)
    {
        Assert.Equal(expected, UpdateService.ParseTagFromReleaseUrl(url));
    }

    [Theory]
    [InlineData("https://github.com/dimaladno/DLLauncher/releases/download/v4.1.0/DLLauncher-win-x64.exe", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset-123/asset", true)]
    [InlineData("https://release-assets.githubusercontent.com/github-production-release-asset/asset", true)]
    [InlineData("http://github.com/dimaladno/DLLauncher/releases/download/v4.1.0/DLLauncher-win-x64.exe", false)]
    [InlineData("https://github.com/evil/DLLauncher/releases/download/v4.1.0/DLLauncher-win-x64.exe", false)]
    [InlineData("https://evil.example.com/payload.exe", false)]
    public void UpdateService_IsTrustedReleaseUrlEnforcesOfficialHttpsOrigins(string url, bool expected)
    {
        Assert.Equal(expected, UpdateService.IsTrustedReleaseUrl(url));
    }

    [Fact]
    public void UpdateService_ParseAssetsFromExpandedHtmlExtractsUniqueDownloadUrls()
    {
        var html = @"
            <a href=""/dimaladno/DLLauncher/releases/download/v4.0.2/DLLauncher-win-x64.exe"">win</a>
            <a href=""/dimaladno/DLLauncher/releases/download/v4.0.2/DLLauncher-win-x64.exe"">dup</a>
            <a href=""/dimaladno/DLLauncher/releases/download/v4.0.2/SHA256SUMS.txt"">sums</a>
            <a href=""/dimaladno/DLLauncher/releases/download/v4.0.2/DL-Launcher-x86_64.AppImage"">linux</a>";

        var assets = UpdateService.ParseAssetsFromExpandedHtml(html);

        Assert.Equal(3, assets.Count);
        Assert.Contains(assets, a => a.Name == "DLLauncher-win-x64.exe" && a.DownloadUrl == "https://github.com/dimaladno/DLLauncher/releases/download/v4.0.2/DLLauncher-win-x64.exe");
        Assert.Contains(assets, a => a.Name == "SHA256SUMS.txt");
        Assert.Contains(assets, a => a.Name == "DL-Launcher-x86_64.AppImage");
    }

    [Fact]
    public async Task ModpackService_ExportAndImportDlPackRoundTripPreservesModsAndMetadata()
    {
        var srcRoot = Path.Combine(_tempRoot, "src");
        var dstRoot = Path.Combine(_tempRoot, "dst");
        var srcSettings = new SettingsService(srcRoot);
        await srcSettings.LoadAsync();

        var profile = new LaunchProfile
        {
            Id = "test-pack",
            Name = "DL Friends SMP",
            MinecraftVersion = "1.21.4",
            PrimaryLoader = LoaderType.Fabric,
            PrimaryLoaderVersion = "0.16.10",
            CustomMaxRamMb = 6144
        };

        var profDir = srcSettings.GetProfileDirectory(profile);
        Directory.CreateDirectory(Path.Combine(profDir, "mods"));
        Directory.CreateDirectory(Path.Combine(profDir, "config"));
        await File.WriteAllBytesAsync(Path.Combine(profDir, "mods", "sodium-fabric.jar"), new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x01, 0x02 });
        await File.WriteAllTextAsync(Path.Combine(profDir, "config", "sodium-options.json"), "{\"fps\":240}");

        var packPath = Path.Combine(_tempRoot, "friends.dlpack");
        var exporter = new ModpackService(srcSettings);
        var (exportOk, modCount, _) = await exporter.ExportProfileAsync(profile, packPath, "dimaladno");

        Assert.True(exportOk);
        Assert.Equal(1, modCount);
        Assert.True(File.Exists(packPath));

        var dstSettings = new SettingsService(dstRoot);
        await dstSettings.LoadAsync();
        var importer = new ModpackService(dstSettings);
        var (importOk, importedProfile, extracted, _) = await importer.ImportDlPackAsync(packPath);

        Assert.True(importOk);
        Assert.NotNull(importedProfile);
        Assert.Equal("DL Friends SMP", importedProfile!.Name);
        Assert.Equal("1.21.4", importedProfile.MinecraftVersion);
        Assert.Equal(LoaderType.Fabric, importedProfile.PrimaryLoader);
        Assert.Equal(6144, importedProfile.CustomMaxRamMb);
        Assert.Equal(2, extracted);

        var importedDir = dstSettings.GetProfileDirectory(importedProfile);
        Assert.True(File.Exists(Path.Combine(importedDir, "mods", "sodium-fabric.jar")));
        Assert.True(File.Exists(Path.Combine(importedDir, "config", "sodium-options.json")));
    }

    [Fact]
    public async Task ModpackService_ImportBlocksZipSlipPathTraversal()
    {
        var dstRoot = Path.Combine(_tempRoot, "zipslip-dst");
        var dstSettings = new SettingsService(dstRoot);
        await dstSettings.LoadAsync();

        var evilPack = Path.Combine(_tempRoot, "evil.dlpack");
        using (var zip = ZipFile.Open(evilPack, ZipArchiveMode.Create))
        {
            var m = zip.CreateEntry("dlpack.json");
            using (var sw = new StreamWriter(m.Open()))
                sw.Write("{\"packName\":\"Safe\",\"minecraftVersion\":\"1.21.4\",\"primaryLoader\":\"Fabric\"}");

            var bad = zip.CreateEntry("overrides/../../escaped_pwn.txt");
            using (var sw = new StreamWriter(bad.Open()))
                sw.Write("pwned");

            var good = zip.CreateEntry("overrides/mods/legit.jar");
            using (var sw = new StreamWriter(good.Open()))
                sw.Write("ok");
        }

        var importer = new ModpackService(dstSettings);
        var (ok, profile, extracted, _) = await importer.ImportDlPackAsync(evilPack);

        Assert.True(ok);
        Assert.NotNull(profile);
        Assert.Equal(1, extracted);
        Assert.False(File.Exists(Path.Combine(_tempRoot, "escaped_pwn.txt")));
        Assert.False(File.Exists(Path.Combine(dstRoot, "escaped_pwn.txt")));
    }

    [Fact]
    public async Task ModpackService_ImportsModrinthMrPackManifestAndOverrides()
    {
        var dstRoot = Path.Combine(_tempRoot, "mrpack-dst");
        var dstSettings = new SettingsService(dstRoot);
        await dstSettings.LoadAsync();

        var mrPack = Path.Combine(_tempRoot, "fabulously.mrpack");
        using (var zip = ZipFile.Open(mrPack, ZipArchiveMode.Create))
        {
            var idx = zip.CreateEntry("modrinth.index.json");
            using (var sw = new StreamWriter(idx.Open()))
                sw.Write("{\"name\":\"Fabulously Optimized\",\"dependencies\":{\"minecraft\":\"1.21.4\",\"fabric-loader\":\"0.16.10\"}}");

            var cfg = zip.CreateEntry("overrides/config/iris.properties");
            using (var sw = new StreamWriter(cfg.Open()))
                sw.Write("enableShaders=true");
        }

        var importer = new ModpackService(dstSettings);
        var (ok, profile, extracted, _) = await importer.ImportDlPackAsync(mrPack);

        Assert.True(ok);
        Assert.NotNull(profile);
        Assert.Equal("Fabulously Optimized", profile!.Name);
        Assert.Equal("1.21.4", profile.MinecraftVersion);
        Assert.Equal(LoaderType.Fabric, profile.PrimaryLoader);
        Assert.Equal(1, extracted);
    }
}
