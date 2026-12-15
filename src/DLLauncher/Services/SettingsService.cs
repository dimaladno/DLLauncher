using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;
using DLLauncher.Services.Security;
using Microsoft.Win32;

namespace DLLauncher.Services;

/// <summary>
/// Clean 3-item root layout: keeps DLLauncher.exe clean in RootDirectory, stores launcher config/vault/themes
/// inside data/, and isolates all Minecraft files (versions, mods, saves, assets, options.txt) inside game/.
/// </summary>
public sealed class SettingsService : ISettingsService
{
    private const string CurseForgeVaultSecretKey = "service:curseforge";
    private const string EncryptedBackupAad = "DL-BACKUP-V2";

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
    public ISecureTokenStore TokenStore { get; }

    public event EventHandler<LauncherConfig>? SettingsChanged;

    public SettingsService() : this(null, null)
    {
    }

    public SettingsService(string? customRootDirectory) : this(customRootDirectory, null)
    {
    }

    public SettingsService(string? customRootDirectory, ISecureTokenStore? tokenStore)
    {
        RootDirectory = !string.IsNullOrWhiteSpace(customRootDirectory)
            ? Path.GetFullPath(customRootDirectory)
            : ResolveWritableLauncherRoot();
        DefaultGameDirectory = Path.Combine(RootDirectory, "game");
        AppDataRoot = Path.Combine(RootDirectory, "data");
        ConfigFilePath = Path.Combine(AppDataRoot, "config.json");
        CacheDirectory = Path.Combine(AppDataRoot, "cache");
        LogsDirectory = Path.Combine(AppDataRoot, "logs");
        ServersDirectory = Path.Combine(AppDataRoot, "servers");
        ThemesDirectory = Path.Combine(AppDataRoot, "themes");
        TokenStore = tokenStore ?? new SecureTokenStore(AppDataRoot);
        Config.Game.GameDirectory = DefaultGameDirectory;

        EnsureDirectories();
    }

