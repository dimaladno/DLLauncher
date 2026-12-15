using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DLLauncher.Services.Security;

namespace DLLauncher.Services;

public enum LogLevel
{
    Info,
    Warn,
    Error
}

public sealed record LogEntry(
    DateTime Timestamp,
    LogLevel Level,
    string Category,
    string Message)
{
    public string FormattedLine =>
        $"[{Timestamp:HH:mm:ss}] [{Level.ToString().ToUpperInvariant()}] [{Category}] {Message}";
}

/// <summary>
/// Thread-safe structured file logger with automatic 2 MB rotation (up to 5 archives),
/// old game-*.log cleanup (retains latest 10), and a 1000-entry live memory ring buffer for LogsView.
/// </summary>
public sealed class LauncherLogger
{
    private const long MaxLogBytes = 2 * 1024 * 1024;
    private const int MaxArchives = 5;
    private const int MaxMemoryEntries = 1000;

    private readonly string _logsDirectory;
    private readonly string _logFilePath;
    private readonly object _sync = new();
    private readonly LinkedList<LogEntry> _buffer = new();

    public static LauncherLogger? Current { get; private set; }

    public string LogsDirectory => _logsDirectory;
    public event EventHandler<LogEntry>? EntryAdded;

    public LauncherLogger(string logsDirectory)
    {
        Current = this;
        _logsDirectory = logsDirectory;
        _logFilePath = Path.Combine(logsDirectory, "launcher.log");
        try
        {
            Directory.CreateDirectory(_logsDirectory);
            CleanupOldGameLogs();
        }
        catch { /* non-fatal */ }
    }

    public void Info(string category, string message) => Write(LogLevel.Info, category, message);
    public void Warn(string category, string message) => Write(LogLevel.Warn, category, message);
    public void Error(string category, string message) => Write(LogLevel.Error, category, message);

    public void Write(LogLevel level, string category, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        var safeMessage = SensitiveDataRedactor.Redact(message.TrimEnd());
        var entry = new LogEntry(DateTime.Now, level, category, safeMessage);
        lock (_sync)
        {
            _buffer.AddLast(entry);
            while (_buffer.Count > MaxMemoryEntries)
                _buffer.RemoveFirst();

            try
            {
                Directory.CreateDirectory(_logsDirectory);
                RotateIfNeeded();
                File.AppendAllText(_logFilePath, entry.FormattedLine + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Disk write errors must never crash the launcher
            }
        }

        EntryAdded?.Invoke(this, entry);
    }

    public IReadOnlyList<LogEntry> GetSnapshot()
    {
        lock (_sync)
        {
            return _buffer.ToList();
        }
    }

    public void ClearMemoryBuffer()
    {
        lock (_sync)
        {
            _buffer.Clear();
        }
    }

    private void RotateIfNeeded()
    {
        if (!File.Exists(_logFilePath)) return;
        var len = new FileInfo(_logFilePath).Length;
        if (len < MaxLogBytes) return;

        var oldest = Path.Combine(_logsDirectory, $"launcher.{MaxArchives}.log");
        if (File.Exists(oldest)) File.Delete(oldest);

        for (var i = MaxArchives - 1; i >= 1; i--)
        {
            var src = Path.Combine(_logsDirectory, $"launcher.{i}.log");
            var dst = Path.Combine(_logsDirectory, $"launcher.{i + 1}.log");
            if (File.Exists(src))
                File.Move(src, dst, overwrite: true);
        }

        File.Move(_logFilePath, Path.Combine(_logsDirectory, "launcher.1.log"), overwrite: true);
    }

    private void CleanupOldGameLogs()
    {
        var files = new DirectoryInfo(_logsDirectory)
            .GetFiles("game-*.log")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Skip(10);

        foreach (var old in files)
        {
            try { old.Delete(); } catch { /* ignore locked */ }
        }
    }
}
