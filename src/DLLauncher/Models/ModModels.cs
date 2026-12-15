using System;
using System.Collections.Generic;

namespace DLLauncher.Models;

public enum ModSearchSource
{
    Modrinth,
    CurseForge
}

public enum ModContentType
{
    Mod,
    ResourcePack,
    Shader,
    Datapack
}

public sealed class WardrobeSkinItem
{
    public string Name { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public byte[] PngBytes { get; set; } = [];
    public string Model { get; set; } = "classic";
    public bool IsActive { get; set; }
}

public enum WarningSeverity
{
    Info,
    Warning,
    Error
}

public sealed class InstalledMod
{
    public string FileName { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public string ModId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = "Unknown";
    public string Description { get; set; } = string.Empty;
    public ModContentType ContentType { get; set; } = ModContentType.Mod;
    public LoaderType? DetectedLoader { get; set; }
    public bool IsEnabled { get; set; } = true;
    public long FileSizeBytes { get; set; }
    public List<string> RequiredDependencies { get; set; } = [];
    public List<ModDependencyWarning> Warnings { get; set; } = [];

    public bool HasWarnings => Warnings.Count > 0;

    public string ContentTypeBadge => ContentType switch
    {
        ModContentType.ResourcePack => "Текстуры",
        ModContentType.Shader => "Шейдер",
        ModContentType.Datapack => "Датапак",
        _ => "Мод"
    };

    public string LoaderLabel => ContentType == ModContentType.Mod ? (DetectedLoader?.ToString() ?? "Мод") : ContentTypeBadge;
    public string VersionBadge => !string.IsNullOrWhiteSpace(Version) && !string.Equals(Version, "Unknown", StringComparison.OrdinalIgnoreCase) ? (ContentType != ModContentType.Mod || Version.StartsWith("v", StringComparison.OrdinalIgnoreCase) || Version.StartsWith("fmt ", StringComparison.OrdinalIgnoreCase) ? Version : $"v{Version}") : ContentTypeBadge;

    public string FormattedSize => FileSizeBytes switch
    {
        >= 1024 * 1024 => $"{FileSizeBytes / (1024.0 * 1024.0):F2} MB",
        >= 1024 => $"{FileSizeBytes / 1024.0:F1} KB",
        _ => $"{FileSizeBytes} B"
    };
}

public sealed class RemoteModItem
{
    public string ProjectId { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public long Downloads { get; set; }
    public string? IconUrl { get; set; }
    public ModSearchSource Source { get; set; } = ModSearchSource.Modrinth;
    public ModContentType ContentType { get; set; } = ModContentType.Mod;
    public List<string> Categories { get; set; } = [];
    public List<string> GameVersions { get; set; } = [];
    public bool IsInstalled { get; set; }

    public string FormattedDownloads => Downloads switch
    {
        >= 1_000_000 => $"{Downloads / 1_000_000.0:F1}M",
        >= 1_000 => $"{Downloads / 1_000.0:F1}K",
        _ => Downloads.ToString()
    };
}

public sealed class ModDependencyWarning
{
    public string ModName { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public WarningSeverity Severity { get; set; } = WarningSeverity.Warning;
}

public sealed class CuratedModpackPreset
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Tagline { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string CategoryBadge { get; set; } = "FPS";
    public string AccentHex { get; set; } = "#34D399";
    public string MinecraftVersion { get; set; } = "1.21.1";
    public LoaderType Loader { get; set; } = LoaderType.Fabric;
    public int RecommendedRamMb { get; set; } = 4096;
    public string[] ModSlugs { get; set; } = [];
    public string[] ShaderSlugs { get; set; } = [];

    public string MetaBadge => $"{MinecraftVersion} • {Loader}";
    public string ModCountBadge => $"{ModSlugs.Length + ShaderSlugs.Length} мод.";
}
