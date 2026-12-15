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
/// Clean 3-item root layout: keeps DLLauncher.exe clean in RootDirectory, stores launcher config/skins/themes
/// inside data/, and isolates all Minecraft files (versions, mods, saves, assets, options.txt) inside game/.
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
    public string DefaultGameDirectory { get; }
    public string AppDataRoot { get; }
    public string ConfigFilePath { get; }
    public string CacheDirectory { get; }
    public string LogsDirectory { get; }
    public string ServersDirectory { get; }
    public string ThemesDirectory { get; }

    public event EventHandler<LauncherConfig>? SettingsChanged;

    public SettingsService() : this(null)
    {
    }

    public SettingsService(string? customRootDirectory)
    {
        RootDirectory = !string.IsNullOrWhiteSpace(customRootDirectory)
            ? customRootDirectory
            : ResolveWritableLauncherRoot();
        DefaultGameDirectory = Path.Combine(RootDirectory, "game");
        AppDataRoot = Path.Combine(RootDirectory, "data");
        ConfigFilePath = Path.Combine(AppDataRoot, "config.json");
        CacheDirectory = Path.Combine(AppDataRoot, "cache");
        LogsDirectory = Path.Combine(AppDataRoot, "logs");
        ServersDirectory = Path.Combine(AppDataRoot, "servers");
        ThemesDirectory = Path.Combine(AppDataRoot, "themes");
        Config.Game.GameDirectory = DefaultGameDirectory;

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
        Directory.CreateDirectory(ThemesDirectory);

        // Keep RootDirectory super clean (only DLLauncher.exe + data/ + game/):
        // all Minecraft folders live neatly inside GameDirectory (defaulting to game/)
        var gameDir = string.IsNullOrWhiteSpace(Config.Game.GameDirectory)
            ? DefaultGameDirectory
            : Config.Game.GameDirectory;
        Directory.CreateDirectory(gameDir);
        Directory.CreateDirectory(Path.Combine(gameDir, "mods"));
        Directory.CreateDirectory(Path.Combine(gameDir, "resourcepacks"));
        Directory.CreateDirectory(Path.Combine(gameDir, "shaderpacks"));

        var themesReadme = Path.Combine(ThemesDirectory, "README.txt");
        if (!File.Exists(themesReadme))
        {
            try
            {
                File.WriteAllText(themesReadme,
                    "DL Launcher — Custom Themes Folder (data/themes/)\n" +
                    "=================================================\n" +
                    "Поместите сюда файлы тем (.json или .dltheme.json) или папки <theme-name>/theme.json.\n" +
                    "Также вы можете создавать, редактировать, импортировать и экспортировать темы\n" +
                    "прямо в лаунчере: Настройки → Оформление → Мои темы / Редактор тем.\n" +
                    "Ограничение размера файла: до 64 КБ. Невалидные файлы безопасно игнорируются.\n");
            }
            catch { /* non-fatal */ }
        }
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct);
        try
        {
            EnsureDirectories();

            if (!File.Exists(ConfigFilePath))
            {
                if (await TryRestoreFromBackupInternalAsync(ct))
                {
                    NormalizeConfig();
                    await SaveInternalAsync(ct);
                }
                else
                {
                    Config = new LauncherConfig();
                    Config.Game.GameDirectory = DefaultGameDirectory;
                    NormalizeConfig();
                    await SaveInternalAsync(ct);
                }
                return;
            }

            var json = await File.ReadAllTextAsync(ConfigFilePath, ct);
            var loaded = JsonSerializer.Deserialize<LauncherConfig>(json, JsonOptions);
            if (loaded is null)
                throw new InvalidDataException("Empty config.json payload.");

            Config = loaded;
            var migrated = NormalizeConfig();
            if (migrated)
                await SaveInternalAsync(ct);
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Warn("Settings", $"Повреждён config.json ({ex.Message}) — сохраняем копию и пробуем восстановить из резервной копии.");
            QuarantineCorruptedConfig();

            if (!await TryRestoreFromBackupInternalAsync(ct))
            {
                Config = new LauncherConfig();
                Config.Game.GameDirectory = DefaultGameDirectory;
            }

            NormalizeConfig();
            EnsureDirectories();
            try { await SaveInternalAsync(ct); } catch { /* non-fatal */ }
        }
        finally
        {
            _ioLock.Release();
        }

        SettingsChanged?.Invoke(this, Config);
    }

    private void QuarantineCorruptedConfig()
    {
        try
        {
            if (File.Exists(ConfigFilePath))
            {
                var quarantine = $"{ConfigFilePath}.corrupted.{DateTime.UtcNow:yyyyMMddHHmmss}";
                File.Copy(ConfigFilePath, quarantine, overwrite: true);
            }
        }
        catch { /* ignore */ }
    }

    private async Task<bool> TryRestoreFromBackupInternalAsync(CancellationToken ct)
    {
        var bakPath = ConfigFilePath + ".bak";
        if (!File.Exists(bakPath)) return false;
        try
        {
            var bakJson = await File.ReadAllTextAsync(bakPath, ct);
            var restored = JsonSerializer.Deserialize<LauncherConfig>(bakJson, JsonOptions);
            if (restored is null) return false;
            Config = restored;
            return true;
        }
        catch
        {
            return false;
        }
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
            Config.Game.GameDirectory = DefaultGameDirectory;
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
    /// Places mods/, saves/, resourcepacks/, and shaderpacks/ inside GameDirectory
    /// (which defaults to &lt;RootDirectory&gt;\game so the launcher root stays completely clean).
    /// </summary>
    public string GetProfileDirectory(LaunchProfile profile)
    {
        var dir = string.IsNullOrWhiteSpace(Config.Game.GameDirectory)
            ? DefaultGameDirectory
            : Config.Game.GameDirectory;

        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "mods"));
        return dir;
    }

    public async Task ExportBackupAsync(string destinationPath, CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct);
        try
        {
            NormalizeConfig();
            var dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            var savedKey = Config.Launcher.CurseForgeApiKey;
            try
            {
                Config.Launcher.CurseForgeApiKey = string.Empty;
                var json = JsonSerializer.Serialize(Config, JsonOptions);
                await File.WriteAllTextAsync(destinationPath, json, ct);
            }
            finally
            {
                Config.Launcher.CurseForgeApiKey = savedKey;
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<(bool Success, string Message)> ImportBackupAsync(string sourcePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return (false, "Файл резервной копии не найден.");

        var fi = new FileInfo(sourcePath);
        if (fi.Length == 0 || fi.Length > 2 * 1024 * 1024)
            return (false, "Некорректный размер файла резервной копии (ожидается до 2 МБ).");

        LauncherConfig? imported;
        try
        {
            var json = await File.ReadAllTextAsync(sourcePath, ct);
            imported = JsonSerializer.Deserialize<LauncherConfig>(json, JsonOptions);
            if (imported is null || imported.Game is null || imported.Appearance is null)
                return (false, "Файл не является корректной резервной копией настроек DL Launcher.");
        }
        catch (Exception ex)
        {
            return (false, $"Не удалось прочитать JSON резервной копии: {ex.Message}");
        }

        await _ioLock.WaitAsync(ct);
        try
        {
            // Keep pre-restore backup before replacing live config
            if (File.Exists(ConfigFilePath))
                File.Copy(ConfigFilePath, ConfigFilePath + ".pre-restore.bak", overwrite: true);

            Config = imported;
            NormalizeConfig();
            await SaveInternalAsync(ct);
        }
        finally
        {
            _ioLock.Release();
        }

        SettingsChanged?.Invoke(this, Config);
        return (true, $"Настройки восстановлены ({Config.Profiles.Count} проф., {Config.Accounts.Count} акк.).");
    }

    public Task<string> RunIntegrityCheckAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            EnsureDirectories();
            var issues = new System.Collections.Generic.List<string>();
            var gameDir = string.IsNullOrWhiteSpace(Config.Game.GameDirectory) ? DefaultGameDirectory : Config.Game.GameDirectory;

            if (!File.Exists(ConfigFilePath) || new FileInfo(ConfigFilePath).Length < 10)
                issues.Add("config.json отсутствует или пуст");

            var checkedArchives = 0;
            foreach (var sub in new[] { "mods", "resourcepacks", "shaderpacks", "datapacks" })
            {
                var folder = Path.Combine(gameDir, sub);
                if (!Directory.Exists(folder)) continue;
                foreach (var file in Directory.EnumerateFiles(folder))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
                        !file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        continue;

                    checkedArchives++;
                    if (new FileInfo(file).Length == 0)
                        issues.Add($"пустой файл {sub}/{Path.GetFileName(file)}");
                }
            }

            if (issues.Count == 0)
                return $"Целостность в порядке: конфиг, папки и {checkedArchives} архив(ов) модов/ресурс-паков проверены без ошибок.";

            return $"Обнаружено проблем: {issues.Count} ({string.Join("; ", issues.Take(4))}).";
        }, ct);
    }

    private async Task SaveInternalAsync(CancellationToken ct)
    {
        EnsureDirectories();
        var tempPath = ConfigFilePath + ".tmp";
        var json = JsonSerializer.Serialize(Config, JsonOptions);
        await File.WriteAllTextAsync(tempPath, json, ct);

        if (File.Exists(ConfigFilePath))
        {
            try { File.Copy(ConfigFilePath, ConfigFilePath + ".bak", overwrite: true); }
            catch { /* non-fatal */ }
        }

        File.Move(tempPath, ConfigFilePath, overwrite: true);
    }

    private bool NormalizeConfig()
    {
        var migrated = false;
        if (Config.ConfigVersion < 3)
        {
            // Seamless migration from v1/v2 configs: keep all existing accounts, profiles, and mods intact
            Config.ConfigVersion = 3;
        }

        if (Config.Accounts.Count == 0)
            Config.Accounts.Add(AccountProfile.CreateDefault());

        foreach (var acc in Config.Accounts)
        {
            if (acc.Type == AccountType.Offline &&
                string.Equals(acc.Id, "account-dl-default", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(acc.Username, "DL", StringComparison.OrdinalIgnoreCase))
            {
                var nick = AccountProfile.GenerateRandomNickname();
                var uuid = AccountProfile.GenerateOfflineUuid(nick);
                acc.Id = $"offline-{uuid}";
                acc.Username = nick;
                acc.Uuid = uuid;
                migrated = true;
            }
        }

        if (!Config.Accounts.Any(a => a.IsPrimary))
            Config.Accounts[0].IsPrimary = true;

        if (Config.Profiles.Count == 0)
            Config.Profiles.Add(LaunchProfile.CreateDefault());

        foreach (var profile in Config.Profiles)
        {
            if (!string.IsNullOrWhiteSpace(profile.Name) &&
                profile.Name.StartsWith("DL Space ", StringComparison.OrdinalIgnoreCase) &&
                profile.Name.Length > 9 &&
                char.IsDigit(profile.Name[9]))
            {
                profile.Name = "DL Space";
                migrated = true;
            }
        }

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
            if (hw.RecommendLowEndMode || hw.SystemReducedMotion)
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
            Config.Game.GameDirectory = DefaultGameDirectory;

        var envSkinUrl = EnvConfig.Get("DL_SKIN_SERVER_URL");
        if (!string.IsNullOrWhiteSpace(envSkinUrl) &&
            string.Equals(Config.Launcher.SkinServerUrl, "http://localhost:5180", StringComparison.OrdinalIgnoreCase))
        {
            Config.Launcher.SkinServerUrl = envSkinUrl;
        }
        return migrated;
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
