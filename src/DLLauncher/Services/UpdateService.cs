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
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DLLauncher.Services;

public sealed record GitHubAssetInfo(string Name, string DownloadUrl, long SizeBytes);

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseNotes,
    string ReleaseUrl,
    string? AssetDownloadUrl,
    string? AssetFileName,
    string? ErrorMessage = null,
    long AssetSizeBytes = 0,
    string? Sha256SumsUrl = null);

public sealed class UpdateService : IDisposable
{
    public const string RepoOwner = "dimaladno";
    public const string RepoName = "DLLauncher";
    public const string RepoUrl = $"https://github.com/{RepoOwner}/{RepoName}";
    public const string WebsiteUrl = $"https://{RepoOwner}.github.io/{RepoName}/";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string LatestReleaseRedirectUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    private readonly HttpClient _http;

    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v is null ? new Version(4, 1, 0) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    public static string CurrentVersionString => $"{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";

    public UpdateService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"DLLauncher/{CurrentVersionString}");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public static Version? ParseNormalizedVersion(string? rawTag)
    {
        if (string.IsNullOrWhiteSpace(rawTag))
            return null;

        var clean = rawTag.Trim().TrimStart('v', 'V');
        var dashIdx = clean.IndexOf('-');
        if (dashIdx > 0) clean = clean[..dashIdx];
        var plusIdx = clean.IndexOf('+');
        if (plusIdx > 0) clean = clean[..plusIdx];

        if (!Version.TryParse(clean, out var parsed))
            return null;

        return new Version(parsed.Major, Math.Max(0, parsed.Minor), Math.Max(0, parsed.Build));
    }

    public static bool IsNewerVersion(Version current, string? latestTag, out Version normalizedLatest)
    {
        var parsed = ParseNormalizedVersion(latestTag);
        if (parsed is null)
        {
            normalizedLatest = current;
            return false;
        }

        normalizedLatest = parsed;
        return normalizedLatest > current;
    }

    public static GitHubAssetInfo? PickBestAsset(
        IReadOnlyList<GitHubAssetInfo>? assets,
        bool isWindows,
        bool isMacOs,
        bool isArm64)
    {
        if (assets is null || assets.Count == 0) return null;

        if (isWindows)
        {
            // Prefer direct portable single-file exe for zero-click instant self-update,
            // falling back cleanly to DL-Launcher-Setup.exe if only the installer is present.
            return assets.FirstOrDefault(a =>
                       a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                       !a.Name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                ?? assets.FirstOrDefault(a =>
                       a.Name.Contains("Setup", StringComparison.OrdinalIgnoreCase) &&
                       a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                ?? assets.FirstOrDefault(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        }

        if (isMacOs)
        {
            var archTag = isArm64 ? "arm64" : "x64";
            return assets.FirstOrDefault(a =>
                       a.Name.Contains(archTag, StringComparison.OrdinalIgnoreCase) &&
                       a.Name.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase))
                ?? assets.FirstOrDefault(a => a.Name.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase));
        }

        // Linux: prefer portable AppImage, fallback to .deb / .rpm / .tar.gz
        return assets.FirstOrDefault(a => a.Name.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))
            ?? assets.FirstOrDefault(a => a.Name.EndsWith(".deb", StringComparison.OrdinalIgnoreCase))
            ?? assets.FirstOrDefault(a => a.Name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase));
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        var cur = CurrentVersion;
        string? apiFailureReason = null;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            using var resp = await _http.GetAsync(LatestReleaseApiUrl, timeoutCts.Token);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(false, CurrentVersionString, CurrentVersionString, string.Empty,
                    ReleasesPageUrl, null, null, null, 0);
            }

            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                var release = JsonSerializer.Deserialize<GitHubReleaseDto>(json);
                if (release is not null && !string.IsNullOrWhiteSpace(release.TagName))
                {
                    var isNewer = IsNewerVersion(cur, release.TagName, out var normalizedLatest);
                    var assetList = release.Assets?
                        .Select(a => new GitHubAssetInfo(a.Name, a.DownloadUrl, a.Size))
                        .ToList();

                    var picked = PickBestAsset(
                        assetList,
                        OperatingSystem.IsWindows(),
                        OperatingSystem.IsMacOS(),
                        RuntimeInformation.OSArchitecture == Architecture.Arm64);
                    var sumsAsset = assetList?.FirstOrDefault(a =>
                        a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));

                    return new UpdateCheckResult(
                        IsUpdateAvailable: isNewer,
                        CurrentVersion: CurrentVersionString,
                        LatestVersion: $"{normalizedLatest.Major}.{normalizedLatest.Minor}.{normalizedLatest.Build}",
                        ReleaseNotes: string.IsNullOrWhiteSpace(release.Body)
                            ? "Улучшения стабильности, дизайна и производительности DL Launcher."
                            : release.Body.Trim(),
                        ReleaseUrl: string.IsNullOrWhiteSpace(release.HtmlUrl) ? ReleasesPageUrl : release.HtmlUrl,
                        AssetDownloadUrl: picked?.DownloadUrl,
                        AssetFileName: picked?.Name,
                        ErrorMessage: null,
                        AssetSizeBytes: picked?.SizeBytes ?? 0,
                        Sha256SumsUrl: sumsAsset?.DownloadUrl);
                }

                apiFailureReason = "Пустой ответ от GitHub Releases API.";
            }
            else
            {
                apiFailureReason = $"HTTP {(int)resp.StatusCode}";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            apiFailureReason = ex.Message;
        }

        // Zero-rate-limit fallback via github.com/releases/latest redirect + expanded_assets HTML
        var fallback = await TryCheckViaWebRedirectAsync(cur, ct);
        if (fallback is not null)
            return fallback;

        return new UpdateCheckResult(
            false,
            CurrentVersionString,
            CurrentVersionString,
            string.Empty,
            ReleasesPageUrl,
            null,
            null,
            string.IsNullOrWhiteSpace(apiFailureReason)
                ? "Нет соединения с GitHub — проверьте интернет."
                : $"Не удалось связаться с GitHub ({apiFailureReason}).",
            0);
    }

    private async Task<UpdateCheckResult?> TryCheckViaWebRedirectAsync(Version cur, CancellationToken ct)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseRedirectUrl);
            req.Headers.Accept.ParseAdd("text/html");
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode)
                return null;

            var finalUrl = resp.RequestMessage?.RequestUri?.ToString();
            var tag = ParseTagFromReleaseUrl(finalUrl);
            if (string.IsNullOrWhiteSpace(tag))
                return null;

            var isNewer = IsNewerVersion(cur, tag, out var normalizedLatest);
            var releaseUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases/tag/{tag}";

            List<GitHubAssetInfo>? assetList = null;
            if (isNewer)
            {
                try
                {
                    var expandedUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases/expanded_assets/{Uri.EscapeDataString(tag)}";
                    using var expReq = new HttpRequestMessage(HttpMethod.Get, expandedUrl);
                    expReq.Headers.Accept.ParseAdd("text/html");
                    using var expResp = await _http.SendAsync(expReq, timeoutCts.Token);
                    if (expResp.IsSuccessStatusCode)
                    {
                        var html = await expResp.Content.ReadAsStringAsync(timeoutCts.Token);
                        assetList = ParseAssetsFromExpandedHtml(html);
                    }
                }
                catch { /* releaseUrl still valid even if expanded_assets fails */ }
            }

            var picked = PickBestAsset(
                assetList,
                OperatingSystem.IsWindows(),
                OperatingSystem.IsMacOS(),
                RuntimeInformation.OSArchitecture == Architecture.Arm64);
            var sumsAsset = assetList?.FirstOrDefault(a =>
                a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));

            return new UpdateCheckResult(
                IsUpdateAvailable: isNewer,
                CurrentVersion: CurrentVersionString,
                LatestVersion: $"{normalizedLatest.Major}.{normalizedLatest.Minor}.{normalizedLatest.Build}",
                ReleaseNotes: $"Доступен новый релиз DL Launcher {tag} на GitHub Releases.",
                ReleaseUrl: releaseUrl,
                AssetDownloadUrl: picked?.DownloadUrl,
                AssetFileName: picked?.Name,
                ErrorMessage: null,
                AssetSizeBytes: picked?.SizeBytes ?? 0,
                Sha256SumsUrl: sumsAsset?.DownloadUrl);
        }
        catch
        {
            return null;
        }
    }

    public static string? ParseTagFromReleaseUrl(string? finalUrl)
    {
        if (string.IsNullOrWhiteSpace(finalUrl))
            return null;

        var m = Regex.Match(finalUrl, @"/releases/tag/([^/?#]+)", RegexOptions.IgnoreCase);
        return m.Success ? Uri.UnescapeDataString(m.Groups[1].Value.Trim()) : null;
    }

    public static List<GitHubAssetInfo> ParseAssetsFromExpandedHtml(string? html)
    {
        var results = new List<GitHubAssetInfo>();
        if (string.IsNullOrWhiteSpace(html))
            return results;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matches = Regex.Matches(html, @"href=""(/[^""]+/releases/download/[^""]+)""", RegexOptions.IgnoreCase);
        foreach (Match m in matches)
        {
            var rel = m.Groups[1].Value;
            if (!seen.Add(rel)) continue;
            var fileName = Uri.UnescapeDataString(rel.Split('/').LastOrDefault() ?? string.Empty);
            if (string.IsNullOrWhiteSpace(fileName)) continue;
            results.Add(new GitHubAssetInfo(fileName, "https://github.com" + rel, 0));
        }
        return results;
    }
    public static bool IsTrustedReleaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        var host = uri.Host;
        if (host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            return uri.AbsolutePath.StartsWith($"/{RepoOwner}/{RepoName}/", StringComparison.OrdinalIgnoreCase);

        return host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("github-releases.githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<(bool Success, bool ShouldExitLauncher, string Message)> DownloadAndApplyUpdateAsync(
        UpdateCheckResult update,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(update.AssetDownloadUrl) || string.IsNullOrWhiteSpace(update.AssetFileName))
        {
            OpenUrl(update.ReleaseUrl);
            return (false, false, "Сборка для вашей ОС ещё собирается в GitHub Actions — открыта страница релизов.");
        }

        if (!IsTrustedReleaseUrl(update.AssetDownloadUrl))
            return (false, false, "Заблокирована загрузка обновления из недоверенного источника.");

        string? tmpFile = null;
        try
        {
            var stageDir = OperatingSystem.IsWindows()
                ? Path.Combine(Path.GetTempPath(), "DLLauncher-Update")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

            Directory.CreateDirectory(stageDir);
            var safeFileName = Path.GetFileName(update.AssetFileName);
            var targetFile = Path.Combine(stageDir, safeFileName);
            tmpFile = targetFile + ".downloading";
            if (File.Exists(tmpFile)) File.Delete(tmpFile);

            using (var dlClient = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            {
                dlClient.DefaultRequestHeaders.UserAgent.ParseAdd($"DLLauncher/{CurrentVersionString}");
                using var resp = await dlClient.GetAsync(update.AssetDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                if (resp.RequestMessage?.RequestUri is { } finalUri && !IsTrustedReleaseUrl(finalUri.ToString()))
                    return (false, false, "Редирект загрузки обновления ведёт на недоверенный домен.");

                var totalBytes = resp.Content.Headers.ContentLength ?? update.AssetSizeBytes;
                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fs = new FileStream(tmpFile, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);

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

            // Basic binary integrity check (guard against truncated HTML error pages)
            var fileInfo = new FileInfo(tmpFile);
            if (!fileInfo.Exists || fileInfo.Length < 1024 * 1024)
            {
                try { File.Delete(tmpFile); } catch { /* ignore */ }
                return (false, false, "Скачанный файл обновления повреждён или неполный.");
            }

            if (safeFileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                var header = new byte[2];
                using (var check = File.OpenRead(tmpFile))
                    _ = check.Read(header, 0, 2);
                if (header[0] != (byte)'M' || header[1] != (byte)'Z')
                {
                    try { File.Delete(tmpFile); } catch { /* ignore */ }
                    return (false, false, "Скачанный .exe не прошёл проверку заголовка PE.");
                }
            }

            // Optional SHA-256 verification against GitHub Release SHA256SUMS.txt
            if (!string.IsNullOrWhiteSpace(update.Sha256SumsUrl) && IsTrustedReleaseUrl(update.Sha256SumsUrl))
            {
                try
                {
                    var sumsText = await _http.GetStringAsync(update.Sha256SumsUrl, ct);
                    var expectedHash = ParseExpectedSha256(sumsText, safeFileName);
                    if (!string.IsNullOrWhiteSpace(expectedHash))
                    {
                        await using var verifyStream = File.OpenRead(tmpFile);
                        var actualBytes = await System.Security.Cryptography.SHA256.HashDataAsync(verifyStream, ct);
                        var actualHash = Convert.ToHexString(actualBytes);
                        if (!actualHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                        {
                            try { File.Delete(tmpFile); } catch { /* ignore */ }
                            return (false, false, "Контрольная сумма SHA-256 файла обновления не совпала.");
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { /* non-fatal if SHA256SUMS fetch timed out */ }
            }

            File.Move(tmpFile, targetFile, overwrite: true);
            tmpFile = null;

            if (OperatingSystem.IsWindows())
            {
                if (safeFileName.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo { FileName = targetFile, UseShellExecute = true });
                    return (true, true, "Установщик обновления запущен. Лаунчер закроется для завершения обновления.");
                }

                var currentExe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(currentExe) &&
                    currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    !Path.GetFileName(currentExe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                {
                    var cmdPath = Path.Combine(stageDir, "apply_update.cmd");
                    var pid = Environment.ProcessId;
                    var script =
                        "@echo off\r\n" +
                        "chcp 65001 >nul\r\n" +
                        "setlocal\r\n" +
                        "set \"SRC=" + targetFile + "\"\r\n" +
                        "set \"DST=" + currentExe + "\"\r\n" +
                        "set \"BAK=" + currentExe + ".prev.bak\"\r\n" +
                        "for /L %%i in (1,1,25) do (\r\n" +
                        "  tasklist /FI \"PID eq " + pid + "\" 2>nul | find \"" + pid + "\" >nul\r\n" +
                        "  if errorlevel 1 goto apply\r\n" +
                        "  timeout /t 1 /nobreak >nul\r\n" +
                        ")\r\n" +
                        ":apply\r\n" +
                        "if exist \"%DST%\" copy /y \"%DST%\" \"%BAK%\" >nul 2>&1\r\n" +
                        "for /L %%r in (1,1,15) do (\r\n" +
                        "  move /y \"%SRC%\" \"%DST%\" >nul 2>&1\r\n" +
                        "  if not errorlevel 1 goto verify\r\n" +
                        "  timeout /t 1 /nobreak >nul\r\n" +
                        ")\r\n" +
                        "goto rollback\r\n" +
                        ":verify\r\n" +
                        "if not exist \"%DST%\" goto rollback\r\n" +
                        "if exist \"%BAK%\" del /f /q \"%BAK%\" >nul 2>&1\r\n" +
                        "goto launch\r\n" +
                        ":rollback\r\n" +
                        "if exist \"%BAK%\" move /y \"%BAK%\" \"%DST%\" >nul 2>&1\r\n" +
                        ":launch\r\n" +
                        "start \"\" \"%DST%\"\r\n" +
                        "del \"%~f0\" >nul 2>&1\r\n";

                    await File.WriteAllTextAsync(cmdPath, script, new System.Text.UTF8Encoding(false), ct);
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c \"\"{cmdPath}\"\"",
                        UseShellExecute = false,
                        WindowStyle = ProcessWindowStyle.Hidden,
                        CreateNoWindow = true
                    });
                    return (true, true, $"Обновление v{update.LatestVersion} скачано — лаунчер перезапускается…");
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

                    var currentAppImage = Environment.GetEnvironmentVariable("APPIMAGE");
                    if (!string.IsNullOrWhiteSpace(currentAppImage) && File.Exists(currentAppImage))
                    {
                        var shPath = Path.Combine(Path.GetTempPath(), "dl_apply_update.sh");
                        var sh =
                            "#!/usr/bin/env bash\n" +
                            "sleep 1\n" +
                            $"mv -f \"{targetFile}\" \"{currentAppImage}\"\n" +
                            $"chmod +x \"{currentAppImage}\"\n" +
                            $"nohup \"{currentAppImage}\" >/dev/null 2>&1 &\n" +
                            "rm -f \"$0\"\n";
                        await File.WriteAllTextAsync(shPath, sh, ct);
                        Process.Start(new ProcessStartInfo { FileName = "/bin/bash", Arguments = $"\"{shPath}\"", UseShellExecute = false });
                        return (true, true, $"Обновление v{update.LatestVersion} применено — перезапуск AppImage…");
                    }
                }
                catch { /* fallback to folder open */ }
            }

            if (OperatingSystem.IsMacOS() && targetFile.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase))
            {
                OpenUrl(targetFile);
                return (true, false, $"Образ v{update.LatestVersion} открыт — перетащите DL Launcher.app в Applications.");
            }

            OpenUrl(stageDir);
            return (true, false, $"Обновление скачано в: {targetFile}");
        }
        catch (OperationCanceledException)
        {
            if (tmpFile is not null && File.Exists(tmpFile))
                try { File.Delete(tmpFile); } catch { /* ignore */ }
            return (false, false, "Скачивание обновления отменено.");
        }
        catch (Exception ex)
        {
            if (tmpFile is not null && File.Exists(tmpFile))
                try { File.Delete(tmpFile); } catch { /* ignore */ }
            return (false, false, $"Ошибка скачивания обновления: {ex.Message}");
        }
    }

    public static string? ParseExpectedSha256(string sha256SumsContent, string fileName)
    {
        if (string.IsNullOrWhiteSpace(sha256SumsContent) || string.IsNullOrWhiteSpace(fileName))
            return null;

        foreach (var rawLine in sha256SumsContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                var candidateName = parts[^1].TrimStart('*');
                if (candidateName.Equals(fileName, StringComparison.OrdinalIgnoreCase) && parts[0].Length == 64)
                    return parts[0];
            }
        }
        return null;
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

        [JsonPropertyName("size")]
        public long Size { get; set; }
    }
}
