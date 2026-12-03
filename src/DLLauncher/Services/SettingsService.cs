using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services;

/// <summary>
/// Unified root configuration service: places game files, mods/, resourcepacks/, shaderpacks/,
/// and launcher data right inside the SAME root directory as DLLauncher.exe (with automatic fallback
/// to %LOCALAPPDATA%\DLLauncher only if the exe sits inside a read-only OS directory).
/// </summary>
public sealed class SettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly SemaphoreSlim _ioLock = new(1, 1);

    public LauncherConfig Config { get; private set; } = new();
    public string RootDirectory { get; }
    public string AppDataRoot { get; }
    public string ConfigFilePath { get; }
    public string CacheDirectory { get; }
    public string LogsDirectory { get; }
    public string ServersDirectory { get; }

    public event EventHandler<LauncherConfig>? SettingsChanged;

    public SettingsService()
    {
        RootDirectory = ResolveWritableLauncherRoot();
        AppDataRoot = Path.Combine(RootDirectory, "data");
        ConfigFilePath = Path.Combine(AppDataRoot, "config.json");
        CacheDirectory = Path.Combine(AppDataRoot, "cache");
        LogsDirectory = Path.Combine(AppDataRoot, "logs");
        ServersDirectory = Path.Combine(RootDirectory, "servers");

        EnsureDirectories();
    }

    private static string ResolveWritableLauncherRoot()
    {
        // Prefer the exact directory where DLLauncher.exe resides so launcher + mods/ live in ONE root!
        var exeDir = AppContext.BaseDirectory?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.IsNullOrWhiteSpace(exeDir))
        {
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            var isProtectedDir =
                (!string.IsNullOrWhiteSpace(pf) && exeDir.StartsWith(pf, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(pfx86) && exeDir.StartsWith(pfx86, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(winDir) && exeDir.StartsWith(winDir, StringComparison.OrdinalIgnoreCase));

            if (!isProtectedDir && CanWriteToDirectory(exeDir))
                return exeDir;
        }

        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localApp))
            localApp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        return Path.Combine(localApp, "DLLauncher");
    }

    private static bool CanWriteToDirectory(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".dl_write_probe");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void EnsureDirectories()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(AppDataRoot);
        Directory.CreateDirectory(CacheDirectory);
        Directory.CreateDirectory(LogsDirectory);
        // Create mods, resourcepacks, and shaderpacks right in the unified root next to DLLauncher.exe!
        Directory.CreateDirectory(Path.Combine(RootDirectory, "mods"));
        Directory.CreateDirectory(Path.Combine(RootDirectory, "resourcepacks"));
        Directory.CreateDirectory(Path.Combine(RootDirectory, "shaderpacks"));
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct);
        try
        {
            EnsureDirectories();

            if (!File.Exists(ConfigFilePath))
            {
                Config = new LauncherConfig();
                Config.Game.GameDirectory = RootDirectory;
                NormalizeConfig();
                await SaveInternalAsync(ct);
                return;
            }

            var json = await File.ReadAllTextAsync(ConfigFilePath, ct);
            var loaded = JsonSerializer.Deserialize<LauncherConfig>(json, JsonOptions);
            Config = loaded ?? new LauncherConfig();

            NormalizeConfig();
        }
        catch
        {
            Config = new LauncherConfig();
            Config.Game.GameDirectory = RootDirectory;
            NormalizeConfig();
        }
        finally
        {
            _ioLock.Release();
        }

        SettingsChanged?.Invoke(this, Config);
    }

    public async Task SaveAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct);
        try
        {
            NormalizeConfig();
            await SaveInternalAsync(ct);
            ApplyAutoStartSetting();
        }
        finally
        {
            _ioLock.Release();
        }

        SettingsChanged?.Invoke(this, Config);
    }

    public async Task ResetToDefaultsAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct);
        try
        {
            Config = new LauncherConfig();
            Config.Game.GameDirectory = RootDirectory;
            NormalizeConfig();
            await SaveInternalAsync(ct);
            ApplyAutoStartSetting();
        }
        finally
        {
            _ioLock.Release();
        }

        SettingsChanged?.Invoke(this, Config);
    }

    /// <summary>
    /// Places mods/, saves/, resourcepacks/, and shaderpacks/ directly inside the unified GameDirectory
    /// (which defaults to RootDirectory right next to DLLauncher.exe).
    /// </summary>
    public string GetProfileDirectory(LaunchProfile profile)
    {
        var dir = string.IsNullOrWhiteSpace(Config.Game.GameDirectory)
            ? RootDirectory
            : Config.Game.GameDirectory;

        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "mods"));
        return dir;
    }

    private async Task SaveInternalAsync(CancellationToken ct)
    {
        EnsureDirectories();
        var tempPath = ConfigFilePath + ".tmp";
        var json = JsonSerializer.Serialize(Config, JsonOptions);
        await File.WriteAllTextAsync(tempPath, json, ct);
        File.Move(tempPath, ConfigFilePath, overwrite: true);
    }

    private void NormalizeConfig()
    {
        if (Config.Accounts.Count == 0)
            Config.Accounts.Add(AccountProfile.CreateDefault());

        if (!Config.Accounts.Any(a => a.IsPrimary))
            Config.Accounts[0].IsPrimary = true;

        if (Config.Profiles.Count == 0)
            Config.Profiles.Add(LaunchProfile.CreateDefault());

        if (Config.Profiles.All(p => p.Id != Config.SelectedProfileId))
            Config.SelectedProfileId = Config.Profiles[0].Id;

        Config.Game.MinRamMb = Math.Clamp(Config.Game.MinRamMb, 512, 32768);
        Config.Game.MaxRamMb = Math.Clamp(Config.Game.MaxRamMb, Config.Game.MinRamMb, 65536);
        Config.Downloads.MaxConcurrentDownloads = Math.Clamp(Config.Downloads.MaxConcurrentDownloads, 1, 32);
        Config.Appearance.CardOpacity = Math.Clamp(Config.Appearance.CardOpacity, 0.55, 0.98);
        Config.Appearance.TargetFps = Config.Appearance.TargetFps is 15 or 30 or 60 ? Config.Appearance.TargetFps : 60;

        if (!Config.Appearance.HasAppliedHardwarePreset && Config.Appearance.AutoDetectHardware)
        {
            var hw = HardwareProfileService.Detect();
            if (hw.RecommendLowEndMode)
            {
                Config.Appearance.LowGpuMode = true;
                Config.Appearance.BlurEnabled = false;
                Config.Appearance.AnimationsEnabled = false;
                Config.Appearance.TargetFps = 15;
            }
            else if (hw.Tier == HardwareTier.Balanced)
            {
                Config.Appearance.TargetFps = 30;
            }
            Config.Appearance.HasAppliedHardwarePreset = true;
        }

        if (string.IsNullOrWhiteSpace(Config.Game.GameDirectory))
            Config.Game.GameDirectory = RootDirectory;

        var envSkinUrl = EnvConfig.Get("DL_SKIN_SERVER_URL");
        if (!string.IsNullOrWhiteSpace(envSkinUrl) &&
            string.Equals(Config.Launcher.SkinServerUrl, "http://localhost:5180", StringComparison.OrdinalIgnoreCase))
        {
            Config.Launcher.SkinServerUrl = envSkinUrl;
        }
    }

    private void ApplyAutoStartSetting()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                if (string.IsNullOrWhiteSpace(startupDir)) return;
                var scriptPath = Path.Combine(startupDir, "DLLauncher.cmd");

                if (Config.Launcher.AutoStartWithOs)
                {
                    var exePath = Environment.ProcessPath;
                    if (!string.IsNullOrWhiteSpace(exePath))
                        File.WriteAllText(scriptPath, $"@echo off\r\nstart \"\" \"{exePath}\"\r\n");
                }
                else if (File.Exists(scriptPath))
                {
                    File.Delete(scriptPath);
                }
            }
        }
        catch { /* ignore */ }
    }
}
