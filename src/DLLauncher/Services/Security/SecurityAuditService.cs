using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DLLauncher.Models;

namespace DLLauncher.Services.Security;

public sealed class SecurityAuditEntry
{
    [JsonPropertyName("seq")]
    public long Sequence { get; set; }

    [JsonPropertyName("utc")]
    public DateTime TimestampUtc { get; set; }

    [JsonPropertyName("event")]
    public string EventType { get; set; } = string.Empty;

    [JsonPropertyName("severity")]
    public string Severity { get; set; } = "Info";

    [JsonPropertyName("details")]
    public string Details { get; set; } = string.Empty;

    [JsonPropertyName("prevHash")]
    public string PrevHash { get; set; } = string.Empty;

    [JsonPropertyName("entryHash")]
    public string EntryHash { get; set; } = string.Empty;
}

public sealed record SecurityAuditVerificationResult(
    bool IsIntact,
    int TotalEntries,
    string Summary,
    int InvalidLineNumber = 0);

/// <summary>
/// Tamper-evident hash-chained security event logger written to data/logs/security.jsonl.
/// Enforces automatic secret redaction, 2 MB rotation, and 30-day retention.
/// </summary>
public sealed class SecurityAuditService
{
    public const string GenesisHash = "0000000000000000000000000000000000000000000000000000000000000000";
    private const long MaxLogBytes = 2 * 1024 * 1024;
    private const int RetentionDays = 30;
    private const int MaxArchives = 5;

    private readonly string _logsDir;
    private readonly string _logPath;
    private readonly object _sync = new();
    private long _lastSequence;
    private string _lastHash = GenesisHash;

    public static SecurityAuditService? Current { get; private set; }

    public string AuditFilePath => _logPath;

    public SecurityAuditService(string logsDirectory, bool registerAsCurrent = true)
    {
        _logsDir = Path.GetFullPath(logsDirectory);
        _logPath = Path.Combine(_logsDir, "security.jsonl");
        if (registerAsCurrent)
            Current = this;

        try
        {
            Directory.CreateDirectory(_logsDir);
            PruneOldArchives();
            LoadTailState();
        }
        catch
        {
            // Logging init must never crash startup
        }
    }

