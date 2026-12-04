using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DLLauncher.Models;
using DLLauncher.Services;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.ViewModels;

public enum NavSection
{
    Play,
    Accounts,
    Mods,
    Skins,
    Server,
    Logs,
    Settings
}

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly ISettingsService _settings;
    private readonly IThemeService _themeService;
    private readonly IDownloadService _downloads;
    private readonly IDialogService _dialogs;
    private readonly AccountStateStore _accountStore;

    private readonly Lazy<AccountsViewModel> _accountsLazy;
    private readonly Lazy<ModsViewModel> _modsLazy;
    private readonly Lazy<SkinsViewModel> _skinsLazy;
    private readonly Lazy<ServerViewModel> _serverLazy;
    private readonly Lazy<LogsViewModel> _logsLazy;
    private readonly Lazy<SettingsViewModel> _settingsLazy;

    public PlayViewModel PlayVm { get; }

    [ObservableProperty]
    private ViewModelBase _currentPage;

    [ObservableProperty]
    private bool _isOfflineMode = !NetworkResilience.CheckOnline();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlayActive))]
    [NotifyPropertyChangedFor(nameof(IsAccountsActive))]
    [NotifyPropertyChangedFor(nameof(IsModsActive))]
    [NotifyPropertyChangedFor(nameof(IsSkinsActive))]
    [NotifyPropertyChangedFor(nameof(IsServerActive))]
    [NotifyPropertyChangedFor(nameof(IsLogsActive))]
    [NotifyPropertyChangedFor(nameof(IsSettingsActive))]
    private NavSection _activeSection = NavSection.Play;

    // Appearance state bound to ParticleBackgroundControl
    [ObservableProperty]
    private ThemeType _currentTheme = ThemeType.Midnight;

    [ObservableProperty]
    private FontPreset _currentFontPreset = FontPreset.Manrope;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarWidth))]
    private bool _isSidebarCollapsed;

    public double SidebarWidth => IsSidebarCollapsed ? 72 : 204;

    [ObservableProperty]
    private string _ramUsageLabel = "ОЗУ 4 / 16 ГБ";

    [ObservableProperty]
    private double _ramUsagePercent = 25;

    public System.Collections.Generic.IReadOnlyList<ThemePalette> AllThemes => _themeService.GetAllPalettes();

    [ObservableProperty]
    private byte[]? _activeAccountSkinBytes;

    [ObservableProperty]
    private bool _animationsEnabled = true;

    [ObservableProperty]
    private bool _lowGpuMode;

    [ObservableProperty]
    private int _targetFps = 60;

    // Topbar Account state
    [ObservableProperty]
    private AccountProfile _activeAccount = AccountProfile.CreateDefault();

    public ObservableCollection<AccountProfile> Accounts { get; } = [];

    // Topbar Notifications & Live Floating Toasts
    public ObservableCollection<LauncherNotification> Notifications { get; } = [];
    public ObservableCollection<LauncherNotification> ActiveToasts { get; } = [];

    [ObservableProperty]
    private int _unreadNotificationsCount;

    // Bottom Statusbar Download Progress
    [ObservableProperty]
    private bool _isDownloading;

    [ObservableProperty]
    private string _statusText = "Готов к полёту";

    [ObservableProperty]
    private double _downloadPercent;

    [ObservableProperty]
    private string _downloadSpeedText = string.Empty;

    [ObservableProperty]
    private string _downloadFilesText = string.Empty;

    public bool IsPlayActive => ActiveSection == NavSection.Play;
    public bool IsAccountsActive => ActiveSection == NavSection.Accounts;
    public bool IsModsActive => ActiveSection == NavSection.Mods;
    public bool IsSkinsActive => ActiveSection == NavSection.Skins;
    public bool IsServerActive => ActiveSection == NavSection.Server;
    public bool IsLogsActive => ActiveSection == NavSection.Logs;
    public bool IsSettingsActive => ActiveSection == NavSection.Settings;

    public MainWindowViewModel(
        ISettingsService settings,
        IThemeService themeService,
        IDownloadService downloads,
        IDialogService dialogs,
        AccountStateStore accountStore,
        PlayViewModel playVm,
        Func<AccountsViewModel> accountsFactory,
        Func<ModsViewModel> modsFactory,
        Func<SkinsViewModel> skinsFactory,
        Func<ServerViewModel> serverFactory,
        Func<LogsViewModel> logsFactory,
        Func<SettingsViewModel> settingsFactory)
    {
        _settings = settings;
        _themeService = themeService;
        _downloads = downloads;
        _dialogs = dialogs;
        _accountStore = accountStore;
        PlayVm = playVm;

        _accountsLazy = new Lazy<AccountsViewModel>(accountsFactory);
        _modsLazy = new Lazy<ModsViewModel>(modsFactory);
        _skinsLazy = new Lazy<SkinsViewModel>(skinsFactory);
        _serverLazy = new Lazy<ServerViewModel>(serverFactory);
        _logsLazy = new Lazy<LogsViewModel>(logsFactory);
        _settingsLazy = new Lazy<SettingsViewModel>(settingsFactory);

        _currentPage = playVm;

        SyncFromConfig(_settings.Config);

        _settings.SettingsChanged += (_, cfg) => Dispatcher.UIThread.Post(() => SyncFromConfig(cfg));
        _accountStore.ActiveAccountChanged += (_, item) => Dispatcher.UIThread.Post(() =>
        {
            if (item is not null)
            {
                ActiveAccount = item.Profile;
                if (item.SkinBytes is { Length: > 24 })
                    ActiveAccountSkinBytes = item.SkinBytes;
            }
        });
        _downloads.ProgressChanged += (_, report) => Dispatcher.UIThread.Post(() => UpdateDownloadStatus(report));

        PushNotification(
            "DL Launcher готов",
            "Добро пожаловать в DL Launcher by dimaladno. Все 7 загрузчиков подключены.",
            WarningSeverity.Info);
    }

    public async Task InitializeHomeAsync()
    {
        await Task.WhenAll(_accountStore.InitializeAsync(), PlayVm.OnNavigatedToAsync());
    }

    [RelayCommand]
    private async Task NavigateAsync(string sectionName)
    {
        if (!Enum.TryParse<NavSection>(sectionName, ignoreCase: true, out var target))
            return;

        ActiveSection = target;
        CurrentPage = target switch
        {
            NavSection.Play => PlayVm,
            NavSection.Accounts => _accountsLazy.Value,
            NavSection.Mods => _modsLazy.Value,
            NavSection.Skins => _skinsLazy.Value,
            NavSection.Server => _serverLazy.Value,
            NavSection.Logs => _logsLazy.Value,
            NavSection.Settings => _settingsLazy.Value,
            _ => PlayVm
        };

        IsOfflineMode = !NetworkResilience.CheckOnline();

        await CurrentPage.OnNavigatedToAsync();
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarCollapsed = !IsSidebarCollapsed;

    [RelayCommand]
    private async Task CycleFontPresetAsync()
    {
        var next = CurrentFontPreset switch
        {
            FontPreset.Manrope => FontPreset.Unbounded,
            FontPreset.Unbounded => FontPreset.Rubik,
            FontPreset.Rubik => FontPreset.Inter,
            _ => FontPreset.Manrope
        };
        CurrentFontPreset = next;
        _settings.Config.Appearance.FontPreset = next;
        _themeService.ApplyFontPreset(next);
        try
        {
            await _settings.SaveAsync();
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Warn("Theme", $"Не удалось сохранить шрифт: {ex.Message}");
        }
        PushNotification("Шрифт интерфейса", $"Активен шрифт: {next}", WarningSeverity.Info);
    }

    [RelayCommand]
    public async Task QuickSelectThemeAsync(string themeName)
    {
        if (!Enum.TryParse<ThemeType>(themeName, true, out var theme)) return;
        _settings.Config.Appearance.Theme = theme;
        CurrentTheme = theme;
        _themeService.ApplyTheme(
            theme,
            _settings.Config.Appearance.CardOpacity,
            _settings.Config.Appearance.BlurEnabled,
            _settings.Config.Appearance.Density);
        try
        {
            await _settings.SaveAsync();
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Warn("Theme", $"Не удалось сохранить выбранную тему: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task SwitchAccountAsync(AccountProfile? account)
    {
        if (account is null) return;
        await _accountStore.SwitchAccountByProfileIdAsync(account.Id);
    }

    [RelayCommand]
    private async Task OpenAddAccountDialogAsync()
    {
        var added = await _dialogs.ShowAddAccountDialogAsync();
        if (added is not null)
        {
            await _accountStore.RegisterAddedAccountAsync(added);
            SyncFromConfig(_settings.Config);
        }
    }

    [RelayCommand]
    private void DismissToast(LauncherNotification? toast)
    {
        if (toast is null) return;
        ActiveToasts.Remove(toast);
    }

    [RelayCommand]
    private async Task OpenSkinManagerAsync()
    {
        await _dialogs.ShowSkinManagerDialogAsync(ActiveAccount);
        await PlayVm.RefreshActiveSkinAsync();
    }

    [RelayCommand]
    private async Task SignOutToDefaultAsync()
    {
        var defaultAcc = _settings.Config.Accounts.FirstOrDefault(a => a.Username.Equals("DL", StringComparison.OrdinalIgnoreCase));
        if (defaultAcc is null)
        {
            defaultAcc = AccountProfile.CreateDefault();
            _settings.Config.Accounts.Insert(0, defaultAcc);
        }

        await SwitchAccountAsync(defaultAcc);
    }

    [RelayCommand]
    private void MarkNotificationsRead()
    {
        foreach (var n in Notifications)
            n.IsRead = true;
        UnreadNotificationsCount = 0;
    }

    [RelayCommand]
    private void ClearNotifications()
    {
        Notifications.Clear();
        UnreadNotificationsCount = 0;
    }

    public void PushNotification(string title, string message, WarningSeverity severity = WarningSeverity.Info)
    {
        void Add()
        {
            var entry = new LauncherNotification
            {
                Title = title,
                Message = message,
                Severity = severity,
                Timestamp = DateTime.Now,
                IsRead = false
            };

            Notifications.Insert(0, entry);
            while (Notifications.Count > 25)
                Notifications.RemoveAt(Notifications.Count - 1);

            ActiveToasts.Insert(0, entry);
            while (ActiveToasts.Count > 3)
                ActiveToasts.RemoveAt(ActiveToasts.Count - 1);

            UnreadNotificationsCount = Notifications.Count(n => !n.IsRead);

            _ = AutoDismissToastAsync(entry);
        }

        if (Dispatcher.UIThread.CheckAccess()) Add();
        else Dispatcher.UIThread.Post(Add);
    }

    private async Task AutoDismissToastAsync(LauncherNotification entry)
    {
        try
        {
            await Task.Delay(4200);
            Dispatcher.UIThread.Post(() => ActiveToasts.Remove(entry));
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Warn("UI", $"Ошибка закрытия уведомления: {ex.Message}");
        }
    }

    private void SyncFromConfig(LauncherConfig cfg)
    {
        CurrentTheme = cfg.Appearance.Theme;
        CurrentFontPreset = cfg.Appearance.FontPreset;
        AnimationsEnabled = cfg.Appearance.AnimationsEnabled;
        LowGpuMode = cfg.Appearance.LowGpuMode;
        TargetFps = cfg.Appearance.TargetFps;

        LocalizationService.Instance.SetLanguage(cfg.Appearance.Language);
        _themeService.ApplyTheme(
            cfg.Appearance.Theme,
            cfg.Appearance.CardOpacity,
            cfg.Appearance.BlurEnabled,
            cfg.Appearance.Density);
        _themeService.ApplyFontPreset(cfg.Appearance.FontPreset);

        Accounts.Clear();
        foreach (var a in cfg.Accounts)
            Accounts.Add(a);

        ActiveAccount = cfg.Accounts.FirstOrDefault(a => a.IsPrimary)
                        ?? cfg.Accounts.FirstOrDefault()
                        ?? AccountProfile.CreateDefault();

        var totalBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var totalGb = Math.Max(4.0, Math.Round(totalBytes / (1024.0 * 1024.0 * 1024.0)));
        var allocGb = cfg.Game.MaxRamMb / 1024.0;
        RamUsageLabel = $"ОЗУ {allocGb:0.#} / {totalGb:0} ГБ";
        RamUsagePercent = Math.Clamp((allocGb / totalGb) * 100.0, 5, 100);

        if (!IsDownloading)
            StatusText = Loc.StatusReady;
    }

    private void UpdateDownloadStatus(DownloadProgressReport report)
    {
        IsDownloading = report.IsActive;
        if (report.IsActive)
        {
            StatusText = report.StageName;
            DownloadPercent = report.Percentage;
            DownloadSpeedText = report.FormattedSpeed;
            DownloadFilesText = report.TotalFiles > 0 ? $"{report.CompletedFiles} / {report.TotalFiles}" : string.Empty;
        }
        else
        {
            StatusText = Loc.StatusReady;
            DownloadPercent = 0;
            DownloadSpeedText = string.Empty;
            DownloadFilesText = string.Empty;
        }
    }
}
