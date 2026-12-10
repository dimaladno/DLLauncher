using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services;

public sealed class DownloadService : IDownloadService, IDisposable
{
    private readonly ISettingsService _settings;
    private readonly HttpClient _httpClient;

    public event EventHandler<DownloadProgressReport>? ProgressChanged;

    public DownloadService(ISettingsService settings)
    {
        _settings = settings;
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 32
        };

        _httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(5)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"DLLauncher/{UpdateService.CurrentVersionString} (by dimaladno; Avalonia)");
    }

    public string RewriteMirrorUrl(string originalUrl)
    {
        if (_settings.Config.Downloads.Mirror != DownloadMirror.BmclApi || string.IsNullOrWhiteSpace(originalUrl))
            return originalUrl;

        return originalUrl
            .Replace("https://piston-meta.mojang.com", "https://bmclapi2.bangbang93.com", StringComparison.OrdinalIgnoreCase)
            .Replace("https://piston-data.mojang.com", "https://bmclapi2.bangbang93.com", StringComparison.OrdinalIgnoreCase)
            .Replace("https://launchermeta.mojang.com", "https://bmclapi2.bangbang93.com", StringComparison.OrdinalIgnoreCase)
            .Replace("https://launcher.mojang.com", "https://bmclapi2.bangbang93.com", StringComparison.OrdinalIgnoreCase)
            .Replace("https://resources.download.minecraft.net", "https://bmclapi2.bangbang93.com/assets", StringComparison.OrdinalIgnoreCase)
            .Replace("https://libraries.minecraft.net", "https://bmclapi2.bangbang93.com/maven", StringComparison.OrdinalIgnoreCase)
            .Replace("https://maven.minecraftforge.net", "https://bmclapi2.bangbang93.com/maven", StringComparison.OrdinalIgnoreCase)
            .Replace("https://files.minecraftforge.net/maven", "https://bmclapi2.bangbang93.com/maven", StringComparison.OrdinalIgnoreCase)
            .Replace("https://meta.fabricmc.net", "https://bmclapi2.bangbang93.com/fabric-meta", StringComparison.OrdinalIgnoreCase)
            .Replace("https://maven.fabricmc.net", "https://bmclapi2.bangbang93.com/maven", StringComparison.OrdinalIgnoreCase)
            .Replace("https://maven.neoforged.net/releases", "https://bmclapi2.bangbang93.com/maven", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<string> GetStringCachedAsync(string url, string cacheKey, TimeSpan maxAge, CancellationToken ct = default)
    {
        var metaCacheDir = Path.Combine(_settings.CacheDirectory, "meta");
        Directory.CreateDirectory(metaCacheDir);
        var safeKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cacheKey)))[..16];
        var cacheFile = Path.Combine(metaCacheDir, $"{safeKey}.cache");

        if (File.Exists(cacheFile))
        {
            var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile);
            if (age <= maxAge)
                return await File.ReadAllTextAsync(cacheFile, ct);
        }

        try
        {
            var targetUrl = RewriteMirrorUrl(url);
            var content = await NetworkResilience.ExecuteWithRetryAsync(
                token => _httpClient.GetStringAsync(targetUrl, token),
                maxAttempts: 3,
                timeoutSeconds: 15,
                ct: ct);
            await WriteFileAtomicAsync(cacheFile, content, ct);
            return content;
        }
        catch when (File.Exists(cacheFile))
        {
            // Fallback to stale cache if offline or mirror temporarily fails
            return await File.ReadAllTextAsync(cacheFile, ct);
        }
        catch when (_settings.Config.Downloads.Mirror != DownloadMirror.Official)
        {
            // Fallback to official upstream if mirror fails
            var content = await NetworkResilience.ExecuteWithRetryAsync(
                token => _httpClient.GetStringAsync(url, token),
                maxAttempts: 2,
                timeoutSeconds: 15,
                ct: ct);
            await WriteFileAtomicAsync(cacheFile, content, ct);
            return content;
        }
    }

    private static async Task WriteFileAtomicAsync(string destinationPath, string content, CancellationToken ct)
    {
        var tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, content, ct);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* ignore */ }
        }
    }

    public async Task<byte[]> GetBytesAsync(string url, CancellationToken ct = default)
    {
        var targetUrl = RewriteMirrorUrl(url);
        try
        {
            return await _httpClient.GetByteArrayAsync(targetUrl, ct);
        }
        catch when (!string.Equals(targetUrl, url, StringComparison.Ordinal))
        {
            return await _httpClient.GetByteArrayAsync(url, ct);
        }
    }

    public async Task DownloadFileAsync(DownloadItem item, IProgress<DownloadProgressReport>? progress = null, CancellationToken ct = default)
    {
        await DownloadBatchAsync([item], string.IsNullOrWhiteSpace(item.DisplayName) ? "Downloading file" : item.DisplayName, progress, ct);
    }

    public async Task DownloadBatchAsync(
        IReadOnlyList<DownloadItem> items,
        string stageName,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        if (items.Count == 0)
            return;

        var maxParallel = Math.Clamp(_settings.Config.Downloads.MaxConcurrentDownloads, 1, 32);
        using var semaphore = new SemaphoreSlim(maxParallel, maxParallel);

        var totalFiles = items.Count;
        long totalBytes = items.Sum(i => Math.Max(0, i.ExpectedSize));
        var completedFiles = 0;
        long downloadedBytes = 0;
        var sw = Stopwatch.StartNew();
        var lastEmitMs = 0L;

        void EmitProgress(bool active, bool force = false)
        {
            var nowMs = sw.ElapsedMilliseconds;
            if (!force && nowMs - Interlocked.Read(ref lastEmitMs) < 90)
                return;

            Interlocked.Exchange(ref lastEmitMs, nowMs);
            var elapsedSec = Math.Max(0.1, sw.Elapsed.TotalSeconds);
            var dlBytes = Interlocked.Read(ref downloadedBytes);
            var expectedTotal = Interlocked.Read(ref totalBytes);
            var report = new DownloadProgressReport
            {
                IsActive = active,
                StageName = stageName,
                CompletedFiles = Volatile.Read(ref completedFiles),
                TotalFiles = totalFiles,
                DownloadedBytes = dlBytes,
                TotalBytes = Math.Max(expectedTotal, dlBytes),
                BytesPerSecond = dlBytes / elapsedSec
            };

            progress?.Report(report);
            ProgressChanged?.Invoke(this, report);
        }

        EmitProgress(active: true, force: true);

        var tasks = items.Select(async item =>
        {
            await semaphore.WaitAsync(ct);
            try
            {
                await DownloadSingleInternalAsync(
                    item,
                    bytesDelta =>
                    {
                        Interlocked.Add(ref downloadedBytes, bytesDelta);
                        EmitProgress(active: true);
                    },
                    discoveredSize =>
                    {
                        if (item.ExpectedSize <= 0 && discoveredSize > 0)
                            Interlocked.Add(ref totalBytes, discoveredSize);
                    },
                    ct);

                Interlocked.Increment(ref completedFiles);
                EmitProgress(active: true);
            }
            finally
            {
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks);

        EmitProgress(active: false, force: true);
    }

    private async Task DownloadSingleInternalAsync(
        DownloadItem item,
        Action<long> onBytes,
        Action<long> onDiscoveredSize,
        CancellationToken ct)
    {
        var destDir = Path.GetDirectoryName(item.DestinationPath);
        if (!string.IsNullOrWhiteSpace(destDir))
            Directory.CreateDirectory(destDir);

        // 1. Check if destination already exists and matches SHA1
        if (File.Exists(item.DestinationPath))
        {
            if (string.IsNullOrWhiteSpace(item.ExpectedSha1) ||
                await VerifySha1Async(item.DestinationPath, item.ExpectedSha1, ct))
            {
                var existingLen = new FileInfo(item.DestinationPath).Length;
                onBytes(existingLen);
                return;
            }
        }

        // 2. Check SHA1 content-addressed cache in %APPDATA%\DLLauncher\cache\objects
        string? cachePath = null;
        if (!string.IsNullOrWhiteSpace(item.ExpectedSha1) && item.ExpectedSha1.Length >= 4)
        {
            var sha = item.ExpectedSha1.ToLowerInvariant();
            cachePath = Path.Combine(_settings.CacheDirectory, "objects", sha[..2], sha);
            if (File.Exists(cachePath) && await VerifySha1Async(cachePath, sha, ct))
            {
                File.Copy(cachePath, item.DestinationPath, overwrite: true);
                onBytes(new FileInfo(item.DestinationPath).Length);
                return;
            }
        }

        // 3. Download with retry and fallback to official URL
        var urlsToTry = new List<string> { RewriteMirrorUrl(item.Url) };
        if (!string.Equals(urlsToTry[0], item.Url, StringComparison.Ordinal))
            urlsToTry.Add(item.Url);

        Exception? lastException = null;
        var tempPath = item.DestinationPath + ".part";

        foreach (var targetUrl in urlsToTry)
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    reqCts.CancelAfter(TimeSpan.FromSeconds(45));
                    using var response = await _httpClient.GetAsync(targetUrl, HttpCompletionOption.ResponseHeadersRead, reqCts.Token);
                    response.EnsureSuccessStatusCode();

                    if (response.Content.Headers.ContentLength is { } contentLen && contentLen > 0)
                        onDiscoveredSize(contentLen);

                    await using (var remoteStream = await response.Content.ReadAsStreamAsync(reqCts.Token))
                    await using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    {
                        var buffer = new byte[65536];
                        int read;
                        while ((read = await remoteStream.ReadAsync(buffer, reqCts.Token)) > 0)
                        {
                            await fileStream.WriteAsync(buffer.AsMemory(0, read), reqCts.Token);
                            onBytes(read);
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(item.ExpectedSha1) &&
                        !await VerifySha1Async(tempPath, item.ExpectedSha1, ct))
                    {
                        throw new InvalidDataException($"SHA1 mismatch for {item.DisplayName}");
                    }

                    File.Move(tempPath, item.DestinationPath, overwrite: true);

                    if (cachePath is not null)
                    {
                        var cacheDir = Path.GetDirectoryName(cachePath)!;
                        Directory.CreateDirectory(cacheDir);
                        try
                        {
                            File.Copy(item.DestinationPath, cachePath, overwrite: true);
                        }
                        catch
                        {
                            // Cache write collision is harmless
                        }
                    }

                    return;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    lastException = ex;
                    TryDelete(tempPath);
                    if (attempt < 2)
                        await Task.Delay(attempt == 0 ? 400 : 1000, ct);
                }
            }
        }

        throw new IOException($"Failed to download {item.DisplayName} from {item.Url}", lastException);
    }

    public async Task<bool> VerifySha1Async(string filePath, string? expectedSha1, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(expectedSha1))
            return File.Exists(filePath);

        if (!File.Exists(filePath))
            return false;

        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        var hashBytes = await SHA1.HashDataAsync(stream, ct);
        var actual = Convert.ToHexString(hashBytes);
        return string.Equals(actual, expectedSha1.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public long GetCacheSizeBytes()
    {
        if (!Directory.Exists(_settings.CacheDirectory))
            return 0;

        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(_settings.CacheDirectory, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { /* ignore locked */ }
            }
        }
        catch { /* ignore access issues */ }
        return total;
    }

    public Task ClearCacheAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            if (!Directory.Exists(_settings.CacheDirectory))
                return;

            foreach (var dir in Directory.EnumerateDirectories(_settings.CacheDirectory))
            {
                ct.ThrowIfCancellationRequested();
                try { Directory.Delete(dir, recursive: true); } catch { /* ignore locked */ }
            }

            foreach (var file in Directory.EnumerateFiles(_settings.CacheDirectory))
            {
                ct.ThrowIfCancellationRequested();
                TryDelete(file);
            }
        }, ct);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { /* ignore */ }
    }

    public void Dispose() => _httpClient.Dispose();
}
