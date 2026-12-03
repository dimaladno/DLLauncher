using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.ViewModels;

public sealed partial class ServerViewModel : ViewModelBase
{
    private readonly ISettingsService _settings;
    private readonly IServerService _serverService;
    private readonly IVersionService _versions;
    private readonly Action<string, string, WarningSeverity> _notify;

    private bool _loaded;

    public IReadOnlyList<LoaderType> ServerLoaders { get; } =
    [
        LoaderType.Vanilla,
        LoaderType.Fabric,
        LoaderType.Forge,
        LoaderType.NeoForge,
        LoaderType.Quilt
    ];

    public ObservableCollection<string> AvailableMcVersions { get; } = ["1.21.4", "1.21.1", "1.20.4", "1.20.1", "1.19.4", "1.16.5", "1.12.2"];
    public ObservableCollection<LocalServerConfig> SavedServers { get; } = [];

    [ObservableProperty]
    private LocalServerConfig? _selectedServer;

    // Create Server form properties
    [ObservableProperty]
    private string _serverName = "DL Cosmic SMP";

    [ObservableProperty]
    private string _selectedMcVersion = "1.21.4";

    [ObservableProperty]
    private LoaderType _selectedLoader = LoaderType.Fabric;

    [ObservableProperty]
    private int _ramMb = 2048;

    [ObservableProperty]
    private int _port = 25565;

    [ObservableProperty]
    private int _maxPlayers = 10;

    [ObservableProperty]
    private string _motd = "DL Launcher Server by dimaladno";

    [ObservableProperty]
    private bool _onlineMode;

    [ObservableProperty]
    private bool _acceptEula = true;

    // Live runtime state
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    [NotifyPropertyChangedFor(nameof(StatusLabel))]
    private ServerStatus _status = ServerStatus.Stopped;

    [ObservableProperty]
    private string _consoleLog = "[DL Server] Нажмите «Создать сервер», чтобы сгенерировать server.properties, eula.txt и скачать ядро.\n";

    [ObservableProperty]
    private string _commandInput = string.Empty;

    public bool CanStart => Status is ServerStatus.Stopped or ServerStatus.Error;
    public bool CanStop => Status is ServerStatus.Running or ServerStatus.Starting;

    public string StatusLabel => Status switch
    {
        ServerStatus.Running => "Онлайн",
        ServerStatus.Starting => "Запуск...",
        ServerStatus.Preparing => "Установка ядра...",
        ServerStatus.Stopping => "Остановка...",
        ServerStatus.Error => "Ошибка",
        _ => "Остановлен"
    };

    public ServerViewModel(
        ISettingsService settings,
        IServerService serverService,
        IVersionService versions,
        Action<string, string, WarningSeverity> notify)
    {
        _settings = settings;
        _serverService = serverService;
        _versions = versions;
        _notify = notify;

        _serverService.StatusChanged += (_, st) => Dispatcher.UIThread.Post(() => Status = st);
        _serverService.LogReceived += (_, line) => Dispatcher.UIThread.Post(() => AppendLog(line));
    }

    public override async Task OnNavigatedToAsync()
    {
        if (_loaded) return;
        _loaded = true;

        SavedServers.Clear();
        foreach (var s in _settings.Config.Servers)
            SavedServers.Add(s);

        SelectedServer = SavedServers.FirstOrDefault();

        try
        {
            var mcList = await _versions.GetVersionsAsync(false);
            var releases = mcList.Where(v => v.Type == VersionType.Release).Select(v => v.Id).Take(30).ToList();
            if (releases.Count > 0)
            {
                AvailableMcVersions.Clear();
                foreach (var r in releases) AvailableMcVersions.Add(r);
                SelectedMcVersion = releases[0];
            }
        }
        catch { /* fallback list already populated */ }
    }

    partial void OnSelectedServerChanged(LocalServerConfig? value)
    {
        if (value is null) return;
        ServerName = value.Name;
        SelectedMcVersion = value.MinecraftVersion;
        SelectedLoader = value.Loader;
        RamMb = value.RamMb;
        Port = value.Port;
        MaxPlayers = value.MaxPlayers;
        Motd = value.Motd;
        OnlineMode = value.OnlineMode;
        AcceptEula = value.AcceptEula;
    }

    [RelayCommand]
    private async Task CreateServerAsync()
    {
        var cfg = new LocalServerConfig
        {
            Name = string.IsNullOrWhiteSpace(ServerName) ? $"DL Server {SelectedMcVersion}" : ServerName.Trim(),
            MinecraftVersion = SelectedMcVersion,
            Loader = SelectedLoader,
            RamMb = RamMb,
            Port = Port,
            MaxPlayers = MaxPlayers,
            Motd = Motd,
            OnlineMode = OnlineMode,
            AcceptEula = AcceptEula
        };

        try
        {
            var created = await _serverService.CreateServerAsync(cfg);
            if (!SavedServers.Any(s => s.Id == created.Id))
                SavedServers.Add(created);
            SelectedServer = created;

            _notify("Сервер создан", $"«{created.Name}» ({created.Loader} {created.MinecraftVersion}) готов к запуску.", WarningSeverity.Info);
        }
        catch (Exception ex)
        {
            _notify("Ошибка сервера", ex.Message, WarningSeverity.Error);
        }
    }

    [RelayCommand]
    private async Task StartServerAsync()
    {
        var cfg = SelectedServer ?? new LocalServerConfig
        {
            Name = ServerName,
            MinecraftVersion = SelectedMcVersion,
            Loader = SelectedLoader,
            RamMb = RamMb,
            Port = Port,
            MaxPlayers = MaxPlayers,
            Motd = Motd,
            OnlineMode = OnlineMode,
            AcceptEula = AcceptEula
        };

        cfg.RamMb = RamMb;
        await _serverService.StartServerAsync(cfg);
    }

    [RelayCommand]
    private async Task StopServerAsync() => await _serverService.StopServerAsync();

    [RelayCommand]
    private async Task RestartServerAsync() => await _serverService.RestartServerAsync();

    [RelayCommand]
    private async Task SendCommandAsync()
    {
        if (string.IsNullOrWhiteSpace(CommandInput)) return;
        var cmd = CommandInput.Trim();
        CommandInput = string.Empty;
        await _serverService.SendCommandAsync(cmd);
    }

    [RelayCommand]
    private void ClearConsole() => ConsoleLog = string.Empty;

    [RelayCommand]
    private void OpenServerFolder()
    {
        var dir = SelectedServer?.DirectoryPath ?? _settings.ServersDirectory;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    private void AppendLog(string line)
    {
        if (ConsoleLog.Length > 24000)
            ConsoleLog = ConsoleLog[^16000..] + "\n" + line;
        else
            ConsoleLog += (ConsoleLog.EndsWith('\n') || ConsoleLog.Length == 0 ? "" : "\n") + line;
    }
}
