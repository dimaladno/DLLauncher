using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;
using DLLauncher.Services.Security;

namespace DLLauncher.Services;

/// <summary>
/// Zero-config Yggdrasil + CustomSkinLoader + REST skin server embedded directly inside DLLauncher.exe.
/// Automatically binds to a free loopback port (127.0.0.1) on startup so skins work out of the box
/// in both Vanilla (via authlib-injector) and Modded (via CustomSkinLoader) without any external server setup.
/// </summary>
public sealed class EmbeddedSkinServerService : IDisposable
{
    private readonly ISettingsService _settings;
    private readonly string _texturesDir;
    private readonly RSA _rsa;
    private readonly string _publicKeyPem;
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;

    public string BaseUrl { get; private set; } = string.Empty;
    public bool IsRunning => _listener is { IsListening: true };

    public EmbeddedSkinServerService(ISettingsService settings)
    {
        _settings = settings;
        _texturesDir = Path.Combine(settings.CacheDirectory, "skins");
        Directory.CreateDirectory(_texturesDir);

        var legacyKeyPath = Path.Combine(settings.AppDataRoot, "yggdrasil-key.pem");
        _rsa = RSA.Create(2048);
        try
        {
            const string vaultKeyName = "skinserver:rsa-pkcs8";
            var storedB64 = Task.Run(() => settings.TokenStore.GetSecretAsync(vaultKeyName)).GetAwaiter().GetResult();
            if (!string.IsNullOrWhiteSpace(storedB64))
            {
                _rsa.ImportPkcs8PrivateKey(Convert.FromBase64String(storedB64), out _);
            }
            else if (File.Exists(legacyKeyPath))
            {
                _rsa.ImportFromPem(File.ReadAllText(legacyKeyPath));
                var pk8B64 = Convert.ToBase64String(_rsa.ExportPkcs8PrivateKey());
                Task.Run(() => settings.TokenStore.SaveSecretAsync(vaultKeyName, pk8B64)).GetAwaiter().GetResult();
                try { File.Delete(legacyKeyPath); } catch { /* ignore */ }
            }
            else
            {
                var pk8B64 = Convert.ToBase64String(_rsa.ExportPkcs8PrivateKey());
                Task.Run(() => settings.TokenStore.SaveSecretAsync(vaultKeyName, pk8B64)).GetAwaiter().GetResult();
            }
        }
        catch { /* keep ephemeral RSA key if vault unavailable */ }

        _publicKeyPem = _rsa.ExportSubjectPublicKeyInfoPem();
    }

    public void Start()
    {
        if (IsRunning) return;

        try
        {
            var port = FindFreeLoopbackPort();
            BaseUrl = $"http://127.0.0.1:{port}";

            _listener = new HttpListener();
            _listener.Prefixes.Add($"{BaseUrl}/");
            _listener.Start();

            _cts = new CancellationTokenSource();
            _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }
        catch
        {
            BaseUrl = string.Empty;
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is { IsListening: true })
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync();
            }
            catch
            {
                break;
            }

            _ = Task.Run(() => HandleRequestAsync(ctx), ct);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var resp = ctx.Response;
        resp.Headers["X-Content-Type-Options"] = "nosniff";
        resp.Headers["Cache-Control"] = "no-store";
        var path = (req.Url?.AbsolutePath ?? "/").TrimEnd('/');
        if (string.IsNullOrEmpty(path)) path = "/";

