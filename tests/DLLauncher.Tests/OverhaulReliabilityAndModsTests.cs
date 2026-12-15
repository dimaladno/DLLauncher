using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services;
using DLLauncher.ViewModels;
using Xunit;

namespace DLLauncher.Tests;

public sealed class OverhaulReliabilityAndModsTests : IDisposable
{
    private readonly string _tempRoot;

    public OverhaulReliabilityAndModsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dl-overhaul-tests-{Guid.NewGuid():N}");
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
    public async Task SettingsService_CreatesRollingBakQuarantinesCorruptAndRestoresFromBak()
    {
        var settings = new SettingsService(_tempRoot);
        await settings.LoadAsync();

        settings.Config.Appearance.Theme = ThemeType.Aurora;
        settings.Config.Game.MaxRamMb = 6144;
        await settings.SaveAsync();
        // Save a second time so config.json.bak captures the saved Aurora/6144 state
        await settings.SaveAsync();

        Assert.True(File.Exists(settings.ConfigFilePath + ".bak"));

        // Corrupt live config.json
        await File.WriteAllTextAsync(settings.ConfigFilePath, "{ corrupted_json: [");

        var reloaded = new SettingsService(_tempRoot);
        await reloaded.LoadAsync();

        var quarantined = Directory.GetFiles(Path.GetDirectoryName(settings.ConfigFilePath)!, "config.json.corrupted.*");
        Assert.NotEmpty(quarantined);
        Assert.Equal(ThemeType.Aurora, reloaded.Config.Appearance.Theme);
        Assert.Equal(6144, reloaded.Config.Game.MaxRamMb);
    }

    [Fact]
    public async Task SettingsService_ExportAndImportBackupRoundTripScrubsApiKey()
    {
        var settings = new SettingsService(_tempRoot);
        await settings.LoadAsync();

        settings.Config.Appearance.Theme = ThemeType.Sakura;
        settings.Config.Game.MaxRamMb = 8192;
        settings.Config.Launcher.CurseForgeApiKey = "super-secret-cf-token";
        await settings.SaveAsync();

        var backupPath = Path.Combine(_tempRoot, "my-backup.json");
        await settings.ExportBackupAsync(backupPath);

        Assert.True(File.Exists(backupPath));
        var exportedText = await File.ReadAllTextAsync(backupPath);
        Assert.DoesNotContain("super-secret-cf-token", exportedText, StringComparison.Ordinal);
        // Live config keeps its in-memory key untouched
        Assert.Equal("super-secret-cf-token", settings.Config.Launcher.CurseForgeApiKey);

        await settings.ResetToDefaultsAsync();
        Assert.NotEqual(ThemeType.Sakura, settings.Config.Appearance.Theme);

        var (ok, msg) = await settings.ImportBackupAsync(backupPath);
        Assert.True(ok, msg);
        Assert.Equal(ThemeType.Sakura, settings.Config.Appearance.Theme);
        Assert.Equal(8192, settings.Config.Game.MaxRamMb);
        Assert.True(File.Exists(settings.ConfigFilePath + ".pre-restore.bak"));
    }

    [Fact]
    public async Task SettingsService_ImportBackupRejectsInvalidOrMissingFiles()
    {
        var settings = new SettingsService(_tempRoot);
        await settings.LoadAsync();

        var (missingOk, _) = await settings.ImportBackupAsync(Path.Combine(_tempRoot, "does-not-exist.json"));
        Assert.False(missingOk);

        var badPath = Path.Combine(_tempRoot, "broken.json");
        await File.WriteAllTextAsync(badPath, "{ not valid json");
        var (badOk, _) = await settings.ImportBackupAsync(badPath);
        Assert.False(badOk);
    }

