using System;
using System.Text.RegularExpressions;

namespace DLLauncher.Services.Security;

/// <summary>
/// Redacts tokens, passwords, authorization codes, and API keys before text reaches
/// log files, crash reports, security audit trails, or UI error banners.
/// </summary>
public static partial class SensitiveDataRedactor
{
    [GeneratedRegex(@"(?i)(Bearer\s+)[A-Za-z0-9\-._~+/]+=*")]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"(?i)(XBL3\.0\s+x=[^;\s""']+;)[A-Za-z0-9\-._~+/=]+")]
    private static partial Regex XblTokenRegex();

    [GeneratedRegex(@"(?i)([""']?(?:access_token|accessToken|refresh_token|refreshToken|client_secret|clientSecret|password|CurseForgeApiKey|x-api-key|api_key|apiKey|identityToken|RpsTicket)[""']?\s*[:=]\s*)(?:""([^""]*)""|'([^']*)'|([^\s,&}]+))")]
    private static partial Regex KeyValueSecretRegex();

    [GeneratedRegex(@"(?i)([?&](?:code|access_token|refresh_token|client_secret)=)([^&\s""']+)")]
    private static partial Regex QuerySecretRegex();

    [GeneratedRegex(@"(?i)(--accessToken(?:=|\s+))([^\s""']+)")]
    private static partial Regex CliAccessTokenRegex();

    [GeneratedRegex(@"\b(?:ghp_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,})\b")]
    private static partial Regex TokenPatternRegex();

    public static string Redact(string? input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var s = input;
        s = BearerRegex().Replace(s, "$1[REDACTED]");
        s = XblTokenRegex().Replace(s, "$1[REDACTED]");
        s = QuerySecretRegex().Replace(s, "$1[REDACTED]");
        s = CliAccessTokenRegex().Replace(s, "$1[REDACTED]");
        s = KeyValueSecretRegex().Replace(s, m =>
        {
            var prefix = m.Groups[1].Value;
            if (m.Groups[2].Success) return $"{prefix}\"[REDACTED]\"";
            if (m.Groups[3].Success) return $"{prefix}'[REDACTED]'";
            return $"{prefix}[REDACTED]";
        });
        s = TokenPatternRegex().Replace(s, "[REDACTED_TOKEN]");
        return s;
    }
}