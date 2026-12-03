using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace DLLauncher.Services;

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseNotes,
    string ReleaseUrl,
    string? AssetDownloadUrl,
    string? AssetFileName,
    string? ErrorMessage = null);

public sealed class UpdateService : IDisposable
{
    public const string RepoOwner = "dimaladno";
    public const string RepoName = "DLLauncher";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    private readonly HttpClient _http;

    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v is null ? new Version(1, 3, 0) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    public static string CurrentVersionString => $"{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";

    public UpdateService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"DLLauncher/{CurrentVersionString}");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        var cur = CurrentVersion;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            using var resp = await _http.GetAsync(LatestReleaseApiUrl, timeoutCts.Token);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(false, CurrentVersionString, CurrentVersionString, string.Empty,
                    ReleasesPageUrl, null, null, null);
            }

            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
            var release = JsonSerializer.Deserialize<GitHubReleaseDto>(json);
            if (release is null || string.IsNullOrWhiteSpace(release.TagName))
            {
                return new UpdateCheckResult(false, CurrentVersionString, CurrentVersionString, string.Empty,
                    ReleasesPageUrl, null, null, "Пустой ответ от GitHub Releases.");
            }

            var tagClean = release.TagName.Trim().TrimStart('v', 'V');
            var dashIdx = tagClean.IndexOf('-');
            if (dashIdx > 0) tagClean = tagClean[..dashIdx];

            if (!Version.TryParse(tagClean, out var latestVer))
                latestVer = cur;

            var normalizedLatest = new Version(latestVer.Major, Math.Max(0, latestVer.Minor), Math.Max(0, latestVer.Build));
            var isNewer = normalizedLatest > cur;
            var picked = PickBestAssetForCurrentOs(release.Assets);

            return new UpdateCheckResult(
                IsUpdateAvailable: isNewer,
                CurrentVersion: CurrentVersionString,
                LatestVersion: $"{normalizedLatest.Major}.{normalizedLatest.Minor}.{normalizedLatest.Build}",
                ReleaseNotes: release.Body ?? string.Empty,
                ReleaseUrl: string.IsNullOrWhiteSpace(release.HtmlUrl) ? ReleasesPageUrl : release.HtmlUrl,
                AssetDownloadUrl: picked?.DownloadUrl,
                AssetFileName: picked?.Name,
                ErrorMessage: null);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, CurrentVersionString, CurrentVersionString, string.Empty,
                ReleasesPageUrl, null, null, ex.Message);
        }
    }

    public async Task<(bool Success, bool ShouldExitLauncher, string Message)> DownloadAndApplyUpdateAsync(
        UpdateCheckResult update,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(update.AssetDownloadUrl) || string.IsNullOrWhiteSpace(update.AssetFileName))
        {
            OpenUrl(update.ReleaseUrl);
            return (false, false, "Прямой бинарник для вашей ОС ещё собирается в GitHub Actions — открыта страница релизов.");
        }

        try
        {
            var stageDir = OperatingSystem.IsWindows()
                ? Path.Combine(Path.GetTempPath(), "DLLauncher-Update")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

            Directory.CreateDirectory(stageDir);
            var targetFile = Path.Combine(stageDir, update.AssetFileName);

            using (var dlClient = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            {
                dlClient.DefaultRequestHeaders.UserAgent.ParseAdd($"DLLauncher/{CurrentVersionString}");
                using var resp = await dlClient.GetAsync(update.AssetDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();

                var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fs = new FileStream(targetFile, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);

                var buffer = new byte[65536];
                long totalRead = 0;
                int read;
                while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                    totalRead += read;
                    if (totalBytes > 0)
                        progress?.Report(Math.Clamp(totalRead * 100.0 / totalBytes, 0, 100));
                }
                progress?.Report(100);
            }

            if (OperatingSystem.IsWindows())
            {
                if (update.AssetFileName.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo { FileName = targetFile, UseShellExecute = true });
                    return (true, true, "Установщик обновления запущен. Лаунчер сейчас закроется для завершения обновления.");
                }

                var currentExe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(currentExe) && currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    var cmdPath = Path.Combine(stageDir, "apply_update.cmd");
                    var script =
                        "@echo off\r\n" +
                        "timeout /t 2 /nobreak >nul\r\n" +
                        $"move /y \"{targetFile}\" \"{currentExe}\" >nul\r\n" +
                        $"start \"\" \"{currentExe}\"\r\n" +
                        "del \"%~f0\"\r\n";
                    await File.WriteAllTextAsync(cmdPath, script, ct);
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = cmdPath,
                        UseShellExecute = true,
                        WindowStyle = ProcessWindowStyle.Hidden,
                        CreateNoWindow = true
                    });
                    return (true, true, "Обновление скачано и будет применено автоматически при перезапуске...");
                }
            }

            if (OperatingSystem.IsLinux() && targetFile.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    File.SetUnixFileMode(targetFile,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                        UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
                catch { /* ignore */ }
            }

            OpenUrl(stageDir);
            return (true, false, $"Обновление скачано в: {targetFile}");
        }
        catch (Exception ex)
        {
            return (false, false, $"Ошибка скачивания обновления: {ex.Message}");
        }
    }

    private static GitHubAssetDto? PickBestAssetForCurrentOs(List<GitHubAssetDto>? assets)
    {
        if (assets is null || assets.Count == 0) return null;

        if (OperatingSystem.IsWindows())
        {
            return assets.FirstOrDefault(a => a.Name.Contains("Setup", StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                ?? assets.FirstOrDefault(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        }

        if (OperatingSystem.IsMacOS())
        {
            var archTag = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
            return assets.FirstOrDefault(a => a.Name.Contains(archTag, StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase))
                ?? assets.FirstOrDefault(a => a.Name.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase));
        }

        // Linux
        return assets.FirstOrDefault(a => a.Name.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))
            ?? assets.FirstOrDefault(a => a.Name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase));
    }

    public static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    public void Dispose() => _http.Dispose();

    private sealed class GitHubReleaseDto
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; set; }

        [JsonPropertyName("body")]
        public string? Body { get; set; }

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubAssetDto>? Assets { get; set; }
    }

    private sealed class GitHubAssetDto
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("browser_download_url")]
        public string DownloadUrl { get; set; } = string.Empty;
    }
}
