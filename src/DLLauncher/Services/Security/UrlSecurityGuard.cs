using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;

namespace DLLauncher.Services.Security;

/// <summary>
/// Enforces TLS 1.2/1.3 transport security, HTTPS-only remote origins (loopback-only exception for HTTP),
/// official release domain allowlisting, and safe OS shell/browser invocation.
/// </summary>
public static class UrlSecurityGuard
{
    public const string OfficialRepoOwner = "dimaladno";
    public const string OfficialRepoName = "DLLauncher";

    public static HttpClient CreateSecureHttpClient(
        TimeSpan timeout,
        int maxConnectionsPerServer = 16,
        long maxResponseContentBufferBytes = 128L * 1024L * 1024L)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = maxConnectionsPerServer,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            SslOptions = new System.Net.Security.SslClientAuthenticationOptions
            {
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.Online
            }
        };

        return new HttpClient(handler)
        {
            Timeout = timeout,
            MaxResponseContentBufferSize = maxResponseContentBufferBytes
        };
    }

    public static bool ValidateHttpsUrl(string? rawUrl, bool allowLoopbackHttp = false)
    {
        if (string.IsNullOrWhiteSpace(rawUrl) || !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
            return false;

        if (!string.IsNullOrEmpty(uri.UserInfo))
            return false;

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return !string.IsNullOrWhiteSpace(uri.Host);

        if (allowLoopbackHttp && string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            return IsLoopbackHost(uri.Host);

        return false;
    }

    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;

        var h = host.Trim();
        return h.Equals("127.0.0.1", StringComparison.Ordinal)
            || h.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || h.Equals("::1", StringComparison.Ordinal)
            || h.Equals("[::1]", StringComparison.Ordinal);
    }

    public static bool IsTrustedReleaseOrigin(string? url)
    {
        if (!ValidateHttpsUrl(url, allowLoopbackHttp: false))
            return false;

        var uri = new Uri(url!);
        var host = uri.Host;
        if (host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            return uri.AbsolutePath.StartsWith($"/{OfficialRepoOwner}/{OfficialRepoName}/", StringComparison.OrdinalIgnoreCase);

        if (host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
            return uri.AbsolutePath.StartsWith($"/repos/{OfficialRepoOwner}/{OfficialRepoName}/", StringComparison.OrdinalIgnoreCase);

        return host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("github-releases.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("codeload.github.com", StringComparison.OrdinalIgnoreCase);
    }

    public static bool SafeOpenExternalUrl(string? url)
    {
        if (!ValidateHttpsUrl(url, allowLoopbackHttp: false))
        {
            SecurityAuditService.Current?.Record(
                "UNSAFE_URL_BLOCKED",
                Models.WarningSeverity.Warning,
                $"Blocked non-HTTPS external open: {SensitiveDataRedactor.Redact(url)}");
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = url!, UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool SafeOpenDirectory(string? dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath))
            return false;

        try
        {
            var full = Path.GetFullPath(dirPath);
            Directory.CreateDirectory(full);
            if (PathSecurityGuard.ContainsReparsePointInTree(full))
                return false;

            Process.Start(new ProcessStartInfo { FileName = full, UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }
}