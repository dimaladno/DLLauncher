using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;
using DLLauncher.Services.Security;

namespace DLLauncher.Services;

public sealed partial class JavaService : IJavaService
{
    private readonly ISettingsService _settings;
    private readonly IDownloadService _downloads;

    [GeneratedRegex(@"version\s+""(?<ver>[^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex JavaVersionRegex();

    public JavaService(ISettingsService settings, IDownloadService downloads)
    {
        _settings = settings;
        _downloads = downloads;
    }

    public async Task<IReadOnlyList<JavaInstallation>> DetectInstallationsAsync(CancellationToken ct = default)
    {
        var candidatePaths = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        var exeName = OperatingSystem.IsWindows() ? "javaw.exe" : "java";
        var altExeName = OperatingSystem.IsWindows() ? "java.exe" : "java";

        void AddIfExists(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                candidatePaths.Add(Path.GetFullPath(path));
        }

        void ScanDirectoryForJava(string rootDir, int maxDepth)
        {
            if (!Directory.Exists(rootDir)) return;
            try
            {
                foreach (var file in Directory.EnumerateFiles(rootDir, exeName, new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    MaxRecursionDepth = maxDepth,
                    IgnoreInaccessible = true
                }))
                {
                    AddIfExists(file);
                }
            }
            catch
            {
                // Ignore restricted directories
            }
        }

        // 0. DL Launcher managed portable runtimes (%APPDATA%\DLLauncher\runtimes)
        var managedRuntimesDir = Path.Combine(_settings.AppDataRoot, "runtimes");
        ScanDirectoryForJava(managedRuntimesDir, maxDepth: 4);

        // 1. JAVA_HOME
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome))
        {
            AddIfExists(Path.Combine(javaHome, "bin", exeName));
            AddIfExists(Path.Combine(javaHome, "bin", altExeName));
        }

