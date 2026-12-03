using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DLLauncher.Models;
using DLLauncher.Services;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.ViewModels;

public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly ISettingsService _settings;
    private readonly IThemeService _themeService;
    private readonly IDownloadService _downloads;
    private readonly IJavaService _javaService;
    private readonly IAuthService _authService;
    private readonly ISkinService _skinService;
    private readonly IDialogService _dialogs;
    private readonly AccountStateStore _accountStore;
    private readonly UpdateService _updateService;
    private readonly Action<string, string, WarningSeverity> _notify;

    private bool _isBinding;
    private UpdateCheckResult? _pendingUpdate;

    // 1. Game
    public int SystemRamLimitMb { get; } = Math.Max(4096, GameLaunchService.GetSafeSystemRamLimitMb());
    [ObservableProperty] private int _minRamMb = 1024;
    [ObservableProperty] private int _maxRamMb = 4096;
    [ObservableProperty] private bool _autoDetectJava = true;
    [ObservableProperty] private string _javaPath = string.Empty;
    [ObservableProperty] private string _jvmArguments = string.Empty;
    [ObservableProperty] private string _gameDirectory = string.Empty;
    [ObservableProperty] private int _windowWidth = 1280;
    [ObservableProperty] private int _windowHeight = 720;
    [ObservableProperty] private bool _fullscreen;

    public ObservableCollection<JavaInstallation> DetectedJavas { get; } = [];

    // 2. Appearance (12 seasonal & Minecraft biome designs)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSpaceTheme))]
    [NotifyPropertyChangedFor(nameof(IsWinterTheme))]
    [NotifyPropertyChangedFor(nameof(IsAutumnTheme))]
    [NotifyPropertyChangedFor(nameof(IsSpringTheme))]
    [NotifyPropertyChangedFor(nameof(IsSummerTheme))]
    [NotifyPropertyChangedFor(nameof(IsCampfireTheme))]
    [NotifyPropertyChangedFor(nameof(IsEndCityTheme))]
    [NotifyPropertyChangedFor(nameof(IsNetherTheme))]
    [NotifyPropertyChangedFor(nameof(IsDeepDarkTheme))]
    [NotifyPropertyChangedFor(nameof(IsLushCavesTheme))]
    [NotifyPropertyChangedFor(nameof(IsEmeraldTheme))]
    [NotifyPropertyChangedFor(nameof(IsMinimalOledTheme))]
    [NotifyPropertyChangedFor(nameof(IsLightTheme))]
    private ThemeType _selectedTheme = ThemeType.Winter;

    [ObservableProperty] private UiDensity _selectedDensity = UiDensity.Compact;
    [ObservableProperty] private AppLanguage _selectedLanguage = AppLanguage.Ru;
    [ObservableProperty] private FontPreset _selectedFontPreset = FontPreset.Manrope;
    [ObservableProperty] private bool _animationsEnabled = true;
    [ObservableProperty] private bool _lowGpuMode;
    [ObservableProperty] private bool _autoDetectHardware = true;
    [ObservableProperty] private int _targetFps = 60;
    [ObservableProperty] private double _cardOpacity = 0.85;
    [ObservableProperty] private bool _blurEnabled = true;

    public string HardwareProfileSummary { get; } = HardwareProfileService.Detect().SummaryRu;

    public IReadOnlyList<UiDensity> DensityOptions { get; } = [UiDensity.Compact, UiDensity.Comfortable, UiDensity.Spacious];
    public IReadOnlyList<AppLanguage> LanguageOptions { get; } = [AppLanguage.Ru, AppLanguage.En];
    public IReadOnlyList<FontPreset> FontPresetOptions { get; } = [FontPreset.Manrope, FontPreset.Unbounded, FontPreset.Rubik, FontPreset.Inter];
    public IReadOnlyList<int> FpsOptions { get; } = [15, 30, 60];

    public bool IsSpaceTheme => SelectedTheme == ThemeType.Space;
    public bool IsWinterTheme => SelectedTheme == ThemeType.Winter;
    public bool IsAutumnTheme => SelectedTheme == ThemeType.Autumn;
    public bool IsSpringTheme => SelectedTheme == ThemeType.Spring;
    public bool IsSummerTheme => SelectedTheme == ThemeType.Summer;
    public bool IsCampfireTheme => SelectedTheme == ThemeType.Campfire;
    public bool IsEndCityTheme => SelectedTheme == ThemeType.EndCity;
    public bool IsNetherTheme => SelectedTheme == ThemeType.Nether;
    public bool IsDeepDarkTheme => SelectedTheme == ThemeType.DeepDark;
    public bool IsLushCavesTheme => SelectedTheme == ThemeType.LushCaves;
    public bool IsEmeraldTheme => SelectedTheme == ThemeType.Emerald;
    public bool IsMinimalOledTheme => SelectedTheme == ThemeType.MinimalOled;
    public bool IsLightTheme => SelectedTheme == ThemeType.Light;

    // 3. Downloads
    [ObservableProperty] private int _maxConcurrentDownloads = 8;
    [ObservableProperty] private DownloadMirror _selectedMirror = DownloadMirror.Official;
    [ObservableProperty] private string _cacheSizeDisplay = "0 MB";

    public IReadOnlyList<DownloadMirror> MirrorOptions { get; } = [DownloadMirror.Official, DownloadMirror.BmclApi];

    // 4. Accounts & Skins
    public ObservableCollection<AccountProfile> Accounts { get; } = [];
    [ObservableProperty] private byte[]? _primarySkinBytes;
    [ObservableProperty] private string _primarySkinModel = "classic";
    [ObservableProperty] private string _primaryAccountLabel = "DL (Offline)";
    [ObservableProperty] private string _skinServerUrl = "http://localhost:5180";
    [ObservableProperty] private bool _enableSkinInjection = true;

    // 5. Launcher & Auto-Update
    [ObservableProperty] private bool _autoStartWithOs;
    [ObservableProperty] private bool _autoCheckUpdates = true;
    [ObservableProperty] private bool _closeLauncherOnGameStart;
    [ObservableProperty] private bool _minimizeToTray = false;
    [ObservableProperty] private string _curseForgeApiKey = string.Empty;

    [ObservableProperty] private bool _isCheckingUpdates;
    [ObservableProperty] private bool _isUpdateAvailable;
    [ObservableProperty] private bool _isDownloadingUpdate;
    [ObservableProperty] private double _updateDownloadProgress;
    [ObservableProperty] private string _updateStatusText = string.Empty;
    [ObservableProperty] private string _updateReleaseNotes = string.Empty;

    // 6. About
    public string AppVersion => $"DL Launcher v{UpdateService.CurrentVersionString} (.NET 8 / Avalonia 11.2)";
    public string AuthorCredit => "Автор: dimaladno";
    public string ConfigPathDisplay => _settings.ConfigFilePath;
    public string CachePathDisplay => _settings.CacheDirectory;

    public SettingsViewModel(
        ISettingsService settings,
        IThemeService themeService,
        IDownloadService downloads,
        IJavaService javaService,
        IAuthService authService,
        ISkinService skinService,
        IDialogService dialogs,
        AccountStateStore accountStore,
        UpdateService updateService,
        Action<string, string, WarningSeverity> notify)
    {
        _settings = settings;
        _themeService = themeService;
        _downloads = downloads;
        _javaService = javaService;
        _authService = authService;
        _skinService = skinService;
        _dialogs = dialogs;
        _accountStore = accountStore;
        _updateService = updateService;
        _notify = notify;

        LoadFromConfig();
    }

    public override async Task OnNavigatedToAsync()
    {
        LoadFromConfig();
        RefreshCacheSize();
        await Task.WhenAll(DetectJavaAsync(), RefreshPrimarySkinPreviewAsync());
    }

    private void LoadFromConfig()
    {
        _isBinding = true;
        try
        {
            var cfg = _settings.Config;

            MinRamMb = cfg.Game.MinRamMb;
            MaxRamMb = cfg.Game.MaxRamMb;
            AutoDetectJava = cfg.Game.AutoDetectJava;
            JavaPath = cfg.Game.JavaPath;
            JvmArguments = cfg.Game.JvmArguments;
            GameDirectory = cfg.Game.GameDirectory;
            WindowWidth = cfg.Game.WindowWidth;
            WindowHeight = cfg.Game.WindowHeight;
            Fullscreen = cfg.Game.Fullscreen;

            SelectedTheme = cfg.Appearance.Theme;
            SelectedDensity = cfg.Appearance.Density;
            SelectedLanguage = cfg.Appearance.Language;
            SelectedFontPreset = cfg.Appearance.FontPreset;
            AnimationsEnabled = cfg.Appearance.AnimationsEnabled;
            LowGpuMode = cfg.Appearance.LowGpuMode;
            AutoDetectHardware = cfg.Appearance.AutoDetectHardware;
            TargetFps = cfg.Appearance.TargetFps;
            CardOpacity = cfg.Appearance.CardOpacity;
            BlurEnabled = cfg.Appearance.BlurEnabled;

            MaxConcurrentDownloads = cfg.Downloads.MaxConcurrentDownloads;
            SelectedMirror = cfg.Downloads.Mirror;

            AutoStartWithOs = cfg.Launcher.AutoStartWithOs;
            AutoCheckUpdates = cfg.Launcher.AutoCheckUpdates;
            CloseLauncherOnGameStart = cfg.Launcher.CloseLauncherOnGameStart;
            MinimizeToTray = cfg.Launcher.MinimizeToTray;
            CurseForgeApiKey = cfg.Launcher.CurseForgeApiKey;
            SkinServerUrl = cfg.Launcher.SkinServerUrl;
            EnableSkinInjection = cfg.Launcher.EnableSkinInjection;

            Accounts.Clear();
            foreach (var acc in cfg.Accounts)
                Accounts.Add(acc);

            var primary = cfg.Accounts.FirstOrDefault(a => a.IsPrimary) ?? cfg.Accounts.FirstOrDefault();
            if (primary is not null)
                PrimaryAccountLabel = $"{primary.Username} ({primary.TypeDisplayName})";
        }
        finally
        {
            _isBinding = false;
        }
    }

    private async Task PersistAsync()
    {
        if (_isBinding) return;

        var cfg = _settings.Config;
        cfg.Game.MinRamMb = Math.Min(MinRamMb, MaxRamMb);
        cfg.Game.MaxRamMb = Math.Max(MinRamMb, MaxRamMb);
        cfg.Game.AutoDetectJava = AutoDetectJava;
        cfg.Game.JavaPath = JavaPath;
        cfg.Game.JvmArguments = JvmArguments;
        cfg.Game.GameDirectory = GameDirectory;
        cfg.Game.WindowWidth = Math.Clamp(WindowWidth, 640, 7680);
        cfg.Game.WindowHeight = Math.Clamp(WindowHeight, 480, 4320);
        cfg.Game.Fullscreen = Fullscreen;

        cfg.Appearance.Theme = SelectedTheme;
        cfg.Appearance.Density = SelectedDensity;
        cfg.Appearance.Language = SelectedLanguage;
        cfg.Appearance.FontPreset = SelectedFontPreset;
        cfg.Appearance.AnimationsEnabled = AnimationsEnabled;
        cfg.Appearance.LowGpuMode = LowGpuMode;
        cfg.Appearance.AutoDetectHardware = AutoDetectHardware;
        cfg.Appearance.HasAppliedHardwarePreset = true;
        cfg.Appearance.TargetFps = TargetFps;
        cfg.Appearance.CardOpacity = CardOpacity;
        cfg.Appearance.BlurEnabled = BlurEnabled;

        cfg.Downloads.MaxConcurrentDownloads = MaxConcurrentDownloads;
        cfg.Downloads.Mirror = SelectedMirror;

        cfg.Launcher.AutoStartWithOs = AutoStartWithOs;
        cfg.Launcher.AutoCheckUpdates = AutoCheckUpdates;
        cfg.Launcher.CloseLauncherOnGameStart = CloseLauncherOnGameStart;
        cfg.Launcher.MinimizeToTray = MinimizeToTray;
        cfg.Launcher.CurseForgeApiKey = CurseForgeApiKey;
        cfg.Launcher.SkinServerUrl = SkinServerUrl;
        cfg.Launcher.EnableSkinInjection = EnableSkinInjection;

        // Instant visual feedback before async disk write completes
        _themeService.ApplyTheme(SelectedTheme, CardOpacity, BlurEnabled, SelectedDensity);
        _themeService.ApplyFontPreset(SelectedFontPreset);

        await _settings.SaveAsync();
    }

    // Live auto-save on key appearance / game switches
    partial void OnMinRamMbChanged(int value) => _ = PersistAsync();
    partial void OnMaxRamMbChanged(int value) => _ = PersistAsync();
    partial void OnAutoDetectJavaChanged(bool value) => _ = PersistAsync();
    partial void OnJavaPathChanged(string value) => _ = PersistAsync();
    partial void OnJvmArgumentsChanged(string value) => _ = PersistAsync();
    partial void OnGameDirectoryChanged(string value) => _ = PersistAsync();
    partial void OnWindowWidthChanged(int value) => _ = PersistAsync();
    partial void OnWindowHeightChanged(int value) => _ = PersistAsync();
    partial void OnFullscreenChanged(bool value) => _ = PersistAsync();
    partial void OnSelectedDensityChanged(UiDensity value) => _ = PersistAsync();
    partial void OnSelectedLanguageChanged(AppLanguage value) => _ = PersistAsync();
    partial void OnSelectedFontPresetChanged(FontPreset value) => _ = PersistAsync();
    partial void OnAnimationsEnabledChanged(bool value) => _ = PersistAsync();
    partial void OnLowGpuModeChanged(bool value) => _ = PersistAsync();
    partial void OnAutoDetectHardwareChanged(bool value) => _ = PersistAsync();
    partial void OnTargetFpsChanged(int value) => _ = PersistAsync();
    partial void OnCardOpacityChanged(double value) => _ = PersistAsync();
    partial void OnBlurEnabledChanged(bool value) => _ = PersistAsync();
    partial void OnMaxConcurrentDownloadsChanged(int value) => _ = PersistAsync();
    partial void OnSelectedMirrorChanged(DownloadMirror value) => _ = PersistAsync();
    partial void OnAutoStartWithOsChanged(bool value) => _ = PersistAsync();
    partial void OnAutoCheckUpdatesChanged(bool value) => _ = PersistAsync();
    partial void OnCloseLauncherOnGameStartChanged(bool value) => _ = PersistAsync();
    partial void OnMinimizeToTrayChanged(bool value) => _ = PersistAsync();

    [RelayCommand]
    private async Task ApplyLowEndPresetAsync()
    {
        _isBinding = true;
        LowGpuMode = true;
        AnimationsEnabled = false;
        BlurEnabled = false;
        TargetFps = 15;
        _isBinding = false;
        await PersistAsync();
        _notify("Режим слабого ПК включён", "Отключены частицы, блюр и тяжёлые тени. Минимальная нагрузка на CPU/GPU.", WarningSeverity.Info);
    }

    [RelayCommand]
    private async Task AutoTuneForHardwareAsync()
    {
        var hw = HardwareProfileService.Detect();
        _isBinding = true;
        AutoDetectHardware = true;
        LowGpuMode = hw.RecommendLowEndMode;
        BlurEnabled = !hw.RecommendLowEndMode;
        AnimationsEnabled = !hw.RecommendLowEndMode;
        TargetFps = hw.RecommendedTargetFps;
        _isBinding = false;
        await PersistAsync();
        _notify("Автонастройка под железо", hw.SummaryRu, WarningSeverity.Info);
    }
    partial void OnCurseForgeApiKeyChanged(string value) => _ = PersistAsync();
    partial void OnSkinServerUrlChanged(string value) => _ = PersistAsync();
    partial void OnEnableSkinInjectionChanged(bool value) => _ = PersistAsync();

    [RelayCommand]
    private async Task SelectThemeAsync(string themeName)
    {
        if (!Enum.TryParse<ThemeType>(themeName, true, out var theme)) return;
        SelectedTheme = theme;
        await PersistAsync();
    }

    [RelayCommand]
    private async Task DetectJavaAsync()
    {
        var list = await _javaService.DetectInstallationsAsync();
        DetectedJavas.Clear();
        foreach (var j in list)
            DetectedJavas.Add(j);

        if (string.IsNullOrWhiteSpace(JavaPath) && DetectedJavas.Count > 0)
            JavaPath = DetectedJavas[0].ExecutablePath;
    }

    [RelayCommand]
    private void UseDetectedJava(JavaInstallation? java)
    {
        if (java is null) return;
        JavaPath = java.ExecutablePath;
    }

    [RelayCommand]
    private async Task ClearCacheAsync()
    {
        await _downloads.ClearCacheAsync();
        RefreshCacheSize();
        _notify("Кэш очищен", "Кэш загрузок в %APPDATA%\\DLLauncher\\cache успешно очищен.", WarningSeverity.Info);
    }

    [RelayCommand]
    private async Task OpenAddAccountDialogAsync()
    {
        var added = await _dialogs.ShowAddAccountDialogAsync();
        if (added is not null)
        {
            await _accountStore.RegisterAddedAccountAsync(added);
            LoadFromConfig();
            await RefreshPrimarySkinPreviewAsync();
        }
    }

    [RelayCommand]
    private async Task OpenSkinManagerForAccountAsync(AccountProfile? account)
    {
        var target = account
                     ?? _settings.Config.Accounts.FirstOrDefault(a => a.IsPrimary)
                     ?? _settings.Config.Accounts.FirstOrDefault();
        if (target is null) return;

        await _dialogs.ShowSkinManagerDialogAsync(target);
        await _accountStore.RefreshSkinByProfileAsync(target, forceRefresh: false);
        LoadFromConfig();
        await RefreshPrimarySkinPreviewAsync();
    }

    [RelayCommand]
    private async Task RefreshAccountSessionAsync(AccountProfile? account)
    {
        if (account is null) return;
        var st = _accountStore.Accounts.FirstOrDefault(a => a.Id == account.Id);
        if (st is not null)
        {
            await _accountStore.RefreshSessionAsync(st);
            LoadFromConfig();
            await RefreshPrimarySkinPreviewAsync();
            return;
        }

        var res = await _authService.EnsureValidSessionAsync(account);
        if (res.Success)
        {
            LoadFromConfig();
            await RefreshPrimarySkinPreviewAsync();
            _notify("Сессия активна", $"Токен для {account.Username} действителен.", WarningSeverity.Info);
        }
        else
        {
            _notify("Ошибка сессии", res.ErrorMessage ?? "Не удалось обновить токен.", WarningSeverity.Warning);
        }
    }

    [RelayCommand]
    private async Task SetPrimaryAccountAsync(AccountProfile? account)
    {
        if (account is null) return;
        await _accountStore.SwitchAccountByProfileIdAsync(account.Id);
        LoadFromConfig();
        await RefreshPrimarySkinPreviewAsync();
    }

    [RelayCommand]
    private async Task DeleteAccountAsync(AccountProfile? account)
    {
        if (account is null || _settings.Config.Accounts.Count <= 1) return;
        var st = _accountStore.Accounts.FirstOrDefault(a => a.Id == account.Id);
        if (st is not null)
            await _accountStore.DeleteAccountAsync(st);
        else
            await _authService.RemoveAccountAsync(account.Id);

        LoadFromConfig();
        await RefreshPrimarySkinPreviewAsync();
    }

    private async Task RefreshPrimarySkinPreviewAsync()
    {
        var primary = _settings.Config.Accounts.FirstOrDefault(a => a.IsPrimary)
                      ?? _settings.Config.Accounts.FirstOrDefault();
        if (primary is null) return;

        PrimaryAccountLabel = $"{primary.Username} ({primary.TypeDisplayName})";
        try
        {
            var resolved = await _skinService.ResolveSkinAsync(primary, forceRefresh: false);
            PrimarySkinBytes = resolved.PngBytes;
            PrimarySkinModel = resolved.Model;
        }
        catch
        {
            PrimarySkinBytes = _skinService.GenerateDefaultSkinPng(primary.SkinModel == "slim");
            PrimarySkinModel = primary.SkinModel;
        }
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _settings.LogsDirectory, UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    [RelayCommand]
    private async Task ResetDefaultsAsync()
    {
        await _settings.ResetToDefaultsAsync();
        LoadFromConfig();
        _notify("Сброс настроек", "Все параметры восстановлены до значений по умолчанию.", WarningSeverity.Info);
    }

    [RelayCommand]
    private async Task CheckUpdatesAsync()
    {
        if (IsCheckingUpdates) return;
        IsCheckingUpdates = true;
        IsUpdateAvailable = false;
        UpdateStatusText = "Проверка релизов на GitHub...";

        try
        {
            var res = await _updateService.CheckForUpdatesAsync();
            _pendingUpdate = res;

            if (!string.IsNullOrWhiteSpace(res.ErrorMessage))
            {
                UpdateStatusText = $"Не удалось проверить обновления: {res.ErrorMessage}";
                _notify("Обновления", UpdateStatusText, WarningSeverity.Warning);
                return;
            }

            if (res.IsUpdateAvailable)
            {
                IsUpdateAvailable = true;
                UpdateStatusText = $"Доступна новая версия v{res.LatestVersion} (текущая v{res.CurrentVersion})";
                UpdateReleaseNotes = res.ReleaseNotes;
                _notify("Доступно обновление", $"Вышла версия DL Launcher v{res.LatestVersion}!", WarningSeverity.Info);
            }
            else
            {
                UpdateStatusText = $"У вас актуальная версия DL Launcher v{res.CurrentVersion}.";
                UpdateReleaseNotes = string.Empty;
                _notify("Обновления", UpdateStatusText, WarningSeverity.Info);
            }
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    [RelayCommand]
    private async Task InstallUpdateAsync()
    {
        if (_pendingUpdate is null || !_pendingUpdate.IsUpdateAvailable || IsDownloadingUpdate) return;
        IsDownloadingUpdate = true;
        UpdateDownloadProgress = 0;
        UpdateStatusText = $"Скачивание {_pendingUpdate.AssetFileName ?? "обновления"}...";

        try
        {
            var progress = new Progress<double>(p =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => UpdateDownloadProgress = p);
            });

            var (ok, shouldExit, msg) = await _updateService.DownloadAndApplyUpdateAsync(_pendingUpdate, progress);
            UpdateStatusText = msg;
            _notify("Обновление", msg, ok ? WarningSeverity.Info : WarningSeverity.Warning);

            if (ok && shouldExit)
            {
                await Task.Delay(500);
                if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                    desktop.Shutdown();
            }
        }
        finally
        {
            IsDownloadingUpdate = false;
        }
    }

    [RelayCommand]
    private void OpenReleasePage()
        => UpdateService.OpenUrl(_pendingUpdate?.ReleaseUrl ?? UpdateService.ReleasesPageUrl);

    private void RefreshCacheSize()
    {
        var bytes = _downloads.GetCacheSizeBytes();
        CacheSizeDisplay = bytes switch
        {
            >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):F2} GB",
            >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
            >= 1024L => $"{bytes / 1024.0:F0} KB",
            _ => $"{bytes} B"
        };
    }
}