    [Fact]
    public async Task SettingsService_RunIntegrityCheckDetectsZeroByteArchive()
    {
        var settings = new SettingsService(_tempRoot);
        await settings.LoadAsync();

        var okSummary = await settings.RunIntegrityCheckAsync();
        Assert.StartsWith("Целостность в порядке", okSummary);

        var rpDir = Path.Combine(settings.Config.Game.GameDirectory, "resourcepacks");
        Directory.CreateDirectory(rpDir);
        await File.WriteAllBytesAsync(Path.Combine(rpDir, "broken-pack.zip"), Array.Empty<byte>());

        var issueSummary = await settings.RunIntegrityCheckAsync();
        Assert.StartsWith("Обнаружено проблем: 1", issueSummary);
        Assert.Contains("broken-pack.zip", issueSummary);
    }

    [Fact]
    public async Task ModService_ScansAndTogglesModsResourcePacksShadersAndDatapacks()
    {
        var settings = new SettingsService(_tempRoot);
        await settings.LoadAsync();
        var downloads = new DownloadService(settings);
        using var modService = new ModService(settings, downloads);

        var profile = settings.Config.Profiles[0];
        var profileDir = settings.GetProfileDirectory(profile);

        CreateZipWithEntry(Path.Combine(profileDir, "mods", "sodium.jar"),
            "fabric.mod.json",
            "{\"id\":\"sodium\",\"name\":\"Sodium\",\"version\":\"0.6.5\",\"description\":\"Fast renderer\"}");

        CreateZipWithEntry(Path.Combine(profileDir, "resourcepacks", "faithful.zip"),
            "pack.mcmeta",
            "{\"pack\":{\"pack_format\":46,\"description\":\"Crisp 32x textures\"}}");

        CreateZipWithEntry(Path.Combine(profileDir, "shaderpacks", "complementary.zip.disabled"),
            "pack.mcmeta",
            "{\"pack\":{\"pack_format\":34,\"description\":\"Balanced shaders\"}}");

        CreateZipWithEntry(Path.Combine(profileDir, "datapacks", "terralith.zip"),
            "pack.mcmeta",
            "{\"pack\":{\"pack_format\":61,\"description\":\"Worldgen overhaul\"}}");

        var installed = await modService.ScanInstalledModsAsync(profile);

        Assert.Equal(4, installed.Count);

        var sodium = Assert.Single(installed, m => m.ContentType == ModContentType.Mod);
        Assert.Equal("Sodium", sodium.Name);
        Assert.Equal("0.6.5", sodium.Version);
        Assert.True(sodium.IsEnabled);

        Assert.Equal("v0.6.5", sodium.VersionBadge);

        var rp = Assert.Single(installed, m => m.ContentType == ModContentType.ResourcePack);
        Assert.Equal("Crisp 32x textures", rp.Description);
        Assert.Equal("fmt 46", rp.Version);
        Assert.Equal("fmt 46", rp.VersionBadge);
        Assert.True(rp.IsEnabled);

        var shader = Assert.Single(installed, m => m.ContentType == ModContentType.Shader);
        Assert.False(shader.IsEnabled);

        Assert.Single(installed, m => m.ContentType == ModContentType.Datapack);

        // Toggle .zip resource pack -> .zip.disabled -> .zip
        rp = await modService.ToggleModAsync(rp); Assert.NotNull(rp);
        Assert.False(rp.IsEnabled);
        Assert.EndsWith(".zip.disabled", rp.FullPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(rp.FullPath));

        rp = await modService.ToggleModAsync(rp); Assert.NotNull(rp);
        Assert.True(rp.IsEnabled);
        Assert.EndsWith(".zip", rp.FullPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(rp.FullPath));
    }

