using System;
using System.Text.Json.Serialization;

namespace DLLauncher.Models;

public enum ServerStatus
{
    Stopped,
    Preparing,
    Starting,
    Running,
    Stopping,
    Error
}

public sealed class LocalServerConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "DL Local Server";
    public string MinecraftVersion { get; set; } = "1.21.4";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LoaderType Loader { get; set; } = LoaderType.Vanilla;

    public string? LoaderVersion { get; set; }
    public int RamMb { get; set; } = 2048;
    public int Port { get; set; } = 25565;
    public string Motd { get; set; } = "DL Launcher Local Server by dimaladno";
    public int MaxPlayers { get; set; } = 10;
    public bool OnlineMode { get; set; } = false;
    public string Difficulty { get; set; } = "normal";
    public string Gamemode { get; set; } = "survival";
    public bool AcceptEula { get; set; } = true;
    public string DirectoryPath { get; set; } = string.Empty;
}
