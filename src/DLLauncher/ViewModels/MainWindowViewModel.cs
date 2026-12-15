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

public sealed partial class SidebarProfileItem : ObservableObject
{
    public LaunchProfile Profile { get; }

    [ObservableProperty]
    private bool _isSelected;

    public SidebarProfileItem(LaunchProfile profile, bool isSelected)
    {
        Profile = profile;
        _isSelected = isSelected;
    }

    public string Name => Profile.Name;
    public string MinecraftVersion => Profile.MinecraftVersion;
    public LoaderType PrimaryLoader => Profile.PrimaryLoader;
}

public sealed record QuickSearchItem(
    string Category,
    string Title,
    string Subtitle,
    string ActionKind,
    object? Payload);

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly ISettingsService _settings;
    private readonly IThemeService _themeService;
    private readonly IDownloadService _downloads;
    private readonly IDialogService _dialogs;
    private readonly AccountStateStore _accountStore;
    private readonly UpdateService? _updateService;
    private readonly Action? _openOnboardingWizard;
    private readonly Action? _shutdownApp;
    private UpdateCheckResult? _pendingUpdate;
    private System.Threading.CancellationTokenSource? _updateCts;
    private bool _hasAppliedAppearanceOnce;
    private string? _lastAppliedCustomThemeId;
    private ThemeType _lastAppliedTheme;
    private double _lastAppliedOpacity;
    private bool _lastAppliedBlur;
    private UiDensity _lastAppliedDensity;
    private FontPreset _lastAppliedFont;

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
    [NotifyPropertyChangedFor(nameof(ActiveSectionTitle))]
    private NavSection _activeSection = NavSection.Play;

    public string ActiveSectionTitle => ActiveSection switch
    {
        NavSection.Play => Loc.NavPlay,
        NavSection.Mods => Loc.NavMods,
        NavSection.Skins => Loc.NavSkins,
        NavSection.Accounts => Loc.NavAccounts,
        NavSection.Server => Loc.NavServer,
        NavSection.Logs => Loc.NavLogs,
        NavSection.Settings => Loc.NavSettings,
        _ => "DL Launcher"
    };

    // Quick Command & Search Palette (Ctrl+K)
    [ObservableProperty]
    private bool _isCommandPaletteOpen;

    [ObservableProperty]
    private string _commandPaletteQuery = string.Empty;

    [ObservableProperty]
    private QuickSearchItem? _selectedQuickItem;

    public ObservableCollection<QuickSearchItem> FilteredQuickItems { get; } = [];

    partial void OnCommandPaletteQueryChanged(string value) => RebuildQuickItems();

    public void MoveQuickItemSelection(int delta)
    {
        if (FilteredQuickItems.Count == 0)
        {
            SelectedQuickItem = null;
            return;
        }

        var idx = SelectedQuickItem is null ? -1 : FilteredQuickItems.IndexOf(SelectedQuickItem);
        if (idx < 0)
            idx = delta >= 0 ? 0 : FilteredQuickItems.Count - 1;
        else
            idx = (idx + delta + FilteredQuickItems.Count) % FilteredQuickItems.Count;

        SelectedQuickItem = FilteredQuickItems[idx];
    }

    // Auto-Update Modal & Topbar Pill (GitHub Releases API)
    [ObservableProperty]
    private bool _isUpdateModalOpen;

    [ObservableProperty]
    private bool _hasPendingUpdate;

    [ObservableProperty]
    private string _pendingUpdateBadgeText = string.Empty;

    [ObservableProperty]
    private string _updateVersionHeading = string.Empty;

    [ObservableProperty]
    private string _updateAssetMeta = string.Empty;

    [ObservableProperty]
    private string _updateReleaseNotes = string.Empty;

    [ObservableProperty]
    private bool _isDownloadingUpdate;

    [ObservableProperty]
    private double _updateDownloadPercent;

    [ObservableProperty]
    private string _updateStatusMessage = string.Empty;

    // Appearance state bound to ParticleBackgroundControl
    [ObservableProperty]
    private ThemeType _currentTheme = ThemeType.Midnight;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFontManrope))]
    [NotifyPropertyChangedFor(nameof(IsFontUnbounded))]
    [NotifyPropertyChangedFor(nameof(IsFontRubik))]
    [NotifyPropertyChangedFor(nameof(IsFontInter))]
    private FontPreset _currentFontPreset = FontPreset.Manrope;

    public bool IsFontManrope => CurrentFontPreset == FontPreset.Manrope;
    public bool IsFontUnbounded => CurrentFontPreset == FontPreset.Unbounded;
    public bool IsFontRubik => CurrentFontPreset == FontPreset.Rubik;
    public bool IsFontInter => CurrentFontPreset == FontPreset.Inter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarWidth))]
    [NotifyPropertyChangedFor(nameof(IsSidebarExpanded))]
    private bool _isSidebarCollapsed;

    public bool IsSidebarExpanded => !IsSidebarCollapsed;
    public double SidebarWidth => IsSidebarCollapsed ? 72 : 236;
    public string VersionTag => $"v{UpdateService.CurrentVersionString}";
    public UpdateCheckResult? PendingUpdate => _pendingUpdate;
    public ObservableCollection<SidebarProfileItem> SidebarProfileItems { get; } = [];
    public string ModsCountBadge => PlayVm.InstalledModsCount.ToString();
    public string AccountsCountBadge => Accounts.Count.ToString();
    public string ActiveProfileChipText => $"{PlayVm.SelectedProfile.Name}  ·  {PlayVm.SelectedProfile.MinecraftVersion}  ·  {PlayVm.SelectedProfile.LoaderSummary}";
    public string ClientStatusLabel => PlayVm.IsGameRunning ? "В игре" : (PlayVm.IsLaunching ? "Запуск…" : (IsDownloading ? "Загрузка…" : "Готов к запуску"));
    public bool IsClientBusyOrRunning => PlayVm.IsGameRunning || PlayVm.IsLaunching || IsDownloading;

    public string CurrentThemeShortName => _themeService.CurrentPalette.DisplayNameRu.Split('•')[0].Trim();

    public System.Collections.Generic.IReadOnlyList<FontPreset> FontPresetOptions { get; } =
        [FontPreset.Manrope, FontPreset.Unbounded, FontPreset.Rubik, FontPreset.Inter];

    public bool HasUnreadNotifications => UnreadNotificationsCount > 0;

    partial void OnCurrentThemeChanged(ThemeType value) => OnPropertyChanged(nameof(CurrentThemeShortName));
    partial void OnUnreadNotificationsCountChanged(int value) => OnPropertyChanged(nameof(HasUnreadNotifications));

    [ObservableProperty]
    private string _ramUsageLabel = "ОЗУ 4 / 16 ГБ";

    [ObservableProperty]
    private double _ramUsagePercent = 25;

    public System.Collections.Generic.IReadOnlyList<ThemePalette> AllThemes => _themeService.GetAllAvailablePalettes();
    public ObservableCollection<ThemeCardItem> QuickThemeItems { get; } = [];

    public bool HasNoNotifications => Notifications.Count == 0;

    private void RebuildSidebarProfiles()
    {
        var activeId = PlayVm.SelectedProfile?.Id;
        SidebarProfileItems.Clear();
        foreach (var p in PlayVm.Profiles)
            SidebarProfileItems.Add(new SidebarProfileItem(p, string.Equals(p.Id, activeId, StringComparison.OrdinalIgnoreCase)));
    }

    private void RebuildQuickThemeItems()
    {
        var activeId = _themeService.CurrentThemeId;
        QuickThemeItems.Clear();
        foreach (var pal in _themeService.GetAllAvailablePalettes())
        {
            var selected = pal.EffectiveId.Equals(activeId, StringComparison.OrdinalIgnoreCase);
            QuickThemeItems.Add(new ThemeCardItem(pal, selected));
        }
    }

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
        Func<SettingsViewModel> settingsFactory,
        Action? openOnboardingWizard = null,
        UpdateService? updateService = null,
        Action? shutdownApp = null)
    {
        _settings = settings;
        _themeService = themeService;
        _downloads = downloads;
        _dialogs = dialogs;
        _accountStore = accountStore;
        _openOnboardingWizard = openOnboardingWizard;
        _updateService = updateService;
        _shutdownApp = shutdownApp;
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
        _themeService.ThemeChanged += (_, pal) => Dispatcher.UIThread.Post(() =>
        {
            CurrentTheme = pal.Theme;
            OnPropertyChanged(nameof(CurrentThemeShortName));
            OnPropertyChanged(nameof(AllThemes));
            RebuildQuickThemeItems();
        });
        LocalizationService.Instance.PropertyChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            OnPropertyChanged(nameof(ActiveSectionTitle));
        });
        PlayVm.PropertyChanged += (_, args) => Dispatcher.UIThread.Post(() =>
        {
            if (args.PropertyName is nameof(PlayViewModel.InstalledModsCount))
                OnPropertyChanged(nameof(ModsCountBadge));
            if (args.PropertyName is nameof(PlayViewModel.SelectedProfile) or nameof(PlayViewModel.HeroSpecsLine) or nameof(PlayViewModel.SelectedVersionLabel) or nameof(PlayViewModel.LoaderShortLabel))
            {
                OnPropertyChanged(nameof(ActiveProfileChipText));
                RebuildSidebarProfiles();
            }
            if (args.PropertyName is nameof(PlayViewModel.IsGameRunning) or nameof(PlayViewModel.IsLaunching))
            {
                OnPropertyChanged(nameof(ClientStatusLabel));
                OnPropertyChanged(nameof(IsClientBusyOrRunning));
            }
        });
        Accounts.CollectionChanged += (_, _) => OnPropertyChanged(nameof(AccountsCountBadge));
        Notifications.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNoNotifications));
        RebuildQuickThemeItems();
        RebuildSidebarProfiles();
        PlayVm.Profiles.CollectionChanged += (_, _) => Dispatcher.UIThread.Post(RebuildSidebarProfiles);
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

        // Record startup info quietly in notification history without slapping a toast over the 3D hero
        Notifications.Insert(0, new LauncherNotification
        {
            Title = "DL Launcher готов",
            Message = "Все 7 загрузчиков подключены и готовы к запуску.",
            Severity = WarningSeverity.Info,
            Timestamp = DateTime.Now,
            IsRead = true
        });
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
    private void OpenWebsite() => UpdateService.OpenUrl(UpdateService.WebsiteUrl);

    [RelayCommand]
    private async Task SelectSidebarProfileAsync(object? param)
    {
        var profile = param is SidebarProfileItem item ? item.Profile : param as LaunchProfile;
        if (profile is null) return;
        PlayVm.SelectProfileCommand.Execute(profile);
        RebuildSidebarProfiles();
        if (ActiveSection != NavSection.Play)
            await NavigateAsync("Play");
        OnPropertyChanged(nameof(ActiveProfileChipText));
    }

    [RelayCommand]
    private async Task CreateSidebarProfileAsync()
    {
        await PlayVm.CreateNewProfileCommand.ExecuteAsync(null);
        if (ActiveSection != NavSection.Play)
            await NavigateAsync("Play");
        OnPropertyChanged(nameof(ActiveProfileChipText));
    }

    public async Task OpenModpackInHubAsync(CuratedModpackPreset preset)
    {
        await NavigateAsync("Mods");
        _modsLazy.Value.SwitchTabCommand.Execute("packs");
        await _modsLazy.Value.InstallCuratedModpackCommand.ExecuteAsync(preset);
        await PlayVm.OnNavigatedToAsync();
    }

    [RelayCommand]
    private async Task SelectFontPresetAsync(FontPreset preset)
    {
        if (CurrentFontPreset == preset) return;
        CurrentFontPreset = preset;
        _settings.Config.Appearance.FontPreset = preset;
        _themeService.ApplyFontPreset(preset);
        try
        {
            await _settings.SaveAsync();
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Warn("Theme", $"Не удалось сохранить шрифт: {ex.Message}");
        }
    }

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
    public void ToggleCommandPalette()
    {
        IsCommandPaletteOpen = !IsCommandPaletteOpen;
        if (IsCommandPaletteOpen)
        {
            CommandPaletteQuery = string.Empty;
            RebuildQuickItems();
        }
    }

    [RelayCommand]
    public void CloseCommandPalette() => IsCommandPaletteOpen = false;

    public void PresentAvailableUpdate(UpdateCheckResult update, bool forceOpenModal = false)
    {
        if (!update.IsUpdateAvailable) return;

        void Apply()
        {
            _pendingUpdate = update;
            HasPendingUpdate = true;
            if (_settingsLazy.IsValueCreated) _settingsLazy.Value.SyncPendingUpdate(update);
            PendingUpdateBadgeText = $"↑ v{update.LatestVersion}";
            UpdateVersionHeading = $"v{update.CurrentVersion}  →  v{update.LatestVersion}";
            var sizeStr = update.AssetSizeBytes > 0
                ? $"  ·  {update.AssetSizeBytes / (1024.0 * 1024.0):F1} МБ"
                : string.Empty;
            UpdateAssetMeta = string.IsNullOrWhiteSpace(update.AssetFileName)
                ? "GitHub Releases"
                : $"{update.AssetFileName}{sizeStr}";
            UpdateReleaseNotes = string.IsNullOrWhiteSpace(update.ReleaseNotes)
                ? "Исправления, улучшения дизайна и новые функции DL Launcher."
                : update.ReleaseNotes;
            UpdateStatusMessage = string.Empty;
            UpdateDownloadPercent = 0;

            var skipped = _settings.Config.Launcher.SkippedUpdateVersion;
            if (forceOpenModal || !string.Equals(skipped, update.LatestVersion, StringComparison.OrdinalIgnoreCase))
            {
                IsUpdateModalOpen = true;
            }
        }

        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }

    [RelayCommand]
    public void OpenUpdateModal()
    {
        if (_pendingUpdate is not null)
            IsUpdateModalOpen = true;
    }

    [RelayCommand]
    public void DismissUpdateModal()
    {
        if (IsDownloadingUpdate)
        {
            _updateCts?.Cancel();
            IsDownloadingUpdate = false;
        }
        IsUpdateModalOpen = false;
    }

    [RelayCommand]
    private async Task SkipThisUpdateAsync()
    {
        if (_pendingUpdate is not null)
        {
            _settings.Config.Launcher.SkippedUpdateVersion = _pendingUpdate.LatestVersion;
            try { await _settings.SaveAsync(); } catch { /* ignore */ }
        }
        IsUpdateModalOpen = false;
    }

    [RelayCommand]
    private void OpenUpdateGitHub()
        => UpdateService.OpenUrl(_pendingUpdate?.ReleaseUrl ?? UpdateService.ReleasesPageUrl);

    [RelayCommand]
    private async Task InstallPendingUpdateAsync()
    {
        if (_pendingUpdate is null || _updateService is null || IsDownloadingUpdate) return;

        IsDownloadingUpdate = true;
        UpdateDownloadPercent = 0;
        UpdateStatusMessage = $"Скачивание {_pendingUpdate.AssetFileName ?? "обновления"}…";
        _updateCts?.Dispose();
        _updateCts = new System.Threading.CancellationTokenSource();

        try
        {
            var progress = new Progress<double>(pct =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    UpdateDownloadPercent = pct;
                    UpdateStatusMessage = $"Загрузка v{_pendingUpdate.LatestVersion}… {pct:F0}%";
                });
            });

            var (ok, shouldExit, msg) = await _updateService.DownloadAndApplyUpdateAsync(_pendingUpdate, progress, _updateCts.Token);
            UpdateStatusMessage = msg;
            PushNotification(ok ? "Обновление DL Launcher" : "Ошибка обновления", msg, ok ? WarningSeverity.Info : WarningSeverity.Warning);

            if (ok && shouldExit)
            {
                await Task.Delay(700);
                Dispatcher.UIThread.Post(() => _shutdownApp?.Invoke());
            }
        }
        finally
        {
            IsDownloadingUpdate = false;
        }
    }

    public async Task ImportDlPackFromShellArgAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !System.IO.File.Exists(filePath))
            return;

        await NavigateAsync("Mods");
        await _modsLazy.Value.ImportDlPackFromPathAsync(filePath);
        await PlayVm.OnNavigatedToAsync();
        await NavigateAsync("Play");
    }

    [RelayCommand]
    private async Task ExecuteQuickItemAsync(QuickSearchItem? item)
    {
        if (item is null) return;
        IsCommandPaletteOpen = false;

        switch (item.ActionKind)
        {
            case "play":
                await NavigateAsync("Play");
                if (!PlayVm.IsLaunching)
                    await PlayVm.PlayOrStopCommand.ExecuteAsync(null);
                break;
            case "profile" when item.Payload is LaunchProfile profile:
                await NavigateAsync("Play");
                PlayVm.SelectProfileCommand.Execute(profile);
                break;
            case "theme":
                await QuickSelectThemeAsync(item.Payload);
                break;
            case "nav" when item.Payload is string section:
                await NavigateAsync(section);
                break;
            case "folder":
                PlayVm.OpenMinecraftFolderCommand.Execute(null);
                break;
            case "theme-editor":
                await NavigateAsync("Settings");
                _settingsLazy.Value.SelectSettingsTabCommand.Execute("Appearance");
                _settingsLazy.Value.OpenThemeEditorNewCommand.Execute(null);
                break;
            case "onboarding":
                _openOnboardingWizard?.Invoke();
                break;
        }
    }

    private void RebuildQuickItems()
    {
        var q = CommandPaletteQuery?.Trim() ?? string.Empty;
        var all = new System.Collections.Generic.List<QuickSearchItem>
        {
            new("ДЕЙСТВИЕ", "Запустить / Остановить Minecraft", $"{PlayVm.SelectedProfile.Name} · Ctrl+Enter", "play", null),
            new("ДЕЙСТВИЕ", "Открыть Live-редактор тем", "Создать или настроить тему с предпросмотром", "theme-editor", null),
            new("ДЕЙСТВИЕ", "Открыть папку игры", _settings.Config.Game.GameDirectory, "folder", null),
            new("ДЕЙСТВИЕ", "Мастер первоначальной настройки", "Пройти пошаговый Setup заново", "onboarding", null),
            new("РАЗДЕЛ", "Главная (Ctrl+1)", "Запуск игры и 3D-персонаж", "nav", "Play"),
            new("РАЗДЕЛ", "Контент и сборки (Ctrl+2)", "Моды Modrinth/CurseForge, шейдеры, 6 сборок", "nav", "Mods"),
            new("РАЗДЕЛ", "Гардероб скинов (Ctrl+3)", "3D-предпросмотр, импорт по нику и PNG", "nav", "Skins"),
            new("РАЗДЕЛ", "Аккаунты (Ctrl+4)", "Offline, Microsoft, Ely.by, Authlib", "nav", "Accounts"),
            new("РАЗДЕЛ", "Настройки (Ctrl+,)", "Память RAM, Java, 16 тем, кастомные темы", "nav", "Settings"),
            new("РАЗДЕЛ", "Консоль и журнал (Ctrl+6)", "Живые логи запуска игры", "nav", "Logs")
        };

        foreach (var p in _settings.Config.Profiles.OrderByDescending(p => p.LastPlayedUtc))
            all.Add(new("ПРОФИЛЬ", p.Name, $"{p.MinecraftVersion} · {p.LoaderSummary}", "profile", p));

        foreach (var pal in _themeService.GetAllAvailablePalettes())
            all.Add(new(pal.IsBuiltIn ? "ТЕМА" : "МОЯ ТЕМА", pal.DisplayNameRu, pal.IsBuiltIn ? pal.DisplayNameEn : "Пользовательская JSON-тема", "theme", pal));

        FilteredQuickItems.Clear();
        foreach (var item in all)
        {
            if (string.IsNullOrEmpty(q) ||
                item.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.Category.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredQuickItems.Add(item);
                if (FilteredQuickItems.Count >= 14) break;
            }
        }

        SelectedQuickItem = FilteredQuickItems.Count > 0 ? FilteredQuickItems[0] : null;
    }

    public async Task OpenSettingsTabAsync(string tab)
    {
        await NavigateAsync("Settings");
        _settingsLazy.Value.SelectSettingsTabCommand.Execute(tab);
    }

    [RelayCommand]
    private async Task OpenAppearanceSettingsAsync()
    {
        await NavigateAsync("Settings");
        _settingsLazy.Value.SelectSettingsTabCommand.Execute("Appearance");
    }

    [RelayCommand]
    public async Task QuickSelectThemeAsync(object? themeParam)
    {
        if (themeParam is ThemeCardItem card)
            themeParam = card.Palette;

        if (themeParam is ThemePalette pal)
        {
            if (pal.IsBuiltIn)
            {
                _settings.Config.Appearance.CustomThemeId = null;
                _settings.Config.Appearance.Theme = pal.Theme;
            }
            else
            {
                _settings.Config.Appearance.CustomThemeId = pal.EffectiveId;
                _settings.Config.Appearance.Theme = pal.Theme;
            }

            CurrentTheme = pal.Theme;
            _themeService.ApplyThemeById(
                _settings.Config.Appearance.CustomThemeId,
                _settings.Config.Appearance.Theme,
                _settings.Config.Appearance.CardOpacity,
                _settings.Config.Appearance.BlurEnabled,
                _settings.Config.Appearance.Density,
                out _);
            OnPropertyChanged(nameof(CurrentThemeShortName));
        }
        else
        {
            ThemeType theme;
            if (themeParam is ThemeType direct)
                theme = direct;
            else if (themeParam is string s && Enum.TryParse<ThemeType>(s, true, out var parsed))
                theme = parsed;
            else
                return;

            _settings.Config.Appearance.CustomThemeId = null;
            _settings.Config.Appearance.Theme = theme;
            CurrentTheme = theme;
            _themeService.ApplyTheme(
                theme,
                _settings.Config.Appearance.CardOpacity,
                _settings.Config.Appearance.BlurEnabled,
                _settings.Config.Appearance.Density);
        }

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
        var appearanceChanged = !_hasAppliedAppearanceOnce
            || !string.Equals(_lastAppliedCustomThemeId, cfg.Appearance.CustomThemeId, StringComparison.OrdinalIgnoreCase)
            || _lastAppliedTheme != cfg.Appearance.Theme
            || Math.Abs(_lastAppliedOpacity - cfg.Appearance.CardOpacity) > 0.001
            || _lastAppliedBlur != cfg.Appearance.BlurEnabled
            || _lastAppliedDensity != cfg.Appearance.Density
            || _lastAppliedFont != cfg.Appearance.FontPreset;

        if (appearanceChanged)
        {
            _themeService.ApplyThemeById(
                cfg.Appearance.CustomThemeId,
                cfg.Appearance.Theme,
                cfg.Appearance.CardOpacity,
                cfg.Appearance.BlurEnabled,
                cfg.Appearance.Density,
                out _);
            if (string.IsNullOrWhiteSpace(cfg.Appearance.CustomThemeId))
                _themeService.ApplyFontPreset(cfg.Appearance.FontPreset);

            _hasAppliedAppearanceOnce = true;
            _lastAppliedCustomThemeId = cfg.Appearance.CustomThemeId;
            _lastAppliedTheme = cfg.Appearance.Theme;
            _lastAppliedOpacity = cfg.Appearance.CardOpacity;
            _lastAppliedBlur = cfg.Appearance.BlurEnabled;
            _lastAppliedDensity = cfg.Appearance.Density;
            _lastAppliedFont = cfg.Appearance.FontPreset;

            OnPropertyChanged(nameof(CurrentThemeShortName));
            OnPropertyChanged(nameof(AllThemes));
            RebuildQuickThemeItems();
        }
        RebuildSidebarProfiles();

        Accounts.Clear();
        foreach (var a in cfg.Accounts)
            Accounts.Add(a);

        ActiveAccount = cfg.Accounts.FirstOrDefault(a => a.IsPrimary)
                        ?? cfg.Accounts.FirstOrDefault()
                        ?? AccountProfile.CreateDefault();

        var totalBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var totalGb = Math.Max(4.0, Math.Round(totalBytes / (1024.0 * 1024.0 * 1024.0)));
        var allocGb = cfg.Game.MaxRamMb / 1024.0;
        RamUsageLabel = $"{allocGb:0.#} / {totalGb:0} ГБ";
        RamUsagePercent = Math.Clamp((allocGb / totalGb) * 100.0, 5, 100);

        if (!IsDownloading)
            StatusText = Loc.StatusReady;
    }

    private void UpdateDownloadStatus(DownloadProgressReport report)
    {
        IsDownloading = report.IsActive;
        OnPropertyChanged(nameof(ClientStatusLabel));
        OnPropertyChanged(nameof(IsClientBusyOrRunning));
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