    [Fact]
    public void ModService_AnalyzeCompatibilitySkipsNonModContentOnVanillaProfile()
    {
        var settings = new SettingsService(_tempRoot);
        var downloads = new DownloadService(settings);
        using var modService = new ModService(settings, downloads);

        var vanillaProfile = new LaunchProfile
        {
            Name = "Vanilla",
            MinecraftVersion = "1.21.4",
            PrimaryLoader = LoaderType.Vanilla
        };

        var items = new[]
        {
            new InstalledMod { Name = "Faithful", FileName = "faithful.zip", ContentType = ModContentType.ResourcePack, IsEnabled = true },
            new InstalledMod { Name = "BSL", FileName = "bsl.zip", ContentType = ModContentType.Shader, IsEnabled = true },
            new InstalledMod { Name = "Sodium", FileName = "sodium.jar", ContentType = ModContentType.Mod, DetectedLoader = LoaderType.Fabric, IsEnabled = true }
        };

        var warnings = modService.AnalyzeCompatibility(vanillaProfile, items);

        // Only the Fabric mod should trigger a Vanilla incompatibility warning, not the resource pack or shader
        Assert.Single(warnings);
        Assert.Equal("Sodium", warnings[0].ModName);
    }

    [Fact]
    public async Task ModsViewModel_FiltersSortsAndEnforcesTwoStepDeleteConfirmation()
    {
        var settings = new SettingsService(_tempRoot);
        await settings.LoadAsync();
        var downloads = new DownloadService(settings);
        using var modService = new ModService(settings, downloads);
        var modpackService = new ModpackService(settings);

        var profile = settings.Config.Profiles[0];
        var profileDir = settings.GetProfileDirectory(profile);

        var modPath = Path.Combine(profileDir, "mods", "iris.jar");
        CreateZipWithEntry(modPath, "fabric.mod.json", "{\"id\":\"iris\",\"name\":\"Iris Shaders\",\"version\":\"1.8.0\"}");
        CreateZipWithEntry(Path.Combine(profileDir, "resourcepacks", "vanilla-tweaks.zip"),
            "pack.mcmeta", "{\"pack\":{\"pack_format\":46,\"description\":\"Tweaks\"}}");

        var vm = new ModsViewModel(settings, modService, modpackService, (_, _, _) => { });
        vm.ActiveProfile = profile;
        await vm.ReloadInstalledCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.InstalledMods.Count);
        Assert.Equal(2, vm.FilteredInstalledMods.Count);

        vm.SetInstalledTypeFilterCommand.Execute("ResourcePack");
        Assert.Single(vm.FilteredInstalledMods);
        Assert.Equal(ModContentType.ResourcePack, vm.FilteredInstalledMods[0].ContentType);

        vm.SetInstalledTypeFilterCommand.Execute("All");
        vm.InstalledSearchQuery = "iris";
        Assert.Single(vm.FilteredInstalledMods);
        Assert.Equal("Iris Shaders", vm.FilteredInstalledMods[0].Name);

        // 2-step delete confirmation: Request -> Cancel keeps file intact
        var iris = vm.FilteredInstalledMods[0];
        vm.RequestDeleteModCommand.Execute(iris);
        Assert.True(vm.HasPendingDelete);
        Assert.Equal(iris, vm.PendingDeleteMod);

        vm.CancelDeleteModCommand.Execute(null);
        Assert.False(vm.HasPendingDelete);
        Assert.True(File.Exists(modPath));

        // Request -> Confirm removes file from disk and collection
        vm.RequestDeleteModCommand.Execute(iris);
        await vm.ConfirmDeleteModCommand.ExecuteAsync(null);
        Assert.False(vm.HasPendingDelete);
        Assert.False(File.Exists(modPath));
        Assert.Single(vm.InstalledMods);
    }

    [Fact]
    public void HardwareProfileService_DetectsProfileAndReducedMotionSafely()
    {
        var reduced = HardwareProfileService.IsSystemReducedMotionEnabled();
        var hw = HardwareProfileService.Detect();

        Assert.True(hw.CpuCores >= 1);
        Assert.True(hw.TotalRamGb >= 1);
        Assert.Equal(reduced, hw.SystemReducedMotion);
        Assert.False(string.IsNullOrWhiteSpace(hw.SummaryRu));
    }

    private static void CreateZipWithEntry(string zipPath, string entryName, string content)
    {
        var dir = Path.GetDirectoryName(zipPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var entry = zip.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }
}