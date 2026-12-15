using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;
using DLLauncher.Services.Security;

namespace DLLauncher.Services;

public sealed class GameLaunchService : IGameLaunchService, IDisposable
{
    private readonly ISettingsService _settings;
    private readonly IVersionService _versions;
    private readonly ILoaderService _loaders;
    private readonly IJavaService _java;
    private readonly IAuthService _auth;
    private readonly ISkinService _skins;
    private readonly LauncherLogger? _logger;
    private readonly SemaphoreSlim _launchLock = new(1, 1);

    private Process? _gameProcess;

    public bool IsGameRunning => _gameProcess is { HasExited: false };

    public event EventHandler<string>? GameLogReceived;
    public event EventHandler? GameStarted;
    public event EventHandler<int>? GameExited;

    public GameLaunchService(
        ISettingsService settings,
        IVersionService versions,
        ILoaderService loaders,
        IJavaService java,
        IAuthService auth,
        ISkinService skins,
        LauncherLogger? logger = null)
    {
        _settings = settings;
        _versions = versions;
        _loaders = loaders;
        _java = java;
        _auth = auth;
        _skins = skins;
        _logger = logger;
    }

    public async Task<bool> LaunchProfileAsync(
        LaunchProfile profile,
        AccountProfile account,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        if (!await _launchLock.WaitAsync(0, ct))
        {
            EmitLog("[DL Launcher] Запуск игры уже выполняется, подождите...");
            return false;
        }

        try
        {
            return await LaunchInternalAsync(profile, account, progress, ct);
        }
        finally
        {
            _launchLock.Release();
        }
    }