    public void Record(string eventType, WarningSeverity severity, string details)
    {
        if (string.IsNullOrWhiteSpace(eventType)) return;

        var redacted = SensitiveDataRedactor.Redact(details);
        if (redacted.Length > 1000)
            redacted = redacted[..1000] + "…";

        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(_logsDir);
                RotateIfNeeded();

                var entry = new SecurityAuditEntry
                {
                    Sequence = ++_lastSequence,
                    TimestampUtc = DateTime.UtcNow,
                    EventType = eventType.Trim().ToUpperInvariant(),
                    Severity = severity.ToString(),
                    Details = redacted,
                    PrevHash = _lastHash
                };
                entry.EntryHash = ComputeEntryHash(entry);
                _lastHash = entry.EntryHash;

                var jsonLine = JsonSerializer.Serialize(entry);
                File.AppendAllText(_logPath, jsonLine + Environment.NewLine, new UTF8Encoding(false));
            }
            catch
            {
                // Security audit write failure must not take down core workflows
            }
        }
    }

    public IReadOnlyList<SecurityAuditEntry> GetRecentEntries(int maxCount = 100)
    {
        lock (_sync)
        {
            if (!File.Exists(_logPath))
                return [];

            var list = new List<SecurityAuditEntry>();
            try
            {
                foreach (var line in File.ReadLines(_logPath))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var item = JsonSerializer.Deserialize<SecurityAuditEntry>(line);
                        if (item is not null) list.Add(item);
                    }
                    catch { /* malformed line handled in VerifyChain */ }
                }
            }
            catch
            {
                return [];
            }

            return list.Count <= maxCount ? list : list.Skip(list.Count - maxCount).ToList();
        }
    }

    public SecurityAuditVerificationResult VerifyChain()
    {
        lock (_sync)
        {
            if (!File.Exists(_logPath))
                return new SecurityAuditVerificationResult(true, 0, "Журнал безопасности пока пуст.");

            try
            {
                string expectedPrev = GenesisHash;
                long prevSeq = 0;
                int count = 0;
                int lineNo = 0;

                foreach (var rawLine in File.ReadLines(_logPath))
                {
                    lineNo++;
                    if (string.IsNullOrWhiteSpace(rawLine)) continue;

                    SecurityAuditEntry? entry;
                    try
                    {
                        entry = JsonSerializer.Deserialize<SecurityAuditEntry>(rawLine);
                    }
                    catch
                    {
                        return new SecurityAuditVerificationResult(false, count, $"Повреждена JSON-запись в журнале безопасности (строка {lineNo}).", lineNo);
                    }

                    if (entry is null)
                        return new SecurityAuditVerificationResult(false, count, $"Пустая запись в журнале безопасности (строка {lineNo}).", lineNo);

                    if (count > 0 && entry.Sequence != prevSeq + 1)
                        return new SecurityAuditVerificationResult(false, count, $"Нарушена последовательность записей (строка {lineNo}).", lineNo);

                    if (count > 0 && !string.Equals(entry.PrevHash, expectedPrev, StringComparison.OrdinalIgnoreCase))
                        return new SecurityAuditVerificationResult(false, count, $"Нарушена цепочка хешей (строка {lineNo}).", lineNo);

                    var recomputed = ComputeEntryHash(entry);
                    if (!string.Equals(entry.EntryHash, recomputed, StringComparison.OrdinalIgnoreCase))
                        return new SecurityAuditVerificationResult(false, count, $"Обнаружено изменение записи в security.jsonl (строка {lineNo}).", lineNo);

                    expectedPrev = entry.EntryHash;
                    prevSeq = entry.Sequence;
                    count++;
                }

                return new SecurityAuditVerificationResult(true, count, $"Цепочка журнала безопасности ({count} зап.) целостна.");
            }
            catch (Exception ex)
            {
                return new SecurityAuditVerificationResult(false, 0, $"Ошибка проверки журнала безопасности: {ex.Message}");
            }
        }
    }

    public static string ComputeEntryHash(SecurityAuditEntry e)
    {
        var canonical = $"{e.Sequence}|{e.TimestampUtc:O}|{e.EventType}|{e.Severity}|{e.Details}|{e.PrevHash}";
        return SecurityCryptoService.ComputeSha256Hex(canonical);
    }

    private void LoadTailState()
    {
        if (!File.Exists(_logPath)) return;
        string? lastLine = null;
        foreach (var line in File.ReadLines(_logPath))
        {
            if (!string.IsNullOrWhiteSpace(line))
                lastLine = line;
        }
        if (lastLine is null) return;

        var parsed = JsonSerializer.Deserialize<SecurityAuditEntry>(lastLine);
        if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.EntryHash))
        {
            _lastSequence = parsed.Sequence;
            _lastHash = parsed.EntryHash;
        }
    }

    private void RotateIfNeeded()
    {
        if (!File.Exists(_logPath)) return;
        if (new FileInfo(_logPath).Length < MaxLogBytes) return;

        var oldest = Path.Combine(_logsDir, $"security.{MaxArchives}.jsonl");
        if (File.Exists(oldest)) File.Delete(oldest);

        for (var i = MaxArchives - 1; i >= 1; i--)
        {
            var src = Path.Combine(_logsDir, $"security.{i}.jsonl");
            var dst = Path.Combine(_logsDir, $"security.{i + 1}.jsonl");
            if (File.Exists(src))
                File.Move(src, dst, overwrite: true);
        }

        File.Move(_logPath, Path.Combine(_logsDir, "security.1.jsonl"), overwrite: true);
        _lastHash = GenesisHash;
        _lastSequence = 0;
    }

    private void PruneOldArchives()
    {
        var cutoff = DateTime.UtcNow.AddDays(-RetentionDays);
        foreach (var f in Directory.EnumerateFiles(_logsDir, "security*.jsonl"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(f) < cutoff &&
                    !string.Equals(f, _logPath, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(f);
                }
            }
            catch { }
        }
    }
}