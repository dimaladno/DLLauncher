using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DLLauncher.Services;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.ViewModels;

public sealed partial class LogsViewModel : ViewModelBase
{
    private readonly LauncherLogger _logger;
    private readonly ISettingsService _settings;

    public ObservableCollection<LogEntry> FilteredEntries { get; } = [];

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _autoScroll = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllFilter))]
    [NotifyPropertyChangedFor(nameof(IsInfoFilter))]
    [NotifyPropertyChangedFor(nameof(IsWarnFilter))]
    [NotifyPropertyChangedFor(nameof(IsErrorFilter))]
    private string _levelFilter = "All";

    [ObservableProperty] private string _compiledText = string.Empty;

    public bool IsAllFilter => LevelFilter == "All";
    public bool IsInfoFilter => LevelFilter == "Info";
    public bool IsWarnFilter => LevelFilter == "Warn";
    public bool IsErrorFilter => LevelFilter == "Error";

    public event EventHandler? LogTextUpdated;

    public LogsViewModel(LauncherLogger logger, ISettingsService settings)
    {
        _logger = logger;
        _settings = settings;

        _logger.EntryAdded += (_, _) => Dispatcher.UIThread.Post(RebuildView);
        RebuildView();
    }

    partial void OnSearchQueryChanged(string value) => RebuildView();

    [RelayCommand]
    private void SetLevelFilter(string level)
    {
        LevelFilter = level;
        RebuildView();
    }

    [RelayCommand]
    private void ClearLogs()
    {
        _logger.ClearMemoryBuffer();
        RebuildView();
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        try
        {
            System.IO.Directory.CreateDirectory(_settings.LogsDirectory);
            Process.Start(new ProcessStartInfo { FileName = _settings.LogsDirectory, UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    public string GetAllFormattedText() => CompiledText;

    private void RebuildView()
    {
        var snapshot = _logger.GetSnapshot();
        var q = SearchQuery?.Trim() ?? string.Empty;

        var matched = snapshot.Where(e =>
        {
            var lvlOk = LevelFilter switch
            {
                "Info" => e.Level == LogLevel.Info,
                "Warn" => e.Level == LogLevel.Warn,
                "Error" => e.Level == LogLevel.Error,
                _ => true
            };

            if (!lvlOk) return false;
            return string.IsNullOrEmpty(q) ||
                   e.Message.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                   e.Category.Contains(q, StringComparison.OrdinalIgnoreCase);
        }).ToList();

        FilteredEntries.Clear();
        foreach (var item in matched)
            FilteredEntries.Add(item);

        CompiledText = matched.Count == 0
            ? "[Логи пусты — здесь появятся события авторизации, загрузок и консоли Minecraft]"
            : string.Join(Environment.NewLine, matched.Select(m => m.FormattedLine));

        LogTextUpdated?.Invoke(this, EventArgs.Empty);
    }
}