    private static string ResolveWritableLauncherRoot()
    {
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
                    await HydrateSecretsInternalAsync(ct);
                    NormalizeConfig();
                    await SaveInternalAsync(ct);
                }
                else
                {
                    Config = new LauncherConfig();
                    Config.Game.GameDirectory = DefaultGameDirectory;
                    await HydrateSecretsInternalAsync(ct);
                    NormalizeConfig();
                    await SaveInternalAsync(ct);
                }
                return;
            }

            if (PathSecurityGuard.ContainsReparsePointInTree(ConfigFilePath, RootDirectory))
                throw new InvalidDataException("config.json resolves through an untrusted symlink/reparse point.");

            var rawBytes = await File.ReadAllBytesAsync(ConfigFilePath, ct);
            await VerifyConfigHmacBestEffortAsync(rawBytes, ct);

            var loaded = JsonSerializer.Deserialize<LauncherConfig>(rawBytes, JsonOptions);
            if (loaded is null)
                throw new InvalidDataException("Empty config.json payload.");

            Config = loaded;
            var migratedLegacySecret = !string.IsNullOrWhiteSpace(Config.Launcher.CurseForgeApiKey);
            await HydrateSecretsInternalAsync(ct);

            var migrated = NormalizeConfig() || migratedLegacySecret;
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

            await HydrateSecretsInternalAsync(ct);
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

    private async Task HydrateSecretsInternalAsync(CancellationToken ct)
    {
        try
        {
            var vaultedCurseKey = await TokenStore.GetSecretAsync(CurseForgeVaultSecretKey, ct);
            if (!string.IsNullOrWhiteSpace(Config.Launcher.CurseForgeApiKey))
            {
                // Migrate legacy plaintext key from config.json into encrypted vault
                await TokenStore.SaveSecretAsync(CurseForgeVaultSecretKey, Config.Launcher.CurseForgeApiKey, ct);
            }
            else if (!string.IsNullOrWhiteSpace(vaultedCurseKey))
            {
                Config.Launcher.CurseForgeApiKey = vaultedCurseKey;
            }
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Warn("Settings", $"Не удалось загрузить секреты из защищённого хранилища: {ex.Message}");
        }
    }

    private async Task VerifyConfigHmacBestEffortAsync(byte[] configBytes, CancellationToken ct)
    {
        var hmacPath = ConfigFilePath + ".hmac";
        if (!File.Exists(hmacPath))
            return;

        try
        {
            var expectedMac = (await File.ReadAllTextAsync(hmacPath, ct)).Trim();
            var hmacKey = await TokenStore.GetOrCreateIntegrityKeyAsync(ct);
            if (!SecurityCryptoService.VerifyHmacSha256Hex(configBytes, hmacKey, expectedMac))
            {
                LauncherLogger.Current?.Warn("Security", "config.json был изменён вне защищённого контура лаунчера (HMAC не совпал).");
                SecurityAuditService.Current?.Record("CONFIG_HMAC_MISMATCH", WarningSeverity.Warning,
                    "Detected external modification of data/config.json.");
            }
        }
        catch { /* best effort on load */ }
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
            if (PathSecurityGuard.ContainsReparsePointInTree(bakPath, RootDirectory))
                return false;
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
            await TokenStore.DeleteSecretAsync(CurseForgeVaultSecretKey, ct);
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
            if (PathSecurityGuard.ContainsReparsePointInTree(destinationPath))
                throw new InvalidOperationException("Destination path traverses a symlink/reparse point.");

            NormalizeConfig();
            var dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            var savedKey = Config.Launcher.CurseForgeApiKey;
            try
            {
                Config.Launcher.CurseForgeApiKey = string.Empty;
                var json = JsonSerializer.Serialize(Config, JsonOptions);
                await File.WriteAllTextAsync(destinationPath, json, new UTF8Encoding(false), ct);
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

    public async Task ExportEncryptedBackupAsync(string destinationPath, string passphrase, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(passphrase) || passphrase.Length < 8)
            throw new ArgumentException("Пароль резервной копии должен содержать не менее 8 символов.", nameof(passphrase));

        await _ioLock.WaitAsync(ct);
        try
        {
            if (PathSecurityGuard.ContainsReparsePointInTree(destinationPath))
                throw new InvalidOperationException("Destination path traverses a symlink/reparse point.");

            NormalizeConfig();
            var dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            var plainBytes = JsonSerializer.SerializeToUtf8Bytes(Config, JsonOptions);
            var aad = Encoding.UTF8.GetBytes(EncryptedBackupAad);
            var encrypted = SecurityCryptoService.EncryptWithPassphrase(plainBytes, passphrase, aad);

            var tmp = destinationPath + ".tmp";
            await File.WriteAllBytesAsync(tmp, encrypted, ct);
            File.Move(tmp, destinationPath, overwrite: true);

            SecurityAuditService.Current?.Record("BACKUP_ENCRYPTED_EXPORT", WarningSeverity.Info,
                $"Exported AES-256-GCM encrypted backup to {Path.GetFileName(destinationPath)}.");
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

        if (PathSecurityGuard.ContainsReparsePointInTree(sourcePath))
            return (false, "Источник резервной копии указывает на символическую ссылку.");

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

        return await ApplyImportedConfigAsync(imported, ct);
    }

    public async Task<(bool Success, string Message)> ImportEncryptedBackupAsync(string sourcePath, string passphrase, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return (false, "Зашифрованный файл резервной копии не найден.");

        if (string.IsNullOrEmpty(passphrase))
            return (false, "Введите пароль для расшифровки резервной копии.");

        if (PathSecurityGuard.ContainsReparsePointInTree(sourcePath))
            return (false, "Файл резервной копии указывает на символическую ссылку.");

        var fi = new FileInfo(sourcePath);
        if (fi.Length < 48 || fi.Length > 4 * 1024 * 1024)
            return (false, "Некорректный размер файла зашифрованной резервной копии.");

        LauncherConfig? imported;
        try
        {
            var envelope = await File.ReadAllBytesAsync(sourcePath, ct);
            var aad = Encoding.UTF8.GetBytes(EncryptedBackupAad);
            var plainBytes = SecurityCryptoService.DecryptWithPassphrase(envelope, passphrase, aad);
            imported = JsonSerializer.Deserialize<LauncherConfig>(plainBytes, JsonOptions);
            if (imported is null || imported.Game is null || imported.Appearance is null)
                return (false, "Расшифрованные данные не соответствуют структуре настроек DL Launcher.");
        }
        catch (CryptographicException)
        {
            SecurityAuditService.Current?.Record("BACKUP_DECRYPT_FAILED", WarningSeverity.Warning,
                $"Failed to decrypt backup {Path.GetFileName(sourcePath)} (wrong password or tampered tag).");
            return (false, "Неверный пароль или повреждённый/подменённый файл резервной копии.");
        }
        catch (Exception ex)
        {
            return (false, $"Не удалось импортировать зашифрованный бэкап: {ex.Message}");
        }

        SecurityAuditService.Current?.Record("BACKUP_ENCRYPTED_IMPORT", WarningSeverity.Info,
            $"Imported encrypted backup {Path.GetFileName(sourcePath)}.");

        return await ApplyImportedConfigAsync(imported, ct);
    }

    private async Task<(bool Success, string Message)> ApplyImportedConfigAsync(LauncherConfig imported, CancellationToken ct)
    {
        await _ioLock.WaitAsync(ct);
        try
        {
            if (File.Exists(ConfigFilePath))
                File.Copy(ConfigFilePath, ConfigFilePath + ".pre-restore.bak", overwrite: true);

            Config = imported;
            if (string.IsNullOrWhiteSpace(Config.Launcher.CurseForgeApiKey))
            {
                var existingSecret = await TokenStore.GetSecretAsync(CurseForgeVaultSecretKey, ct);
                if (!string.IsNullOrWhiteSpace(existingSecret))
                    Config.Launcher.CurseForgeApiKey = existingSecret;
            }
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

    public async Task<string> RunIntegrityCheckAsync(CancellationToken ct = default)
    {
        var report = await RunDetailedIntegrityCheckAsync(ct);
        return report.Summary;
    }

    public async Task<IntegrityReport> RunDetailedIntegrityCheckAsync(CancellationToken ct = default)
    {
        EnsureDirectories();
        return await AppIntegrityService.RunFullVerificationAsync(this, TokenStore, overrideExecutablePath: null, ct);
    }

    private async Task SaveInternalAsync(CancellationToken ct)
    {
        EnsureDirectories();
        if (PathSecurityGuard.ContainsReparsePointInTree(ConfigFilePath, RootDirectory))
            throw new InvalidOperationException("Refusing to overwrite symlinked config.json.");

        var liveCurseKey = Config.Launcher.CurseForgeApiKey;
        if (!string.IsNullOrWhiteSpace(liveCurseKey))
            await TokenStore.SaveSecretAsync(CurseForgeVaultSecretKey, liveCurseKey, ct);
        else
            await TokenStore.DeleteSecretAsync(CurseForgeVaultSecretKey, ct);

        byte[] jsonBytes;
        try
        {
            Config.Launcher.CurseForgeApiKey = string.Empty;
            jsonBytes = JsonSerializer.SerializeToUtf8Bytes(Config, JsonOptions);
        }
        finally
        {
            Config.Launcher.CurseForgeApiKey = liveCurseKey;
        }

        var tempPath = ConfigFilePath + ".tmp";
        await File.WriteAllBytesAsync(tempPath, jsonBytes, ct);

        if (File.Exists(ConfigFilePath))
        {
            try { File.Copy(ConfigFilePath, ConfigFilePath + ".bak", overwrite: true); }
            catch { /* non-fatal */ }
        }

        File.Move(tempPath, ConfigFilePath, overwrite: true);

        try
        {
            var hmacKey = await TokenStore.GetOrCreateIntegrityKeyAsync(ct);
            var macHex = SecurityCryptoService.ComputeHmacSha256Hex(jsonBytes, hmacKey);
            var hmacTemp = ConfigFilePath + ".hmac.tmp";
            await File.WriteAllTextAsync(hmacTemp, macHex, new UTF8Encoding(false), ct);
            File.Move(hmacTemp, ConfigFilePath + ".hmac", overwrite: true);
        }
        catch { /* non-fatal if vault locked */ }
    }

    private bool NormalizeConfig()
    {
        var migrated = false;
        if (Config.ConfigVersion < 3)
        {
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

            profile.CustomMaxRamMb = profile.CustomMaxRamMb.HasValue
                ? Math.Clamp(profile.CustomMaxRamMb.Value, 512, 65536)
                : null;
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

        if (!string.IsNullOrWhiteSpace(Config.Launcher.SkinServerUrl) &&
            !UrlSecurityGuard.ValidateHttpsUrl(Config.Launcher.SkinServerUrl, allowLoopbackHttp: true))
        {
            LauncherLogger.Current?.Warn("Security",
                "Отклонён небезопасный URL скин-сервера — сброс на локальный loopback.");
            Config.Launcher.SkinServerUrl = "http://localhost:5180";
            migrated = true;
        }

        return migrated;
    }

    private void ApplyAutoStartSetting()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // Remove legacy executable batch script if present
                var startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                if (!string.IsNullOrWhiteSpace(startupDir))
                {
                    var legacyScript = Path.Combine(startupDir, "DLLauncher.cmd");
                    if (File.Exists(legacyScript))
                        File.Delete(legacyScript);
                }

                using var runKey = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
                if (runKey is null) return;

                if (Config.Launcher.AutoStartWithOs)
                {
                    var exePath = Environment.ProcessPath;
                    if (!string.IsNullOrWhiteSpace(exePath) &&
                        exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        !Path.GetFileName(exePath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) &&
                        !PathSecurityGuard.ContainsCmdShellMetacharacters(exePath) &&
                        !PathSecurityGuard.ContainsReparsePointInTree(exePath))
                    {
                        runKey.SetValue("DLLauncher", $"\"{exePath}\"");
                    }
                }
                else if (runKey.GetValue("DLLauncher") is not null)
                {
                    runKey.DeleteValue("DLLauncher", throwOnMissingValue: false);
                }
            }
        }
        catch { /* ignore */ }
    }
}