    private async Task<bool> LaunchInternalAsync(
        LaunchProfile profile,
        AccountProfile account,
        IProgress<DownloadProgressReport>? progress,
        CancellationToken ct)
    {
        if (IsGameRunning)
        {
            EmitLog("[DL Launcher] Игра уже запущена.");
            return false;
        }

        var gameDir = _settings.Config.Game.GameDirectory;
        var profileDir = _settings.GetProfileDirectory(profile);
        Directory.CreateDirectory(gameDir);
        Directory.CreateDirectory(profileDir);

        EmitLog($"[DL Launcher] Подготовка профиля «{profile.Name}» ({profile.MinecraftVersion} / {profile.LoaderSummary})...");
        EmitLog($"[DL Launcher] Аккаунт: {account.Username} ({account.TypeDisplayName}, UUID: {account.ShortUuid})");

        // 0. Ensure valid authentication session (auto-refresh expired Microsoft / Ely.by / Authlib tokens)
        var session = await _auth.EnsureValidSessionAsync(account, ct);
        if (!session.Success || session.Tokens is null)
        {
            EmitLog($"[DL Launcher] Ошибка авторизации: {session.ErrorMessage}");
            return false;
        }

        // Prepare skin injection (authlib-injector -javaagent + CustomSkinLoader.json + legacy --skinURL)
        var skinInjection = await _skins.PrepareLaunchSkinInjectionAsync(profile, account, gameDir, profileDir, ct);
        EmitLog($"[DL Launcher] {skinInjection.Summary}");

        // 1. Load Vanilla base metadata and ensure base client/libraries/assets exist
        var baseDetails = await _versions.GetVersionDetailsAsync(profile.MinecraftVersion, ct);
        if (baseDetails is null)
        {
            EmitLog($"[DL Launcher] Ошибка: не удалось загрузить манифест версии {profile.MinecraftVersion}.");
            return false;
        }

        var requiredJava = baseDetails.JavaVersion?.MajorVersion ?? GuessJavaVersion(profile.MinecraftVersion);
        var preferredJava = !string.IsNullOrWhiteSpace(profile.CustomJavaPath)
            ? profile.CustomJavaPath
            : _settings.Config.Game.JavaPath;

        var javaExe = await _java.EnsureJavaInstalledAsync(
            requiredJava,
            preferredJava,
            _settings.Config.Game.AutoDetectJava,
            EmitLog,
            progress,
            ct);

        if (string.IsNullOrWhiteSpace(javaExe))
        {
            EmitLog($"[DL Launcher] Ошибка: не удалось найти или скачать совместимую Java {requiredJava}+. Проверьте интернет или укажите путь в Настройках.");
            return false;
        }

        EmitLog($"[DL Launcher] Java: {javaExe}");
        EmitLog($"[DL Launcher] 1/4 Проверка клиента, библиотек и ассетов {profile.MinecraftVersion}...");
        var clientJarPath = await _versions.EnsureClientInstalledAsync(baseDetails, gameDir, progress, ct);
        if (!File.Exists(clientJarPath))
        {
            EmitLog($"[DL Launcher] Ошибка: клиентский файл {Path.GetFileName(clientJarPath)} не найден после проверки.");
            return false;
        }

        // Pre-launch SHA-1 integrity verification of core vanilla JAR & resolved libraries
        var vanillaTamperIssues = await AppIntegrityService.VerifyGameFilesSha1Async(
            baseDetails,
            _versions.ResolveLibraries(baseDetails),
            gameDir,
            ct);
        if (vanillaTamperIssues.Count > 0)
        {
            SecurityAuditService.Current?.Record("GAME_FILES_INTEGRITY_FAILED", WarningSeverity.Error,
                $"Blocked game launch due to SHA-1 mismatch in {string.Join(", ", vanillaTamperIssues.Take(3))}");
            EmitLog($"[DL Launcher] КРИТИЧЕСКАЯ ОШИБКА: повреждён или подменён файл игры ({vanillaTamperIssues[0]}).");
            return false;
        }

        // 2. Install primary (+ optional secondary) mod loader
        EmitLog($"[DL Launcher] 2/4 Установка загрузчика {profile.PrimaryLoader}...");
        var loaderResult = await _loaders.InstallProfileLoadersAsync(
            profile, gameDir, profileDir, javaExe, progress, ct);

        if (!loaderResult.Success)
        {
            EmitLog($"[DL Launcher] Ошибка установщика {profile.PrimaryLoader}: {loaderResult.ErrorMessage}");
            return false;
        }

        // 3. Merge loader profile JSON if present (Fabric/Quilt/Forge/NeoForge)
        VersionDetailsDto? loaderDetails = null;
        if (!string.IsNullOrWhiteSpace(loaderResult.VersionJsonPath) &&
            File.Exists(loaderResult.VersionJsonPath) &&
            profile.PrimaryLoader != LoaderType.Vanilla)
        {
            var loaderJson = await File.ReadAllTextAsync(loaderResult.VersionJsonPath, ct);
            loaderDetails = JsonSerializer.Deserialize<VersionDetailsDto>(loaderJson);
        }

        var mainClass = !string.IsNullOrWhiteSpace(loaderResult.MainClass)
            ? loaderResult.MainClass
            : !string.IsNullOrWhiteSpace(loaderDetails?.MainClass)
                ? loaderDetails.MainClass
                : baseDetails.MainClass;

        if (!PathSecurityGuard.IsSafeJavaMainClass(mainClass))
        {
            SecurityAuditService.Current?.Record("UNSAFE_MAIN_CLASS_BLOCKED", WarningSeverity.Error,
                $"Rejected unsafe Java main class '{mainClass}'.");
            EmitLog($"[DL Launcher] Некорректный или небезопасный MainClass: {mainClass}");
            return false;
        }

        // 4. Build deduplicated classpath & extract natives
        var librariesDir = Path.Combine(gameDir, "libraries");
        var nativesDir = Path.Combine(gameDir, "versions", loaderResult.VersionId, "natives");
        Directory.CreateDirectory(nativesDir);

        var allLibraries = new List<ResolvedLibrary>();
        if (loaderDetails is not null)
            allLibraries.AddRange(_versions.ResolveLibraries(loaderDetails));
        allLibraries.AddRange(loaderResult.Libraries);
        allLibraries.AddRange(_versions.ResolveLibraries(baseDetails));

        var classpathEntries = new List<string>();
        var seenArtifactKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var lib in allLibraries)
        {
            var fullPath = Path.Combine(librariesDir, lib.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath)) continue;

            if (lib.IsNative)
            {
                ExtractNatives(fullPath, nativesDir);
                continue;
            }

