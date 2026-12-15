using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;
using DLLauncher.Services.Security;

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
    string? Sha256SumsUrl = null,
    string? ManifestUrl = null,
    string? ManifestSigUrl = null);

public sealed class UpdateService : IDisposable
{
    public const string RepoOwner = "dimaladno";
    public const string RepoName = "DLLauncher";
    public const string RepoUrl = $"https://github.com/{RepoOwner}/{RepoName}";
    public const string WebsiteUrl = $"https://{RepoOwner}.github.io/{RepoName}/";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string LatestReleaseRedirectUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";
    private const long MaxUpdatePackageBytes = 250L * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly ISettingsService? _settings;
    private readonly ISecureTokenStore? _tokenStore;
    private readonly ReleaseManifestVerifier _manifestVerifier;
    private readonly HttpMessageHandler? _customHandler;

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
        : this(null, null, null, null)
    {
    }

    public UpdateService(
        ISettingsService? settings,
        ISecureTokenStore? tokenStore = null,
        ReleaseManifestVerifier? manifestVerifier = null,
        HttpMessageHandler? httpHandler = null)
    {
        _settings = settings;
        _tokenStore = tokenStore;
        _manifestVerifier = manifestVerifier ?? new ReleaseManifestVerifier();
        _customHandler = httpHandler;

        if (httpHandler is not null)
        {
            _http = new HttpClient(httpHandler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(15) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd($"DLLauncher/{CurrentVersionString}");
        }
        else
        {
            _http = UrlSecurityGuard.CreateSecureHttpClient(TimeSpan.FromSeconds(15), maxResponseContentBufferBytes: 2 * 1024 * 1024);
            _http.DefaultRequestHeaders.UserAgent.Clear();
            _http.DefaultRequestHeaders.UserAgent.ParseAdd($"DLLauncher/{CurrentVersionString}");
        }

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
                        .Where(a => !string.IsNullOrWhiteSpace(a.Name) && IsTrustedReleaseUrl(a.DownloadUrl))
                        .Select(a => new GitHubAssetInfo(a.Name, a.DownloadUrl, a.Size))
                        .ToList();

                    var picked = PickBestAsset(
                        assetList,
                        OperatingSystem.IsWindows(),
                        OperatingSystem.IsMacOS(),
                        RuntimeInformation.OSArchitecture == Architecture.Arm64);
                    var sumsAsset = assetList?.FirstOrDefault(a =>
                        a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));
                    var manifestAsset = assetList?.FirstOrDefault(a =>
                        a.Name.Equals("dl-release-manifest.json", StringComparison.OrdinalIgnoreCase));
                    var manifestSigAsset = assetList?.FirstOrDefault(a =>
                        a.Name.Equals("dl-release-manifest.json.sig", StringComparison.OrdinalIgnoreCase));

                    var safeReleaseUrl = IsTrustedReleaseUrl(release.HtmlUrl) ? release.HtmlUrl! : ReleasesPageUrl;

                    return new UpdateCheckResult(
                        IsUpdateAvailable: isNewer,
                        CurrentVersion: CurrentVersionString,
                        LatestVersion: $"{normalizedLatest.Major}.{normalizedLatest.Minor}.{normalizedLatest.Build}",
                        ReleaseNotes: string.IsNullOrWhiteSpace(release.Body)
                            ? "Улучшения стабильности, безопасности, дизайна и производительности DL Launcher."
                            : SensitiveDataRedactor.Redact(release.Body.Trim()),
                        ReleaseUrl: safeReleaseUrl,
                        AssetDownloadUrl: picked?.DownloadUrl,
                        AssetFileName: picked?.Name,
                        ErrorMessage: null,
                        AssetSizeBytes: picked?.SizeBytes ?? 0,
                        Sha256SumsUrl: sumsAsset?.DownloadUrl,
                        ManifestUrl: manifestAsset?.DownloadUrl,
                        ManifestSigUrl: manifestSigAsset?.DownloadUrl);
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
            apiFailureReason = SensitiveDataRedactor.Redact(ex.Message);
        }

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
            var releaseUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases/tag/{Uri.EscapeDataString(tag)}";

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
                catch { /* releaseUrl still valid */ }
            }

            var picked = PickBestAsset(
                assetList,
                OperatingSystem.IsWindows(),
                OperatingSystem.IsMacOS(),
                RuntimeInformation.OSArchitecture == Architecture.Arm64);
            var sumsAsset = assetList?.FirstOrDefault(a =>
                a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));
            var manifestAsset = assetList?.FirstOrDefault(a =>
                a.Name.Equals("dl-release-manifest.json", StringComparison.OrdinalIgnoreCase));
            var manifestSigAsset = assetList?.FirstOrDefault(a =>
                a.Name.Equals("dl-release-manifest.json.sig", StringComparison.OrdinalIgnoreCase));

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
                Sha256SumsUrl: sumsAsset?.DownloadUrl,
                ManifestUrl: manifestAsset?.DownloadUrl,
                ManifestSigUrl: manifestSigAsset?.DownloadUrl);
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
            if (!PathSecurityGuard.IsSafeSingleFileName(fileName)) continue;
            var fullUrl = "https://github.com" + rel;
            if (!IsTrustedReleaseUrl(fullUrl)) continue;
            results.Add(new GitHubAssetInfo(fileName, fullUrl, 0));
        }
        return results;
    }

    public static bool IsTrustedReleaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrEmpty(uri.UserInfo))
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

        if (!PathSecurityGuard.IsSafeSingleFileName(update.AssetFileName))
        {
            SecurityAuditService.Current?.Record("UPDATE_INVALID_FILENAME", WarningSeverity.Error,
                $"Rejected unsafe asset filename '{update.AssetFileName}'.");
            return (false, false, "Имя файла обновления содержит недопустимые символы.");
        }

        if (!IsTrustedReleaseUrl(update.AssetDownloadUrl))
        {
            SecurityAuditService.Current?.Record("UPDATE_UNTRUSTED_URL", WarningSeverity.Error,
                $"Blocked update download from untrusted URL '{SensitiveDataRedactor.Redact(update.AssetDownloadUrl)}'.");
            return (false, false, "Заблокирована загрузка обновления из недоверенного источника.");
        }

        if (!_manifestVerifier.HasConfiguredKeys)
        {
            SecurityAuditService.Current?.Record("UPDATE_NO_PINNED_KEYS", WarningSeverity.Warning,
                "Blocked auto-update because no release signing public key is pinned in ReleaseManifestVerifier.");
            OpenUrl(update.ReleaseUrl);
            return (false, false,
                "Автообновление приостановлено: в сборке не настроены доверенные публичные ключи подписи манифеста. Открыта страница релизов для ручной проверки.");
        }

        if (string.IsNullOrWhiteSpace(update.ManifestUrl) || string.IsNullOrWhiteSpace(update.ManifestSigUrl))
        {
            SecurityAuditService.Current?.Record("UPDATE_MANIFEST_MISSING", WarningSeverity.Error,
                $"Blocked unsigned release v{update.LatestVersion} (missing dl-release-manifest.json or .sig).");
            return (false, false,
                "КРИТИЧЕСКАЯ ОШИБКА: в релизе отсутствует подписанный манифест (dl-release-manifest.json / .sig). Автоустановка отменена.");
        }

        if (!IsTrustedReleaseUrl(update.ManifestUrl) || !IsTrustedReleaseUrl(update.ManifestSigUrl))
        {
            SecurityAuditService.Current?.Record("UPDATE_MANIFEST_UNTRUSTED_URL", WarningSeverity.Error,
                "Blocked manifest download from untrusted host.");
            return (false, false, "URL подписанного манифеста указывает на недоверенный домен.");
        }

        byte[] manifestBytes;
        string manifestSig;
        try
        {
            manifestBytes = await ReadBoundedBytesAsync(_http, update.ManifestUrl, ReleaseManifestVerifier.MaxManifestBytes, ct);
            var sigBytes = await ReadBoundedBytesAsync(_http, update.ManifestSigUrl, ReleaseManifestVerifier.MaxSignatureBytes, ct);
            manifestSig = Encoding.UTF8.GetString(sigBytes).Trim();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            SecurityAuditService.Current?.Record("UPDATE_MANIFEST_FETCH_FAILED", WarningSeverity.Error,
                $"Failed to fetch signed manifest: {SensitiveDataRedactor.Redact(ex.Message)}");
            return (false, false, $"Не удалось загрузить подписанный манифест обновления: {ex.Message}");
        }

        var expectedPlatform = OperatingSystem.IsWindows()
            ? "windows"
            : OperatingSystem.IsMacOS() ? "macos" : "linux";
        var expectedArch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";

        var highestSeq = _settings is not null
            ? await ReleaseManifestVerifier.LoadHighestVerifiedSequenceAsync(_settings.AppDataRoot, _tokenStore, ct)
            : 0L;

        var safeFileName = Path.GetFileName(update.AssetFileName);
        var manifestResult = _manifestVerifier.Verify(
            manifestBytes,
            manifestSig,
            CurrentVersion,
            highestSeq,
            expectedPlatform,
            expectedArch,
            safeFileName);

        if (!manifestResult.IsValid || manifestResult.MatchedAsset is null || manifestResult.Manifest is null)
        {
            return (false, false, manifestResult.Message);
        }

        var verifiedAsset = manifestResult.MatchedAsset;
        if (!verifiedAsset.Name.Equals(safeFileName, StringComparison.OrdinalIgnoreCase))
        {
            SecurityAuditService.Current?.Record("UPDATE_ASSET_MISMATCH", WarningSeverity.Error,
                $"Signed manifest asset mismatch: expected '{safeFileName}', manifest had '{verifiedAsset.Name}'.");
            return (false, false, "Имя файла обновления не совпадает с подписанным манифестом.");
        }

        if (verifiedAsset.Size <= 0 || verifiedAsset.Size > MaxUpdatePackageBytes)
        {
            return (false, false, "Размер пакета в подписанном манифесте превышает допустимый предел.");
        }

        if (!string.IsNullOrWhiteSpace(update.Sha256SumsUrl) && IsTrustedReleaseUrl(update.Sha256SumsUrl))
        {
            try
            {
                var sumsBytes = await ReadBoundedBytesAsync(_http, update.Sha256SumsUrl, 64 * 1024, ct);
                var sumsText = Encoding.UTF8.GetString(sumsBytes);
                var sumsHash = ParseExpectedSha256(sumsText, safeFileName);
                if (!string.IsNullOrWhiteSpace(sumsHash) &&
                    !sumsHash.Equals(verifiedAsset.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    SecurityAuditService.Current?.Record("UPDATE_CHECKSUM_CONFLICT", WarningSeverity.Error,
                        $"SHA256SUMS.txt differs from signed manifest for {safeFileName}.");
                    return (false, false, "Контрольная сумма SHA256SUMS.txt конфликтует с подписанным манифестом.");
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                return (false, false, $"Не удалось проверить SHA256SUMS.txt: {ex.Message}");
            }
        }

        string? tmpFile = null;
        try
        {
            var stageDir = _settings is not null
                ? Path.Combine(_settings.AppDataRoot, "staging", "update")
                : (OperatingSystem.IsWindows()
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DLLauncher", "UpdateStaging")
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "DLLauncher", "UpdateStaging"));

            Directory.CreateDirectory(stageDir);
            if (PathSecurityGuard.ContainsReparsePointInTree(stageDir))
                return (false, false, "Каталог временной загрузки обновления содержит ненадёжную символическую ссылку.");

            var targetFile = Path.Combine(stageDir, safeFileName);
            if (!PathSecurityGuard.IsPathInside(stageDir, targetFile))
                return (false, false, "Недопустимый путь назначения файла обновления.");

            tmpFile = targetFile + $".{Guid.NewGuid():N}.downloading";

            using (var dlClient = CreateDownloadClient())
            {
                using var resp = await dlClient.GetAsync(update.AssetDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                if (resp.RequestMessage?.RequestUri is { } finalUri && !IsTrustedReleaseUrl(finalUri.ToString()))
                {
                    SecurityAuditService.Current?.Record("UPDATE_UNTRUSTED_REDIRECT", WarningSeverity.Error,
                        $"Blocked redirect to untrusted domain '{finalUri.Host}'.");
                    return (false, false, "Редирект загрузки обновления ведёт на недоверенный домен.");
                }

                var declaredLength = resp.Content.Headers.ContentLength;
                if (declaredLength.HasValue && declaredLength.Value != verifiedAsset.Size)
                {
                    SecurityAuditService.Current?.Record("UPDATE_SIZE_MISMATCH", WarningSeverity.Error,
                        $"Server Content-Length {declaredLength} != signed manifest size {verifiedAsset.Size}.");
                    return (false, false, "Размер загружаемого файла обновления не совпадает с подписанным манифестом.");
                }

                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fs = new FileStream(tmpFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);

                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[65536];
                long totalRead = 0;
                int read;
                while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                {
                    totalRead += read;
                    if (totalRead > verifiedAsset.Size || totalRead > MaxUpdatePackageBytes)
                    {
                        return (false, false, "Поток загрузки превысил размер, заявленный в подписанным манифесте.");
                    }

                    sha.AppendData(buffer, 0, read);
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                    progress?.Report(Math.Clamp(totalRead * 100.0 / verifiedAsset.Size, 0, 100));
                }

                if (totalRead != verifiedAsset.Size)
                {
                    return (false, false, $"Размер скачанного файла ({totalRead} Б) не совпадает с манифестом ({verifiedAsset.Size} Б).");
                }

                var actualSha = Convert.ToHexString(sha.GetHashAndReset());
                if (!actualSha.Equals(verifiedAsset.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    SecurityAuditService.Current?.Record("UPDATE_SHA256_MISMATCH", WarningSeverity.Error,
                        $"Update asset {safeFileName} SHA-256 mismatch (expected {verifiedAsset.Sha256}, got {actualSha}).");
                    return (false, false, "КРИТИЧЕСКАЯ ОШИБКА: контрольная сумма SHA-256 файла обновления не совпала.");
                }

                progress?.Report(100);
            }

            if (!ReleaseManifestVerifier.VerifyBinaryHeaderForPlatform(tmpFile, safeFileName))
            {
                SecurityAuditService.Current?.Record("UPDATE_INVALID_BINARY_HEADER", WarningSeverity.Error,
                    $"Update binary {safeFileName} failed platform header inspection.");
                return (false, false, "Скачанный файл обновления не соответствует формату исполняемого пакета для этой ОС.");
            }

            File.Move(tmpFile, targetFile, overwrite: true);
            tmpFile = null;

            if (_settings is not null)
            {
                await ReleaseManifestVerifier.SaveHighestVerifiedSequenceAsync(
                    _settings.AppDataRoot,
                    _tokenStore,
                    manifestResult.Manifest.Sequence,
                    manifestResult.Manifest.Version,
                    ct);
            }

            SecurityAuditService.Current?.Record("UPDATE_VERIFIED_AND_STAGED", WarningSeverity.Info,
                $"Verified signed release v{manifestResult.Manifest.Version} (seq={manifestResult.Manifest.Sequence}, key={manifestResult.Manifest.KeyId}, asset={safeFileName}).");

            return await ApplyVerifiedStagedAssetAsync(targetFile, safeFileName, manifestResult.Manifest.Version, verifiedAsset.Sha256, ct);
        }
        catch (OperationCanceledException)
        {
            CleanupTempFile(tmpFile);
            return (false, false, "Скачивание обновления отменено.");
        }
        catch (Exception ex)
        {
            CleanupTempFile(tmpFile);
            SecurityAuditService.Current?.Record("UPDATE_FAILED", WarningSeverity.Error,
                $"Update apply error: {SensitiveDataRedactor.Redact(ex.Message)}");
            return (false, false, $"Ошибка скачивания или проверки обновления: {ex.Message}");
        }
    }
    private async Task<(bool Success, bool ShouldExitLauncher, string Message)> ApplyVerifiedStagedAssetAsync(
        string targetFile,
        string safeFileName,
        string targetVersion,
        string verifiedSha256,
        CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
        {
            if (safeFileName.Contains("Setup", StringComparison.OrdinalIgnoreCase))
            {
                Process.Start(new ProcessStartInfo { FileName = targetFile, UseShellExecute = true });
                return (true, true, "Проверенный установщик обновления запущен. Лаунчер закроется для завершения обновления.");
            }

            var currentExe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(currentExe) &&
                currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                !Path.GetFileName(currentExe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                if (PathSecurityGuard.ContainsCmdShellMetacharacters(targetFile) ||
                    PathSecurityGuard.ContainsCmdShellMetacharacters(currentExe) ||
                    PathSecurityGuard.ContainsReparsePointInTree(currentExe))
                {
                    return (false, false, "Обнаружены небезопасные символы или символическая ссылка в пути установки.");
                }

                if (_settings is not null)
                    await TryUpdateInstallManifestAsync(_settings.AppDataRoot, targetVersion, verifiedSha256, ct);

                var stageDir = Path.GetDirectoryName(targetFile)!;
                var cmdPath = Path.Combine(stageDir, "apply_update.cmd");
                var staticScript =
                    "@echo off\r\n" +
                    "chcp 65001 >nul\r\n" +
                    "setlocal\r\n" +
                    "for /L %%i in (1,1,25) do (\r\n" +
                    "  tasklist /FI \"PID eq %DL_UPD_PID%\" 2>nul | find \"%DL_UPD_PID%\" >nul\r\n" +
                    "  if errorlevel 1 goto apply\r\n" +
                    "  timeout /t 1 /nobreak >nul\r\n" +
                    ")\r\n" +
                    ":apply\r\n" +
                    "if exist \"%DL_UPD_DST%\" copy /y \"%DL_UPD_DST%\" \"%DL_UPD_BAK%\" >nul 2>&1\r\n" +
                    "for /L %%r in (1,1,15) do (\r\n" +
                    "  move /y \"%DL_UPD_SRC%\" \"%DL_UPD_DST%\" >nul 2>&1\r\n" +
                    "  if not errorlevel 1 goto verify\r\n" +
                    "  timeout /t 1 /nobreak >nul\r\n" +
                    ")\r\n" +
                    "goto rollback\r\n" +
                    ":verify\r\n" +
                    "if not exist \"%DL_UPD_DST%\" goto rollback\r\n" +
                    "if exist \"%DL_UPD_BAK%\" del /f /q \"%DL_UPD_BAK%\" >nul 2>&1\r\n" +
                    "goto launch\r\n" +
                    ":rollback\r\n" +
                    "if exist \"%DL_UPD_BAK%\" move /y \"%DL_UPD_BAK%\" \"%DL_UPD_DST%\" >nul 2>&1\r\n" +
                    ":launch\r\n" +
                    "start \"\" \"%DL_UPD_DST%\"\r\n" +
                    "del \"%~f0\" >nul 2>&1\r\n";

                await File.WriteAllTextAsync(cmdPath, staticScript, new UTF8Encoding(false), ct);
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c \"\"" + cmdPath + "\"\"",
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true
                };
                psi.Environment["DL_UPD_PID"] = Environment.ProcessId.ToString();
                psi.Environment["DL_UPD_SRC"] = targetFile;
                psi.Environment["DL_UPD_DST"] = currentExe;
                psi.Environment["DL_UPD_BAK"] = currentExe + ".prev.bak";
                Process.Start(psi);

                return (true, true, $"Подписанное обновление v{targetVersion} проверено — лаунчер перезапускается…");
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
                if (!string.IsNullOrWhiteSpace(currentAppImage) && File.Exists(currentAppImage) &&
                    !PathSecurityGuard.ContainsReparsePointInTree(currentAppImage))
                {
                    var stageDir = Path.GetDirectoryName(targetFile)!;
                    var shPath = Path.Combine(stageDir, "dl_apply_update.sh");
                    var staticSh =
                        "#!/usr/bin/env bash\n" +
                        "set -euo pipefail\n" +
                        "SRC=\"$1\"\n" +
                        "DST=\"$2\"\n" +
                        "sleep 1\n" +
                        "cp -f \"$DST\" \"${DST}.prev.bak\" || true\n" +
                        "if mv -f \"$SRC\" \"$DST\" && chmod +x \"$DST\"; then\n" +
                        "  rm -f \"${DST}.prev.bak\"\n" +
                        "else\n" +
                        "  [ -f \"${DST}.prev.bak\" ] && mv -f \"${DST}.prev.bak\" \"$DST\" || true\n" +
                        "fi\n" +
                        "nohup \"$DST\" >/dev/null 2>&1 &\n" +
                        "rm -f \"$0\"\n";

                    await File.WriteAllTextAsync(shPath, staticSh, new UTF8Encoding(false), ct);
                    var psi = new ProcessStartInfo { FileName = "/bin/bash", UseShellExecute = false };
                    psi.ArgumentList.Add(shPath);
                    psi.ArgumentList.Add(targetFile);
                    psi.ArgumentList.Add(currentAppImage);
                    Process.Start(psi);
                    return (true, true, $"Подписанное обновление v{targetVersion} применено — перезапуск AppImage…");
                }
            }
            catch { /* fallback to folder open */ }
        }

        if (OperatingSystem.IsMacOS() && targetFile.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase))
        {
            OpenUrl(targetFile);
            return (true, false, $"Проверенный образ v{targetVersion} открыт — перетащите DL Launcher.app в Applications.");
        }

        UrlSecurityGuard.SafeOpenDirectory(Path.GetDirectoryName(targetFile));
        return (true, false, $"Проверенное обновление скачано в: {targetFile}");
    }

    private HttpClient CreateDownloadClient()
    {
        if (_customHandler is not null)
        {
            var c = new HttpClient(_customHandler, disposeHandler: false) { Timeout = TimeSpan.FromMinutes(10) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd($"DLLauncher/{CurrentVersionString}");
            return c;
        }

        var client = UrlSecurityGuard.CreateSecureHttpClient(TimeSpan.FromMinutes(10), maxResponseContentBufferBytes: MaxUpdatePackageBytes);
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"DLLauncher/{CurrentVersionString}");
        return client;
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(HttpClient client, string url, int maxBytes, CancellationToken ct)
    {
        using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        if (resp.RequestMessage?.RequestUri is { } finalUri && !IsTrustedReleaseUrl(finalUri.ToString()))
            throw new InvalidOperationException("Untrusted redirect URL.");

        if (resp.Content.Headers.ContentLength is long len && len > maxBytes)
            throw new InvalidDataException($"Response length {len} exceeds bound {maxBytes}.");

        await using var s = await resp.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int read;
        while ((read = await s.ReadAsync(buf, ct)) > 0)
        {
            if (ms.Length + read > maxBytes)
                throw new InvalidDataException($"Stream exceeded bound {maxBytes}.");
            ms.Write(buf, 0, read);
        }
        return ms.ToArray();
    }

    private static async Task TryUpdateInstallManifestAsync(
        string appDataRoot,
        string newVersion,
        string newExeSha256,
        CancellationToken ct)
    {
        try
        {
            var manifestPath = Path.Combine(appDataRoot, "installer", "install-manifest.json");
            if (!File.Exists(manifestPath))
                return;

            var payload = JsonSerializer.Serialize(new
            {
                version = newVersion,
                exeSha256 = newExeSha256,
                updatedAtUtc = DateTime.UtcNow.ToString("O")
            }, new JsonSerializerOptions { WriteIndented = true });

            var tmp = manifestPath + ".tmp";
            await File.WriteAllTextAsync(tmp, payload, new UTF8Encoding(false), ct);
            File.Move(tmp, manifestPath, overwrite: true);
        }
        catch { /* non-fatal */ }
    }

    private static void CleanupTempFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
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
        if (Path.IsPathRooted(url) && File.Exists(url) && OperatingSystem.IsMacOS())
        {
            try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); } catch { }
            return;
        }

        UrlSecurityGuard.SafeOpenExternalUrl(url);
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