        try
        {
            // 1. Yggdrasil Root Metadata
            if (path.Equals("/yggdrasil", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(resp, 200, new
                {
                    meta = new
                    {
                        serverName = "DL Embedded Skin Engine",
                        implementationName = "DLLauncher",
                        implementationVersion = "1.0.0"
                    },
                    skinDomains = new[] { "127.0.0.1", "localhost", ".minecraft.net", ".mojang.com", ".ely.by" },
                    signaturePublickey = _publicKeyPem
                });
                return;
            }

            // 2. Yggdrasil Session Profile (signed textures for authlib-injector!)
            if (path.StartsWith("/yggdrasil/sessionserver/session/minecraft/profile/", StringComparison.OrdinalIgnoreCase))
            {
                var uuid = path["/yggdrasil/sessionserver/session/minecraft/profile/".Length..].Replace("-", "");
                var acc = FindAccount(uuid);
                if (acc is null)
                {
                    resp.StatusCode = 204;
                    resp.Close();
                    return;
                }

                var skinPngPath = ResolveLocalPngForAccount(acc);
                if (skinPngPath is null)
                {
                    resp.StatusCode = 204;
                    resp.Close();
                    return;
                }

                var skinUrl = $"{BaseUrl}/textures/{acc.Uuid}.png";
                var skinObj = string.Equals(acc.SkinModel, "slim", StringComparison.OrdinalIgnoreCase)
                    ? (object)new { url = skinUrl, metadata = new { model = "slim" } }
                    : new { url = skinUrl };

                var payloadJson = JsonSerializer.Serialize(new
                {
                    timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    profileId = acc.Uuid.Replace("-", ""),
                    profileName = acc.Username,
                    textures = new { SKIN = skinObj }
                });

                var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(payloadJson));
                var sig = Convert.ToBase64String(
                    _rsa.SignData(Encoding.UTF8.GetBytes(b64), HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1));

                await WriteJsonAsync(resp, 200, new
                {
                    id = acc.Uuid.Replace("-", ""),
                    name = acc.Username,
                    properties = new[] { new { name = "textures", value = b64, signature = sig } }
                });
                return;
            }

            // 3. Yggdrasil Username -> UUID bulk lookup
            if (path.Equals("/yggdrasil/api/profiles/minecraft", StringComparison.OrdinalIgnoreCase) && req.HttpMethod == "POST")
            {
                if (req.ContentLength64 > 64 * 1024)
                {
                    resp.StatusCode = 413;
                    resp.Close();
                    return;
                }
                var bodyJson = await ReadBoundedTextAsync(req.InputStream, 64 * 1024);
                var names = (JsonSerializer.Deserialize<List<string>>(bodyJson) ?? []).Take(32);
                var matches = new List<object>();
                foreach (var n in names)
                {
                    var acc = FindAccount(n);
                    if (acc is not null)
                        matches.Add(new { id = acc.Uuid.Replace("-", ""), name = acc.Username });
                }
                await WriteJsonAsync(resp, 200, matches);
                return;
            }

            // 4. Serve raw PNG texture (/textures/{id}.png)
            if (path.StartsWith("/textures/", StringComparison.OrdinalIgnoreCase))
            {
                var rawKey = Path.GetFileNameWithoutExtension(path["/textures/".Length..]);
                if (!PathSecurityGuard.IsSafeIdentifier(rawKey, 64))
                {
                    resp.StatusCode = 400;
                    resp.Close();
                    return;
                }
                var acc = FindAccount(rawKey);
                var pngPath = acc is not null
                    ? ResolveLocalPngForAccount(acc)
                    : Path.Combine(_texturesDir, $"{rawKey}.png");
                if (pngPath is not null && acc is null && !PathSecurityGuard.IsPathInside(_texturesDir, pngPath))
                {
                    resp.StatusCode = 403;
                    resp.Close();
                    return;
                }

                if (pngPath is not null && File.Exists(pngPath))
                {
                    var bytes = await File.ReadAllBytesAsync(pngPath);
                    resp.StatusCode = 200;
                    resp.ContentType = "image/png";
                    resp.ContentLength64 = bytes.Length;
                    await resp.OutputStream.WriteAsync(bytes);
                    resp.Close();
                    return;
                }

                resp.StatusCode = 404;
                resp.Close();
                return;
            }

            // 5. CustomSkinLoader CustomSkinAPI (/csl/{username}.json)
            if (path.StartsWith("/csl/", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                var name = Uri.UnescapeDataString(path["/csl/".Length..^5]);
                var acc = FindAccount(name);
                if (acc is not null && ResolveLocalPngForAccount(acc) is not null)
                {
                    var url = $"{BaseUrl}/textures/{acc.Uuid}.png";
                    var skins = string.Equals(acc.SkinModel, "slim", StringComparison.OrdinalIgnoreCase)
                        ? new Dictionary<string, string> { ["slim"] = url }
                        : new Dictionary<string, string> { ["default"] = url };

                    await WriteJsonAsync(resp, 200, new { username = acc.Username, skins });
                    return;
                }

                resp.StatusCode = 404;
                resp.Close();
                return;
            }

            // 6. REST GET /api/skins/{id}
            if (path.StartsWith("/api/skins/", StringComparison.OrdinalIgnoreCase) && req.HttpMethod == "GET")
            {
                var id = Uri.UnescapeDataString(path["/api/skins/".Length..]);
                var acc = FindAccount(id);
                if (acc is not null && ResolveLocalPngForAccount(acc) is not null)
                {
                    await WriteJsonAsync(resp, 200, new
                    {
                        skinUrl = $"{BaseUrl}/textures/{acc.Uuid}.png",
                        model = acc.SkinModel,
                        username = acc.Username,
                        uuid = acc.Uuid
                    });
                    return;
                }

                resp.StatusCode = 404;
                resp.Close();
                return;
            }

            await WriteJsonAsync(resp, 200, new { service = "DL Embedded Skin Engine", status = "ok" });
        }
        catch
        {
            try { resp.StatusCode = 500; resp.Close(); } catch { }
        }
    }

    private AccountProfile? FindAccount(string uuidOrName)
    {
        var clean = uuidOrName.Replace("-", "").Trim();
        return _settings.Config.Accounts.FirstOrDefault(a =>
            string.Equals(a.Uuid.Replace("-", ""), clean, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a.Username, uuidOrName.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private string? ResolveLocalPngForAccount(AccountProfile acc)
    {
        if (!string.IsNullOrWhiteSpace(acc.LocalSkinPath) && File.Exists(acc.LocalSkinPath))
            return acc.LocalSkinPath;

        var cached = Path.Combine(_texturesDir, $"{acc.Uuid}.png");
        return File.Exists(cached) ? cached : null;
    }

    private static async Task<string> ReadBoundedTextAsync(Stream stream, int maxBytes)
    {
        using var ms = new MemoryStream();
        var buf = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(buf)) > 0)
        {
            if (ms.Length + read > maxBytes)
                throw new InvalidDataException("Request payload exceeds limit.");
            ms.Write(buf, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static async Task WriteJsonAsync(HttpListenerResponse resp, int status, object payload)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        resp.StatusCode = status;
        resp.ContentType = "application/json; charset=utf-8";
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes);
        resp.Close();
    }

    private static int FindFreeLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        return port;
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _rsa.Dispose();
    }
}