            // Keep the first (loader-preferred) version of group:artifact to avoid classpath clashes
            var key = ExtractGroupArtifactKey(lib.Name);
            if (seenArtifactKeys.Add(key))
                classpathEntries.Add(fullPath);
        }

        if (File.Exists(clientJarPath))
            classpathEntries.Add(clientJarPath);

        var classpath = string.Join(Path.PathSeparator, classpathEntries);

        // 5. Assemble JVM & Game arguments (clamped against physical system RAM)
        var requestedMaxRam = profile.CustomMaxRamMb ?? _settings.Config.Game.MaxRamMb;
        var maxRam = GetSafeMaxRamMb(requestedMaxRam);
        if (maxRam < requestedMaxRam)
            EmitLog($"[DL Launcher] Предупреждение: запрошено {requestedMaxRam} МБ RAM, ограничено безопасным лимитом {maxRam} МБ.");
        EmitLog($"[DL Launcher] 3/4 Сборка classpath и аргументов JVM ({maxRam} МБ RAM)...");
        var minRam = Math.Min(_settings.Config.Game.MinRamMb, maxRam);
        var userJvmArgs = !string.IsNullOrWhiteSpace(profile.CustomJvmArgs)
            ? profile.CustomJvmArgs
            : _settings.Config.Game.JvmArguments;

        var userType = account.Type switch
        {
            AccountType.Microsoft => "msa",
            AccountType.ElyBy or AccountType.CustomAuthlib => "mojang",
            _ => "legacy"
        };

        var tokens = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["${auth_player_name}"] = string.IsNullOrWhiteSpace(account.Username) ? "DL" : account.Username,
            ["${version_name}"] = loaderResult.VersionId,
            ["${game_directory}"] = profileDir,
            ["${assets_root}"] = Path.Combine(gameDir, "assets"),
            ["${game_assets}"] = Path.Combine(gameDir, "assets", "virtual", "legacy"),
            ["${assets_index_name}"] = baseDetails.AssetIndex?.Id ?? baseDetails.Assets ?? "legacy",
            ["${auth_uuid}"] = account.Uuid,
            ["${auth_access_token}"] = string.IsNullOrWhiteSpace(session.Tokens.AccessToken)
                ? "00000000000000000000000000000000"
                : session.Tokens.AccessToken,
            ["${clientid}"] = session.Tokens.ClientToken,
            ["${auth_xuid}"] = "0",
            ["${user_type}"] = userType,
            ["${user_properties}"] = "{}",
            ["${version_type}"] = "DL Launcher",
            ["${natives_directory}"] = nativesDir,
            ["${launcher_name}"] = "DL Launcher",
            ["${launcher_version}"] = UpdateService.CurrentVersionString,
            ["${classpath}"] = classpath,
            ["${library_directory}"] = librariesDir,
            ["${classpath_separator}"] = Path.PathSeparator.ToString(),
            ["${resolution_width}"] = _settings.Config.Game.WindowWidth.ToString(),
            ["${resolution_height}"] = _settings.Config.Game.WindowHeight.ToString()
        };

        var argList = new List<string>
        {
            $"-Xms{minRam}M",
            $"-Xmx{maxRam}M"
        };

        if (!string.IsNullOrWhiteSpace(userJvmArgs))
        {
            argList.AddRange(SplitArguments(userJvmArgs));
        }

        // Standard JVM args from version JSON (or fallback)
        var jvmArgsFromMeta = CollectArgs(baseDetails.Arguments?.Jvm, tokens);
        if (loaderDetails?.Arguments?.Jvm is not null)
            jvmArgsFromMeta.AddRange(CollectArgs(loaderDetails.Arguments.Jvm, tokens));

        if (jvmArgsFromMeta.Count > 0)
        {
            argList.AddRange(jvmArgsFromMeta);
        }
        else
        {
            argList.Add($"-Djava.library.path={nativesDir}");
            argList.Add("-cp");
            argList.Add(classpath);
        }

        // Inject authlib-injector (-javaagent) & JVM skin properties before MainClass
        argList.AddRange(skinInjection.JvmArguments);
        argList.AddRange(loaderResult.ExtraJvmArgs.Select(a => ApplyTokens(a, tokens)));
        argList.Add(mainClass);

        // Game arguments
        if (baseDetails.Arguments?.Game is { Count: > 0 })
        {
            argList.AddRange(CollectArgs(baseDetails.Arguments.Game, tokens));
        }
        else if (!string.IsNullOrWhiteSpace(baseDetails.MinecraftArguments))
        {
            argList.AddRange(SplitArguments(baseDetails.MinecraftArguments).Select(a => ApplyTokens(a, tokens)));
        }

        if (loaderDetails?.Arguments?.Game is { Count: > 0 })
        {
            argList.AddRange(CollectArgs(loaderDetails.Arguments.Game, tokens));
        }

        argList.AddRange(loaderResult.ExtraGameArgs.Select(a => ApplyTokens(a, tokens)));
        argList.AddRange(skinInjection.GameArguments);

        // Display resolution / fullscreen
        if (!argList.Contains("--width"))
        {
            argList.Add("--width");
            argList.Add(_settings.Config.Game.WindowWidth.ToString());
            argList.Add("--height");
            argList.Add(_settings.Config.Game.WindowHeight.ToString());
        }

        if (_settings.Config.Game.Fullscreen && !argList.Contains("--fullscreen"))
            argList.Add("--fullscreen");

        // 6. Start Minecraft Process
        var psi = new ProcessStartInfo
        {
            FileName = javaExe,
            WorkingDirectory = profileDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var arg in argList)
            psi.ArgumentList.Add(arg);

        Directory.CreateDirectory(_settings.LogsDirectory);
        var logPath = Path.Combine(_settings.LogsDirectory, $"game-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        var logWriter = new StreamWriter(logPath, append: false, Encoding.UTF8) { AutoFlush = true };
        var writerLock = new object();
        var writerDisposed = false;

        void WriteLogLine(string line)
        {
            lock (writerLock)
            {
                if (writerDisposed) return;
                try { logWriter.WriteLine(line); } catch { /* ignore */ }
            }
        }

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            WriteLogLine(SensitiveDataRedactor.Redact(e.Data));
            EmitLog(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            WriteLogLine("[ERR] " + SensitiveDataRedactor.Redact(e.Data));
            EmitLog("[ERR] " + e.Data);
        };
        process.Exited += (_, _) =>
        {
            var code = 0;
            try { code = process.ExitCode; } catch { /* ignore */ }
            lock (writerLock)
            {
                if (!writerDisposed)
                {
                    writerDisposed = true;
                    try { logWriter.Dispose(); } catch { /* ignore */ }
                }
            }
            EmitLog($"[DL Launcher] Процесс игры завершён с кодом {code}.");
            _gameProcess = null;
            try { process.Dispose(); } catch { /* ignore */ }
            GameExited?.Invoke(this, code);
        };

        EmitLog($"[DL Launcher] 4/4 Запуск процесса Minecraft ({mainClass})...");
        if (!process.Start())
        {
            lock (writerLock)
            {
                writerDisposed = true;
                logWriter.Dispose();
            }
            process.Dispose();
            EmitLog("[DL Launcher] Не удалось запустить процесс Java.");
            return false;
        }

        _gameProcess = process;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        profile.LastPlayedUtc = DateTime.UtcNow;
        await _settings.SaveAsync(ct);

        EmitLog($"[DL Launcher] Minecraft {profile.MinecraftVersion} запущен (PID {process.Id}).");
        GameStarted?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void StopGame()
    {
        try
        {
            if (_gameProcess is { HasExited: false })
            {
                _gameProcess.Kill(entireProcessTree: true);
                EmitLog("[DL Launcher] Игра принудительно остановлена.");
            }
        }
        catch (Exception ex)
        {
            EmitLog($"[DL Launcher] Ошибка остановки процесса: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _launchLock.Dispose();
    }

    private void EmitLog(string line)
    {
        var safeLine = SensitiveDataRedactor.Redact(line);
        _logger?.Write(
            safeLine.Contains("[ERR]", StringComparison.OrdinalIgnoreCase) || safeLine.Contains("Ошибка", StringComparison.OrdinalIgnoreCase)
                ? LogLevel.Error
                : LogLevel.Info,
            "Game",
            safeLine);
        GameLogReceived?.Invoke(this, safeLine);
    }

    public static int GetSafeSystemRamLimitMb()
    {
        try
        {
            var totalBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            var totalMb = (int)(totalBytes / (1024 * 1024));
            if (totalMb >= 4096)
                return Math.Max(2048, totalMb - 1536);
        }
        catch { /* ignore */ }
        return 8192;
    }

    internal static int GetSafeMaxRamMb(int requestedMb)
    {
        var limit = GetSafeSystemRamLimitMb();
        return Math.Clamp(requestedMb, 512, limit);
    }

    private static List<string> CollectArgs(List<JsonElement>? elements, Dictionary<string, string> tokens)
    {
        var args = new List<string>();
        if (elements is null) return args;

        var currentOs = VersionService.GetMojangOsName();

        foreach (var el in elements)
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                var str = el.GetString();
                if (!string.IsNullOrWhiteSpace(str))
                    args.Add(ApplyTokens(str, tokens));
            }
            else if (el.ValueKind == JsonValueKind.Object)
            {
                // Skip optional feature flags like demo/quickPlay unless OS-only rule
                if (el.TryGetProperty("rules", out var rulesEl))
                {
                    var hasFeatures = rulesEl.EnumerateArray().Any(r => r.TryGetProperty("features", out _));
                    if (hasFeatures) continue;

                    var rules = JsonSerializer.Deserialize<List<LibraryRuleDto>>(rulesEl.GetRawText());
                    if (!VersionService.EvaluateRules(rules, currentOs)) continue;
                }

                if (el.TryGetProperty("value", out var valEl))
                {
                    if (valEl.ValueKind == JsonValueKind.String)
                    {
                        var v = valEl.GetString();
                        if (!string.IsNullOrWhiteSpace(v)) args.Add(ApplyTokens(v, tokens));
                    }
                    else if (valEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in valEl.EnumerateArray())
                        {
                            var v = item.GetString();
                            if (!string.IsNullOrWhiteSpace(v)) args.Add(ApplyTokens(v, tokens));
                        }
                    }
                }
            }
        }

        return args;
    }

    internal static string ApplyTokens(string input, Dictionary<string, string> tokens)
    {
        var result = input;
        foreach (var (k, v) in tokens)
        {
            if (result.Contains(k, StringComparison.Ordinal))
                result = result.Replace(k, v, StringComparison.Ordinal);
        }
        return result;
    }

    private static void ExtractNatives(string jarPath, string targetDir)
    {
        try
        {
            using var zip = ZipFile.OpenRead(jarPath);
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Name) ||
                    entry.FullName.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var ext = Path.GetExtension(entry.Name).ToLowerInvariant();
                if (ext is not (".dll" or ".so" or ".dylib" or ".jnilib"))
                    continue;

                if (PathSecurityGuard.IsUnixSymlinkEntry(entry) || entry.Length is <= 0 or > 32 * 1024 * 1024)
                    continue;
                if (!PathSecurityGuard.IsSafeSingleFileName(entry.Name, ".dll", ".so", ".dylib", ".jnilib"))
                    continue;
                var dest = Path.Combine(targetDir, Path.GetFileName(entry.Name));
                if (!PathSecurityGuard.IsPathInside(targetDir, dest) ||
                    PathSecurityGuard.ContainsReparsePointInTree(dest, targetDir))
                    continue;
                if (!File.Exists(dest))
                    entry.ExtractToFile(dest, overwrite: true);
            }
        }
        catch
        {
            // Ignore locked native files already extracted
        }
    }

    internal static string ExtractGroupArtifactKey(string mavenName)
    {
        var parts = mavenName.Split(':');
        if (parts.Length >= 4) return $"{parts[0]}:{parts[1]}:{parts[3]}";
        if (parts.Length >= 2) return $"{parts[0]}:{parts[1]}";
        return mavenName;
    }

    internal static int GuessJavaVersion(string mcVersion)
    {
        var parts = mcVersion.Split('.');
        if (parts.Length >= 2 && parts[0] == "1" && int.TryParse(parts[1], out var minor))
        {
            if (minor >= 21) return 21;
            if (minor == 20 && parts.Length >= 3 && int.TryParse(parts[2], out var patch) && patch >= 5) return 21;
            if (minor >= 17) return 17;
            return 8;
        }
        return 21;
    }

    internal static IEnumerable<string> SplitArguments(string raw)
    {
        var list = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        foreach (var ch in raw)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    list.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
            list.Add(current.ToString());

        return list;
    }
}
