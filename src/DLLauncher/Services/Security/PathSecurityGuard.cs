using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DLLauncher.Services.Security;

/// <summary>
/// Prevents path traversal, Zip Slip, zip bombs, NTFS symlink/junction escape,
/// and dangerous executable drops when handling modpacks, mods, skins, and game files.
/// </summary>
public static partial class PathSecurityGuard
{
    private static readonly HashSet<string> DangerousExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe",
        ".js", ".jse", ".wsf", ".wsh", ".scr", ".msi", ".msp", ".com",
        ".pif", ".hta", ".cpl", ".sh", ".bash", ".zsh", ".command", ".app",
        ".lnk", ".url", ".reg", ".inf", ".sys"
    };

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+\- ]{0,95}$")]
    private static partial Regex SafeIdRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_.$\-]+$")]
    private static partial Regex SafeJavaClassRegex();

    [GeneratedRegex(@"[&|<>^%""!\r\n]")]
    private static partial Regex CmdMetaCharsRegex();

    public static bool IsSafeIdentifier(string? value, int maxLength = 96)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength)
            return false;

        if (value.Contains("..", StringComparison.Ordinal) ||
            value.Contains('/') || value.Contains('\\') ||
            value.Contains('\0'))
        {
            return false;
        }

        return SafeIdRegex().IsMatch(value.Trim()) && !ReservedWindowsNames.Contains(value.Trim());
    }

    public static bool IsSafeJavaMainClass(string? mainClass)
        => !string.IsNullOrWhiteSpace(mainClass) &&
           mainClass.Length <= 256 &&
           !mainClass.Contains("..", StringComparison.Ordinal) &&
           SafeJavaClassRegex().IsMatch(mainClass.Trim());

    public static bool IsSafeSingleFileName(string? fileName, params string[] allowedExtensions)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        var trimmed = fileName.Trim();
        if (trimmed != Path.GetFileName(trimmed) ||
            trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Contains('/') || trimmed.Contains('\\') ||
            trimmed.Contains('\0') ||
            trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }

        var stem = Path.GetFileNameWithoutExtension(trimmed);
        if (string.IsNullOrWhiteSpace(stem) || ReservedWindowsNames.Contains(stem))
            return false;

        if (allowedExtensions is { Length: > 0 })
        {
            foreach (var ext in allowedExtensions)
            {
                if (trimmed.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        return true;
    }

    public static bool HasDangerousExecutableExtension(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && DangerousExtensions.Contains(ext);
    }

    public static bool ContainsCmdShellMetacharacters(string? value)
        => !string.IsNullOrEmpty(value) && CmdMetaCharsRegex().IsMatch(value);

    public static bool IsPathInside(string rootDir, string candidatePath)
    {
        if (string.IsNullOrWhiteSpace(rootDir) || string.IsNullOrWhiteSpace(candidatePath))
            return false;

        var normRoot = Path.GetFullPath(rootDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var normCand = Path.GetFullPath(candidatePath);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return normCand.StartsWith(normRoot, comparison);
    }

    public static bool ContainsReparsePointInTree(string fullPath, string? stopAtRoot = null)
    {
        try
        {
            var current = Path.GetFullPath(fullPath);
            var stop = string.IsNullOrWhiteSpace(stopAtRoot) ? null : Path.GetFullPath(stopAtRoot);

            while (!string.IsNullOrEmpty(current))
            {
                if (File.Exists(current))
                {
                    var attrs = File.GetAttributes(current);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                        return true;
                }
                else if (Directory.Exists(current))
                {
                    var attrs = new DirectoryInfo(current).Attributes;
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                        return true;
                }

                if (stop is not null && string.Equals(current.TrimEnd('\\', '/'), stop.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    break;

                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    break;
                current = parent;
            }
        }
        catch
        {
            return true; // fail closed on filesystem errors
        }

        return false;
    }

    public static bool TryResolveSafeArchiveEntryPath(
        string rootDir,
        string entryFullName,
        string? stripPrefix,
        out string resolvedPath)
    {
        resolvedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(entryFullName) || entryFullName.Contains('\0'))
            return false;

        var normalized = entryFullName.Replace('\\', '/');
        if (!string.IsNullOrEmpty(stripPrefix))
        {
            if (!normalized.StartsWith(stripPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            normalized = normalized[stripPrefix.Length..];
        }

        if (string.IsNullOrWhiteSpace(normalized) || normalized.StartsWith('/'))
            return false;

        // Unix symlink mode bit in external attributes (S_IFLNK = 0120000 << 16 = 0xA0000000)
        var relOsPath = normalized.Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(relOsPath))
            return false;

        var fullRoot = Path.GetFullPath(rootDir);
        var dest = Path.GetFullPath(Path.Combine(fullRoot, relOsPath));
        if (!IsPathInside(fullRoot, dest))
            return false;

        resolvedPath = dest;
        return true;
    }

    public static bool IsUnixSymlinkEntry(ZipArchiveEntry entry)
    {
        // ExternalAttributes stores POSIX file type in top 16 bits when created on Unix
        uint mode = ((uint)entry.ExternalAttributes >> 16) & 0xF000;
        return mode == 0xA000;
    }

    /// <summary>
    /// Extracts ZIP archive entries safely with real-time byte-counting decompression caps
    /// (defeats spoofed ZIP central directory lengths), ZipSlip protection, symlink blocking,
    /// and optional executable extension filtering.
    /// </summary>
    public static async Task<(int ExtractedFiles, int BlockedEntries, long ExtractedBytes)> ExtractArchiveSafelyAsync(
        ZipArchive zip,
        string targetRoot,
        string? stripPrefix = null,
        Func<ZipArchiveEntry, bool>? entryFilter = null,
        long maxTotalBytes = 512L * 1024L * 1024L,
        long maxEntryBytes = 128L * 1024L * 1024L,
        int maxEntries = 8192,
        bool blockExecutables = false,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(targetRoot);
        if (ContainsReparsePointInTree(targetRoot, targetRoot))
            throw new IOException("Target extraction directory contains an unsafe symbolic link or junction.");

        var extractedFiles = 0;
        var blockedEntries = 0;
        long totalBytes = 0;
        var buffer = new byte[65536];

        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(entry.Name))
                continue;

            if (entryFilter is not null && !entryFilter(entry))
                continue;

            if (extractedFiles >= maxEntries)
                throw new InvalidDataException($"Archive exceeds maximum entry limit ({maxEntries}).");

            if (IsUnixSymlinkEntry(entry))
            {
                blockedEntries++;
                SecurityAuditService.Current?.Record("ARCHIVE_SYMLINK_BLOCKED", Models.WarningSeverity.Warning, $"Blocked ZIP symlink entry: {entry.FullName}");
                continue;
            }

            if (!TryResolveSafeArchiveEntryPath(targetRoot, entry.FullName, stripPrefix, out var destPath))
            {
                blockedEntries++;
                SecurityAuditService.Current?.Record("MODPACK_ZIPSLIP_BLOCKED", Models.WarningSeverity.Warning, $"Blocked path traversal archive entry: {entry.FullName}");
                continue;
            }

            if (blockExecutables && HasDangerousExecutableExtension(destPath))
            {
                blockedEntries++;
                SecurityAuditService.Current?.Record("MODPACK_DANGEROUS_FILE_BLOCKED", Models.WarningSeverity.Warning, $"Blocked dangerous executable inside archive: {entry.FullName}");
                continue;
            }

            var parentDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
                if (ContainsReparsePointInTree(parentDir, targetRoot))
                {
                    blockedEntries++;
                    continue;
                }
            }

            long entryBytes = 0;
            var tmpDest = destPath + ".extract.tmp";
            try
            {
                await using (var entryStream = entry.Open())
                await using (var outFs = new FileStream(tmpDest, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                {
                    int read;
                    while ((read = await entryStream.ReadAsync(buffer, ct)) > 0)
                    {
                        entryBytes += read;
                        totalBytes += read;
                        if (entryBytes > maxEntryBytes || totalBytes > maxTotalBytes)
                            throw new InvalidDataException($"Archive exceeds safe decompressed size limit ({maxTotalBytes / (1024 * 1024)} MB).");

                        await outFs.WriteAsync(buffer.AsMemory(0, read), ct);
                    }
                }

                File.Move(tmpDest, destPath, overwrite: true);
                extractedFiles++;
            }
            catch
            {
                try { if (File.Exists(tmpDest)) File.Delete(tmpDest); } catch { }
                throw;
            }
        }

        return (extractedFiles, blockedEntries, totalBytes);
    }
}