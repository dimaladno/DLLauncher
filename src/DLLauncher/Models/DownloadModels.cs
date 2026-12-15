using System;

namespace DLLauncher.Models;

public sealed class DownloadItem
{
    public string Url { get; set; } = string.Empty;
    public string DestinationPath { get; set; } = string.Empty;
    public string? ExpectedSha1 { get; set; }
    public string? ExpectedSha256 { get; set; }
    public long ExpectedSize { get; set; }
    public string DisplayName { get; set; } = string.Empty;
}

public sealed class DownloadProgressReport
{
    public bool IsActive { get; set; }
    public string StageName { get; set; } = string.Empty;
    public int CompletedFiles { get; set; }
    public int TotalFiles { get; set; }
    public long DownloadedBytes { get; set; }
    public long TotalBytes { get; set; }
    public double BytesPerSecond { get; set; }
    public double Percentage => TotalFiles == 1 && TotalBytes > 0
        ? Math.Clamp(DownloadedBytes * 100.0 / TotalBytes, 0, 100)
        : (TotalFiles > 0
            ? Math.Clamp(CompletedFiles * 100.0 / TotalFiles, 0, 100)
            : (TotalBytes > 0 ? Math.Clamp(DownloadedBytes * 100.0 / TotalBytes, 0, 100) : 0));

    public string FormattedSpeed => BytesPerSecond switch
    {
        >= 1024 * 1024 => $"{BytesPerSecond / (1024.0 * 1024.0):F1} MB/s",
        >= 1024 => $"{BytesPerSecond / 1024.0:F0} KB/s",
        _ => $"{BytesPerSecond:F0} B/s"
    };
}

public sealed class JavaInstallation
{
    public string ExecutablePath { get; set; } = string.Empty;
    public string VersionText { get; set; } = string.Empty;
    public int MajorVersion { get; set; }
    public string Vendor { get; set; } = "Java";
    public bool Is64Bit { get; set; } = true;

    public string DisplayLabel => $"Java {MajorVersion} ({VersionText}) — {Vendor}";
}

public sealed class LauncherNotification
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public WarningSeverity Severity { get; set; } = WarningSeverity.Info;
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public bool IsRead { get; set; }

    public string TimeFormatted => Timestamp.ToString("HH:mm");
}