        // 2. PATH entries
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = segment.Trim().Trim('"');
            AddIfExists(Path.Combine(trimmed, exeName));
            if (OperatingSystem.IsWindows())
                AddIfExists(Path.Combine(trimmed, altExeName));
        }

        // 3. Common installation roots + Minecraft/Launcher bundled runtimes
        var roots = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            roots.AddRange([
                Path.Combine(pf, "Java"),
                Path.Combine(pf, "Eclipse Adoptium"),
                Path.Combine(pf, "AdoptOpenJDK"),
                Path.Combine(pf, "Microsoft"),
                Path.Combine(pf, "Zulu"),
                Path.Combine(pf, "BellSoft"),
                Path.Combine(pf, "Amazon Corretto"),
                Path.Combine(pfx86, "Java"),
                Path.Combine(userHome, ".jdks")
            ]);

            // Deep scan common Minecraft launcher runtime folders
            ScanDirectoryForJava(Path.Combine(_settings.Config.Game.GameDirectory, "runtime"), 5);
            ScanDirectoryForJava(Path.Combine(appData, ".minecraft", "runtime"), 5);
            ScanDirectoryForJava(Path.Combine(appData, ".tlauncher", "jvms"), 4);
            ScanDirectoryForJava(Path.Combine(appData, ".klauncher", "runtime"), 4);
            ScanDirectoryForJava(Path.Combine(localApp, "Packages", "Microsoft.4297127D64EC6_8wekyb3d8bbwe", "LocalCache", "Local", "runtime"), 5);
        }
        else if (OperatingSystem.IsMacOS())
        {
            roots.AddRange([
                "/Library/Java/JavaVirtualMachines",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/Java/JavaVirtualMachines")
            ]);
        }
        else
        {
            roots.AddRange(["/usr/lib/jvm", "/usr/java", "/opt/java"]);
        }

        foreach (var root in roots.Where(Directory.Exists))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    AddIfExists(Path.Combine(dir, "bin", exeName));
                    AddIfExists(Path.Combine(dir, "Contents", "Home", "bin", exeName));
                }
            }
            catch
            {
                // Ignore restricted directories
            }
        }

        // Prefer javaw.exe over java.exe in same directory on Windows
        var deduplicated = new List<string>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in candidatePaths.OrderByDescending(p => p.EndsWith("javaw.exe", StringComparison.OrdinalIgnoreCase)))
        {
            var dir = Path.GetDirectoryName(p) ?? p;
            if (seenDirs.Add(dir))
                deduplicated.Add(p);
        }

        var results = new List<JavaInstallation>();
        foreach (var path in deduplicated)
        {
            ct.ThrowIfCancellationRequested();
            var info = await InspectJavaAsync(path, ct);
            if (info is not null)
                results.Add(info);
        }

        return results
            .OrderByDescending(j => j.MajorVersion)
            .ThenByDescending(j => j.Is64Bit)
            .ToList();
    }

    public async Task<JavaInstallation?> InspectJavaAsync(string executablePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            return null;

        // For probing version, use java.exe if javaw.exe was passed (javaw does not attach console stdout/stderr)
        var probePath = executablePath;
        if (OperatingSystem.IsWindows() && probePath.EndsWith("javaw.exe", StringComparison.OrdinalIgnoreCase))
        {
            var consoleJava = Path.Combine(Path.GetDirectoryName(probePath)!, "java.exe");
            if (File.Exists(consoleJava))
                probePath = consoleJava;
        }

        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = probePath,
                    Arguments = "-version",
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            if (!proc.Start()) return null;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token);

            var combined = (await stderrTask) + "\n" + (await stdoutTask);
            var match = JavaVersionRegex().Match(combined);
            var verText = match.Success ? match.Groups["ver"].Value : "Unknown";
            var major = ParseMajorVersion(verText);

            var vendor = combined switch
            {
                var s when s.Contains("Temurin", StringComparison.OrdinalIgnoreCase) => "Eclipse Temurin",
                var s when s.Contains("Zulu", StringComparison.OrdinalIgnoreCase) => "Azul Zulu",
                var s when s.Contains("Corretto", StringComparison.OrdinalIgnoreCase) => "Amazon Corretto",
                var s when s.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) => "Microsoft OpenJDK",
                var s when s.Contains("GraalVM", StringComparison.OrdinalIgnoreCase) => "GraalVM",
                var s when s.Contains("OpenJDK", StringComparison.OrdinalIgnoreCase) => "OpenJDK",
                _ => "Oracle / Java"
            };

            var is64 = combined.Contains("64-Bit", StringComparison.OrdinalIgnoreCase) || Environment.Is64BitOperatingSystem;

            return new JavaInstallation
            {
                ExecutablePath = executablePath,
                VersionText = verText,
                MajorVersion = major,
                Vendor = vendor,
                Is64Bit = is64
            };
        }
        catch
        {
            return null;
        }
    }

    public async Task<string?> ResolveBestJavaAsync(int requiredMajorVersion, string? preferredPath, bool autoDetect, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(preferredPath) && File.Exists(preferredPath))
        {
            if (!autoDetect) return preferredPath;
            var inspected = await InspectJavaAsync(preferredPath, ct);
            if (inspected is not null && inspected.MajorVersion >= requiredMajorVersion)
                return preferredPath;
        }

        var installed = await DetectInstallationsAsync(ct);
        if (installed.Count == 0)
            return File.Exists(preferredPath) ? preferredPath : null;

        // Exact match first, then lowest compatible >= required
        var exact = installed.FirstOrDefault(j => j.MajorVersion == requiredMajorVersion);
        if (exact is not null) return exact.ExecutablePath;

        var compatible = installed
            .Where(j => j.MajorVersion >= requiredMajorVersion)
            .OrderBy(j => j.MajorVersion)
            .FirstOrDefault();

        return compatible?.ExecutablePath;
    }

    /// <summary>
    /// Resolves a compatible Java runtime; if none is installed on the machine, automatically downloads
    /// and extracts official portable Eclipse Temurin JRE (8 / 17 / 21) into %APPDATA%\DLLauncher\runtimes.
    /// </summary>
    public async Task<string?> EnsureJavaInstalledAsync(
        int requiredMajorVersion,
        string? preferredPath,
        bool autoDetect,
        Action<string>? onLog = null,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        // 1. Check already-installed or already-provisioned runtimes
        var existing = await ResolveBestJavaAsync(requiredMajorVersion, preferredPath, autoDetect, ct);
        if (!string.IsNullOrWhiteSpace(existing))
            return existing;

        // Normalize target LTS version (8, 17, or 21)
        var targetMajor = requiredMajorVersion switch
        {
            <= 8 => 8,
            <= 17 => 17,
            _ => 21
        };

        var exeName = OperatingSystem.IsWindows() ? "javaw.exe" : "java";
        var runtimeDir = Path.Combine(_settings.AppDataRoot, "runtimes", $"java-{targetMajor}");

        // Check if already extracted in our managed runtime directory
        var existingManaged = FindJavaExecutableInDirectory(runtimeDir, exeName);
        if (!string.IsNullOrWhiteSpace(existingManaged))
            return existingManaged;

        if (!OperatingSystem.IsWindows())
        {
            onLog?.Invoke($"[DL Launcher] Автоустановка Java {targetMajor} поддерживается на Windows; установите OpenJDK {targetMajor} через пакетный менеджер.");
            return null;
        }

        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64" : "x64";
        var metadataUrl = $"https://api.adoptium.net/v3/assets/latest/{targetMajor}/hotspot?architecture={arch}&image_type=jre&os=windows&vendor=eclipse";
        var archivePath = Path.Combine(_settings.CacheDirectory, $"temurin-jre-{targetMajor}-{arch}.zip");

        onLog?.Invoke($"[DL Launcher] Совместимая Java {targetMajor} не найдена — запрашиваю проверенную сборку Eclipse Temurin JRE {targetMajor}...");

        try
        {
            var metaJson = await _downloads.GetStringCachedAsync(metadataUrl, $"adoptium-jre-{targetMajor}-{arch}", TimeSpan.FromHours(6), ct);
            using var metaDoc = JsonDocument.Parse(metaJson);
            if (metaDoc.RootElement.ValueKind != JsonValueKind.Array || metaDoc.RootElement.GetArrayLength() == 0)
            {
                onLog?.Invoke($"[DL Launcher] Не найдены метаданные Adoptium для Java {targetMajor}.");
                return null;
            }

            var pkg = metaDoc.RootElement[0].GetProperty("binary").GetProperty("package");
            var downloadUrl = pkg.GetProperty("link").GetString();
            var expectedSha256 = pkg.TryGetProperty("checksum", out var chkEl) ? chkEl.GetString() : null;
            var expectedSize = pkg.TryGetProperty("size", out var szEl) ? szEl.GetInt64() : 0;

            if (string.IsNullOrWhiteSpace(downloadUrl) ||
                !UrlSecurityGuard.ValidateHttpsUrl(downloadUrl, allowLoopbackHttp: false) ||
                string.IsNullOrWhiteSpace(expectedSha256) ||
                expectedSha256.Trim().Length != 64)
            {
                onLog?.Invoke($"[DL Launcher] Некорректная контрольная сумма SHA-256 или ссылка Adoptium для Java {targetMajor}.");
                return null;
            }

            Directory.CreateDirectory(runtimeDir);

            await _downloads.DownloadFileAsync(new DownloadItem
            {
                Url = downloadUrl,
                DestinationPath = archivePath,
                ExpectedSha256 = expectedSha256.Trim(),
                ExpectedSize = expectedSize,
                DisplayName = $"Eclipse Temurin Java {targetMajor} JRE"
            }, progress, ct);

            onLog?.Invoke($"[DL Launcher] Безопасная распаковка Java {targetMajor} (ZipSlip/SHA-256 проверены) в {runtimeDir}...");

            if (Directory.Exists(runtimeDir))
            {
                foreach (var sub in Directory.EnumerateDirectories(runtimeDir))
                {
                    try { Directory.Delete(sub, recursive: true); } catch { /* ignore */ }
                }
            }
            Directory.CreateDirectory(runtimeDir);

            using (var zip = ZipFile.OpenRead(archivePath))
            {
                await PathSecurityGuard.ExtractArchiveSafelyAsync(
                    zip,
                    runtimeDir,
                    maxTotalBytes: 400L * 1024 * 1024,
                    maxEntryBytes: 128L * 1024 * 1024,
                    maxEntries: 12000,
                    blockExecutables: false,
                    ct: ct);
            }

            try { File.Delete(archivePath); } catch { /* ignore */ }

            var installedExe = FindJavaExecutableInDirectory(runtimeDir, exeName);
            if (!string.IsNullOrWhiteSpace(installedExe))
            {
                onLog?.Invoke($"[DL Launcher] Портативная Java {targetMajor} успешно установлена: {installedExe}");
                return installedExe;
            }

            onLog?.Invoke($"[DL Launcher] Не удалось найти {exeName} после распаковки Java {targetMajor}.");
            return null;
        }
        catch (Exception ex)
        {
            onLog?.Invoke($"[DL Launcher] Не удалось автоматически скачать Java {targetMajor}: {ex.Message}");
            return null;
        }
    }

    private static string? FindJavaExecutableInDirectory(string rootDir, string exeName)
    {
        if (!Directory.Exists(rootDir)) return null;
        try
        {
            return Directory.EnumerateFiles(rootDir, exeName, new EnumerationOptions
            {
                RecurseSubdirectories = true,
                MaxRecursionDepth = 4,
                IgnoreInaccessible = true
            }).FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static int ParseMajorVersion(string version)
    {
        if (string.IsNullOrWhiteSpace(version)) return 17;
        var clean = version.Split('-', '_', '+')[0];
        var parts = clean.Split('.');
        if (parts.Length >= 2 && parts[0] == "1" && int.TryParse(parts[1], out var legacyMajor))
            return legacyMajor;
        if (parts.Length >= 1 && int.TryParse(parts[0], out var modernMajor))
            return modernMajor;
        return 17;
    }
}
