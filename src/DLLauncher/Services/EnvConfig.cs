using System;
using System.Collections.Generic;
using System.IO;

namespace DLLauncher.Services;

/// <summary>
/// Lightweight zero-dependency .env + environment variable reader so OAuth Client IDs
/// and API keys never need to be hardcoded into source control.
/// </summary>
public static class EnvConfig
{
    private static readonly Lazy<Dictionary<string, string>> FileVars = new(LoadDotEnv);

    public static string Get(string key, string fallback = "")
    {
        var envVal = Environment.GetEnvironmentVariable(key);
        if (!string.IsNullOrWhiteSpace(envVal))
            return envVal.Trim();

        if (FileVars.Value.TryGetValue(key, out var fileVal) && !string.IsNullOrWhiteSpace(fileVal))
            return fileVal.Trim();

        return fallback;
    }

    private static Dictionary<string, string> LoadDotEnv()
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new[]
        {
            Path.Combine(Directory.GetCurrentDirectory(), ".env"),
            Path.Combine(AppContext.BaseDirectory, ".env")
        };

        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                foreach (var rawLine in File.ReadAllLines(path))
                {
                    var line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
                        continue;

                    var eq = line.IndexOf('=');
                    if (eq <= 0) continue;

                    var k = line[..eq].Trim();
                    var v = line[(eq + 1)..].Trim().Trim('"', '\'');
                    if (!string.IsNullOrEmpty(k) && !string.IsNullOrEmpty(v))
                        dict[k] = v;
                }
            }
            catch
            {
                // Non-fatal if .env is unreadable
            }
        }

        return dict;
    }
}
