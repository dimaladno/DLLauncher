using System;
using DLLauncher.Services.Security;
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

public sealed partial class ThemeCardItem : ObservableObject
{
    public ThemePalette Palette { get; }

    [ObservableProperty]
    private bool _isSelected;

    public ThemeCardItem(ThemePalette palette, bool isSelected)
    {
        Palette = palette;
        _isSelected = isSelected;
    }

    public string ThemeId => Palette.EffectiveId;
    public ThemeType Theme => Palette.Theme;
    public bool IsCustom => !Palette.IsBuiltIn;
    public string AuthorLabel => Palette.Definition?.Author ?? "DL Studio";
    public string ShortTitle => Palette.DisplayNameRu.Split('•')[0].Trim();
    public string Subtitle => Palette.DisplayNameRu.Contains('•')
        ? Palette.DisplayNameRu.Split('•')[1].Trim()
        : (IsCustom ? $"by {AuthorLabel}" : Palette.DisplayNameEn);
}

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
    private readonly Action? _openOnboardingWizard;
    private readonly Action<UpdateCheckResult>? _onUpdateFound;
    private readonly Func<UpdateCheckResult?>? _getPendingUpdate;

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

    // Settings Category Tabs (Modrinth / Linear Segmented Navigation)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTabGame))]
    [NotifyPropertyChangedFor(nameof(IsTabAppearance))]
    [NotifyPropertyChangedFor(nameof(IsTabDownloads))]
    [NotifyPropertyChangedFor(nameof(IsTabLauncher))]
    [NotifyPropertyChangedFor(nameof(IsTabAbout))]
    private string _activeSettingsTab = "Game";

    public bool IsTabGame => ActiveSettingsTab == "Game";
    public bool IsTabAppearance => ActiveSettingsTab == "Appearance";
    public bool IsTabDownloads => ActiveSettingsTab == "Downloads";
    public bool IsTabLauncher => ActiveSettingsTab == "Launcher";
    public bool IsTabAbout => ActiveSettingsTab == "About";

    [RelayCommand]
    private void SelectSettingsTab(string tab)
    {
        if (!string.IsNullOrWhiteSpace(tab))
            ActiveSettingsTab = tab;
    }

    // 2. Appearance (16 Built-In Self-Contained Themes + Unlimited Custom Player Themes + Live Editor)
    [ObservableProperty]
    private ThemeType _selectedTheme = ThemeType.Midnight;

    [ObservableProperty]
    private string? _selectedCustomThemeId;

    public IReadOnlyList<ThemePalette> AllThemes => _themeService.GetAllAvailablePalettes();
    public ObservableCollection<ThemeCardItem> ThemeCards { get; } = [];
    public ObservableCollection<ThemeCardItem> CustomThemeCards { get; } = [];
    public ObservableCollection<CustomThemeLoadIssue> CustomThemeIssues { get; } = [];

    public bool HasCustomThemes => CustomThemeCards.Count > 0;
    public bool HasCustomThemeIssues => CustomThemeIssues.Count > 0;
    public string ThemesDirectoryDisplay => _settings.ThemesDirectory;

    // Live Theme Editor state (real-time preview across the entire launcher)
    [ObservableProperty] private bool _isThemeEditorOpen;
    [ObservableProperty] private string _editorThemeId = string.Empty;
    [ObservableProperty] private string _editorName = "Моя тема";
    [ObservableProperty] private string _editorAuthor = "Player";
    [ObservableProperty] private bool _editorIsLight;
    [ObservableProperty] private string _editorBaseAtmosphere = "Midnight";
    [ObservableProperty] private FontPreset _editorFontPreset = FontPreset.Manrope;
    [ObservableProperty] private string _editorBgTop = "#090D18";
    [ObservableProperty] private string _editorBgBottom = "#131C31";
    [ObservableProperty] private string _editorSurface = "#121A2C";
    [ObservableProperty] private string _editorAccentPrimary = "#6366F1";
    [ObservableProperty] private string _editorAccentSecondary = "#22D3EE";
    [ObservableProperty] private string _editorTextPrimary = "#F8FAFC";
    [ObservableProperty] private string _editorBorder = "#1EFFFFFF";
    [ObservableProperty] private double _editorCardRadius = 16;
    [ObservableProperty] private double _editorControlRadius = 10;
    [ObservableProperty] private double _editorShadowIntensity = 1.0;
    [ObservableProperty] private double _editorAnimationSpeed = 1.0;
    [ObservableProperty] private string _themeFeedbackError = string.Empty;
    [ObservableProperty] private string _themeFeedbackSuccess = string.Empty;

    public IReadOnlyList<string> AtmosphereOptions { get; } =
    [
        "Midnight", "Winter", "Aurora", "Golden", "Forest", "Sakura",
        "Ocean", "CyberNight", "Dracula", "Nord", "Catppuccin", "TokyoNight",
        "Summer", "Autumn", "Christmas", "Light"
    ];

    public Avalonia.Media.IBrush EditorBgTopSwatch => TryMakeSwatch(EditorBgTop, "#090D18");
    public Avalonia.Media.IBrush EditorBgBottomSwatch => TryMakeSwatch(EditorBgBottom, "#131C31");
    public Avalonia.Media.IBrush EditorSurfaceSwatch => TryMakeSwatch(EditorSurface, "#121A2C");
    public Avalonia.Media.IBrush EditorAccentPrimarySwatch => TryMakeSwatch(EditorAccentPrimary, "#6366F1");
    public Avalonia.Media.IBrush EditorAccentSecondarySwatch => TryMakeSwatch(EditorAccentSecondary, "#22D3EE");
    public Avalonia.Media.IBrush EditorTextPrimarySwatch => TryMakeSwatch(EditorTextPrimary, "#F8FAFC");

    private static Avalonia.Media.IBrush TryMakeSwatch(string hex, string fallback) =>
        ThemeValidator.TryParseHexColor(hex, out var col)
            ? new Avalonia.Media.SolidColorBrush(col)
            : new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(fallback));

    partial void OnSelectedThemeChanged(ThemeType value) => UpdateThemeCardSelections();
    partial void OnSelectedCustomThemeIdChanged(string? value) => UpdateThemeCardSelections();

    partial void OnEditorBgTopChanged(string value) { OnPropertyChanged(nameof(EditorBgTopSwatch)); TriggerLiveEditorPreview(); }
    partial void OnEditorBgBottomChanged(string value) { OnPropertyChanged(nameof(EditorBgBottomSwatch)); TriggerLiveEditorPreview(); }
    partial void OnEditorSurfaceChanged(string value) { OnPropertyChanged(nameof(EditorSurfaceSwatch)); TriggerLiveEditorPreview(); }
    partial void OnEditorAccentPrimaryChanged(string value) { OnPropertyChanged(nameof(EditorAccentPrimarySwatch)); TriggerLiveEditorPreview(); }
    partial void OnEditorAccentSecondaryChanged(string value) { OnPropertyChanged(nameof(EditorAccentSecondarySwatch)); TriggerLiveEditorPreview(); }
    partial void OnEditorTextPrimaryChanged(string value) { OnPropertyChanged(nameof(EditorTextPrimarySwatch)); TriggerLiveEditorPreview(); }
    partial void OnEditorBorderChanged(string value) => TriggerLiveEditorPreview();
    partial void OnEditorIsLightChanged(bool value)
    {
        if (!_isBinding)
        {
            if (value && EditorBgTop.StartsWith("#0", StringComparison.OrdinalIgnoreCase))
            {
                EditorBgTop = "#F5F7FC";
                EditorBgBottom = "#E6ECF6";
                EditorSurface = "#FFFFFF";
                EditorTextPrimary = "#0F172A";
                EditorBorder = "#200F172A";
                EditorBaseAtmosphere = "Light";
            }
            else if (!value && EditorBgTop.StartsWith("#F", StringComparison.OrdinalIgnoreCase))
            {
                EditorBgTop = "#090D18";
                EditorBgBottom = "#131C31";
                EditorSurface = "#121A2C";
                EditorTextPrimary = "#F8FAFC";
                EditorBorder = "#1EFFFFFF";
                EditorBaseAtmosphere = "Midnight";
            }
        }
        TriggerLiveEditorPreview();
    }
    partial void OnEditorBaseAtmosphereChanged(string value) => TriggerLiveEditorPreview();
    partial void OnEditorFontPresetChanged(FontPreset value) => TriggerLiveEditorPreview();
    partial void OnEditorCardRadiusChanged(double value) => TriggerLiveEditorPreview();
    partial void OnEditorControlRadiusChanged(double value) => TriggerLiveEditorPreview();
    partial void OnEditorShadowIntensityChanged(double value) => TriggerLiveEditorPreview();
    partial void OnEditorAnimationSpeedChanged(double value) => TriggerLiveEditorPreview();

    private void UpdateThemeCardSelections()
    {
        var activeCustom = SelectedCustomThemeId;
        var norm = ThemeService.NormalizeTheme(SelectedTheme);
        foreach (var card in ThemeCards)
            card.IsSelected = string.IsNullOrWhiteSpace(activeCustom) && card.Theme == norm;
        foreach (var card in CustomThemeCards)
            card.IsSelected = !string.IsNullOrWhiteSpace(activeCustom) &&
                              card.ThemeId.Equals(activeCustom, StringComparison.OrdinalIgnoreCase);
    }

    [ObservableProperty] private UiDensity _selectedDensity = UiDensity.Compact;
    [ObservableProperty] private AppLanguage _selectedLanguage = AppLanguage.Ru;
    [ObservableProperty] private FontPreset _selectedFontPreset = FontPreset.Manrope;
    [ObservableProperty] private bool _animationsEnabled = true;
    [ObservableProperty] private bool _lowGpuMode;
    [ObservableProperty] private bool _autoDetectHardware = true;
    [ObservableProperty] private int _targetFps = 60;
    [ObservableProperty] private double _cardOpacity = 0.96;
    [ObservableProperty] private bool _blurEnabled = true;

    public string HardwareProfileSummary { get; } = HardwareProfileService.Detect().SummaryRu;

    public IReadOnlyList<UiDensity> DensityOptions { get; } = [UiDensity.Compact, UiDensity.Comfortable, UiDensity.Spacious];
    public IReadOnlyList<AppLanguage> LanguageOptions { get; } = [AppLanguage.Ru, AppLanguage.En];
    public IReadOnlyList<FontPreset> FontPresetOptions { get; } = [FontPreset.Manrope, FontPreset.Unbounded, FontPreset.Rubik, FontPreset.Inter];
    public IReadOnlyList<int> FpsOptions { get; } = [15, 30, 60];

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
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateCardSubtitle))]
    private bool _autoCheckUpdates = true;
    [ObservableProperty] private bool _closeLauncherOnGameStart;
    [ObservableProperty] private bool _minimizeToTray = false;
    [ObservableProperty] private string _curseForgeApiKey = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateHeaderButtonText))]
    [NotifyPropertyChangedFor(nameof(ShowUpdateBanner))]
    private bool _isCheckingUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateHeaderButtonText))]
    [NotifyPropertyChangedFor(nameof(VersionPillText))]
    [NotifyPropertyChangedFor(nameof(UpdateCardSubtitle))]
    [NotifyPropertyChangedFor(nameof(ShowUpdateBanner))]
    private bool _isUpdateAvailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUpdateBanner))]
    private bool _isDownloadingUpdate;

    [ObservableProperty] private double _updateDownloadProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUpdateBanner))]
    private string _updateStatusText = string.Empty;

    [ObservableProperty] private string _updateReleaseNotes = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateHeaderButtonText))]
    [NotifyPropertyChangedFor(nameof(VersionPillText))]
    [NotifyPropertyChangedFor(nameof(UpdateCardSubtitle))]
    private string _latestAvailableVersion = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateCardSubtitle))]
    private string _lastCheckedText = string.Empty;

    [ObservableProperty] private bool _isUpdateCheckError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateCardSubtitle))]
    private bool _isUpToDate;

    public string CurrentVersionTag => $"v{UpdateService.CurrentVersionString}";
    public string VersionPillText => IsUpdateAvailable && !string.IsNullOrWhiteSpace(LatestAvailableVersion)
        ? $"↑ v{LatestAvailableVersion}"
        : CurrentVersionTag;
    public string UpdateHeaderButtonText => IsCheckingUpdates
        ? "Проверка…"
        : (IsUpdateAvailable && !string.IsNullOrWhiteSpace(LatestAvailableVersion)
            ? $"Обновить v{LatestAvailableVersion}"
            : "Проверить обновления");
    public string UpdateCardSubtitle => IsUpdateAvailable && !string.IsNullOrWhiteSpace(LatestAvailableVersion)
        ? $"Доступна новая версия v{LatestAvailableVersion} • Установка в 1 клик"
        : (IsUpToDate && !string.IsNullOrWhiteSpace(LastCheckedText)
            ? $"Установлена актуальная версия • {LastCheckedText}"
            : (AutoCheckUpdates
                ? "Автопроверка при запуске и в фоне • GitHub Releases"
                : "Автопроверка отключена • Ручная проверка через GitHub Releases"));
    public bool ShowUpdateBanner => IsCheckingUpdates || IsUpdateAvailable || IsDownloadingUpdate || !string.IsNullOrWhiteSpace(UpdateStatusText);

    // 6. About
    public string AppVersion => $"DL Launcher v{UpdateService.CurrentVersionString}";
    public string RuntimeSummary => ".NET 8 • Avalonia 11.2 • GitHub Releases";
    public string AuthorCredit => "Автор: dimaladno";
    public string WebsiteUrlDisplay => UpdateService.WebsiteUrl;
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
        Action<string, string, WarningSeverity> notify,
        Action? openOnboardingWizard = null,
        Action<UpdateCheckResult>? onUpdateFound = null,
        Func<UpdateCheckResult?>? getPendingUpdate = null)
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
        _openOnboardingWizard = openOnboardingWizard;
        _onUpdateFound = onUpdateFound;
        _getPendingUpdate = getPendingUpdate;

        foreach (var palette in _themeService.GetAllPalettes())
            ThemeCards.Add(new ThemeCardItem(palette, false));

        RefreshCustomThemeCards();
        LoadFromConfig();
    }

    public override async Task OnNavigatedToAsync()
    {
        _themeService.ReloadCustomThemes(_settings.ThemesDirectory);
        RefreshCustomThemeCards();
        LoadFromConfig();
        RefreshCacheSize();
        SyncPendingUpdate(_getPendingUpdate?.Invoke());
        await Task.WhenAll(DetectJavaAsync(), RefreshPrimarySkinPreviewAsync());
    }

    private void RefreshCustomThemeCards()
    {
        CustomThemeCards.Clear();
        foreach (var palette in _themeService.GetCustomPalettes())
            CustomThemeCards.Add(new ThemeCardItem(palette, false));

        CustomThemeIssues.Clear();
        foreach (var issue in _themeService.LoadIssues)
            CustomThemeIssues.Add(issue);

        OnPropertyChanged(nameof(HasCustomThemes));
        OnPropertyChanged(nameof(HasCustomThemeIssues));
        OnPropertyChanged(nameof(AllThemes));
        UpdateThemeCardSelections();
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
            SelectedCustomThemeId = cfg.Appearance.CustomThemeId;
            UpdateThemeCardSelections();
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
        cfg.Appearance.CustomThemeId = SelectedCustomThemeId;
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
        _themeService.ApplyThemeById(SelectedCustomThemeId, SelectedTheme, CardOpacity, BlurEnabled, SelectedDensity, out _);
        if (string.IsNullOrWhiteSpace(SelectedCustomThemeId))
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
    partial void OnLowGpuModeChanged(bool value)
    {
        if (!_isBinding)
        {
            _isBinding = true;
            AnimationsEnabled = !value;
            BlurEnabled = !value;
            TargetFps = value ? 15 : 60;
            _isBinding = false;
        }
        _ = PersistAsync();
    }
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
        BlurEnabled = !hw.RecommendLowEndMode && !hw.SystemReducedMotion;
        AnimationsEnabled = !hw.RecommendLowEndMode && !hw.SystemReducedMotion;
        TargetFps = hw.RecommendedTargetFps;
        _isBinding = false;
        await PersistAsync();
        _notify("Автонастройка под железо", hw.SummaryRu, WarningSeverity.Info);
    }
    partial void OnCurseForgeApiKeyChanged(string value) => _ = PersistAsync();
    partial void OnSkinServerUrlChanged(string value) => _ = PersistAsync();
    partial void OnEnableSkinInjectionChanged(bool value) => _ = PersistAsync();

    [RelayCommand]
    private async Task SelectThemeAsync(object? themeArg)
    {
        ThemeFeedbackError = string.Empty;
        ThemeFeedbackSuccess = string.Empty;

        if (themeArg is ThemeCardItem card)
        {
            if (card.IsCustom)
            {
                SelectedCustomThemeId = card.ThemeId;
                SelectedTheme = card.Theme;
            }
            else
            {
                SelectedCustomThemeId = null;
                SelectedTheme = card.Theme;
            }
            await PersistAsync();
            return;
        }

        if (themeArg is ThemeType directTheme)
        {
            SelectedCustomThemeId = null;
            SelectedTheme = directTheme;
            await PersistAsync();
        }
        else if (themeArg is string themeId)
        {
            var found = _themeService.GetPaletteById(themeId);
            if (found is { IsBuiltIn: false })
            {
                SelectedCustomThemeId = found.EffectiveId;
                SelectedTheme = found.Theme;
                await PersistAsync();
            }
            else if (Enum.TryParse<ThemeType>(themeId, true, out var parsed))
            {
                SelectedCustomThemeId = null;
                SelectedTheme = parsed;
                await PersistAsync();
            }
        }
    }

    [RelayCommand]
    private void OpenThemeEditorNew()
    {
        var baseDef = _themeService.CurrentPalette.Definition?.DeepClone() ?? new ThemeDefinition();
        PopulateEditorFromDefinition(baseDef, isNewCopy: true);
        IsThemeEditorOpen = true;
    }

    [RelayCommand]
    private void EditCustomTheme(ThemeCardItem? card)
    {
        var def = card?.Palette.Definition?.DeepClone()
                  ?? _themeService.CurrentPalette.Definition?.DeepClone()
                  ?? new ThemeDefinition();
        PopulateEditorFromDefinition(def, isNewCopy: card is null || !card.IsCustom);
        IsThemeEditorOpen = true;
    }

    private void PopulateEditorFromDefinition(ThemeDefinition def, bool isNewCopy)
    {
        _isBinding = true;
        try
        {
            ThemeFeedbackError = string.Empty;
            ThemeFeedbackSuccess = string.Empty;

            EditorThemeId = isNewCopy ? string.Empty : def.Id;
            EditorName = isNewCopy ? $"{def.Name.Split('•')[0].Trim()} Custom" : def.Name;
            EditorAuthor = isNewCopy
                ? (_settings.Config.Accounts.FirstOrDefault(a => a.IsPrimary)?.Username ?? "Player")
                : def.Author;
            EditorIsLight = def.IsLight;
            EditorBaseAtmosphere = def.BaseAtmosphere;
            EditorFontPreset = Enum.TryParse<FontPreset>(def.Typography.FontPreset, true, out var fp) ? fp : SelectedFontPreset;
            EditorBgTop = def.Colors.BgTop;
            EditorBgBottom = def.Colors.BgBottom;
            EditorSurface = def.Colors.Surface;
            EditorAccentPrimary = def.Colors.AccentPrimary;
            EditorAccentSecondary = def.Colors.AccentSecondary;
            EditorTextPrimary = def.Colors.TextPrimary ?? (def.IsLight ? "#0F172A" : "#F8FAFC");
            EditorBorder = def.Colors.Border ?? (def.IsLight ? "#200F172A" : "#1AFFFFFF");
            EditorCardRadius = def.Shape.CardRadius;
            EditorControlRadius = def.Shape.ControlRadius;
            EditorShadowIntensity = def.Effects.ShadowIntensity;
            EditorAnimationSpeed = def.Effects.AnimationSpeed;
        }
        finally
        {
            _isBinding = false;
        }

        OnPropertyChanged(nameof(EditorBgTopSwatch));
        OnPropertyChanged(nameof(EditorBgBottomSwatch));
        OnPropertyChanged(nameof(EditorSurfaceSwatch));
        OnPropertyChanged(nameof(EditorAccentPrimarySwatch));
        OnPropertyChanged(nameof(EditorAccentSecondarySwatch));
        OnPropertyChanged(nameof(EditorTextPrimarySwatch));
    }

    private ThemeDefinition BuildDraftDefinition() => new()
    {
        SchemaVersion = 1,
        Id = string.IsNullOrWhiteSpace(EditorThemeId)
            ? ThemeValidator.SanitizeSlug(EditorName)
            : EditorThemeId,
        Name = EditorName,
        NameEn = EditorName,
        Author = EditorAuthor,
        Version = "1.0.0",
        Description = $"Custom player theme by {EditorAuthor}",
        IsLight = EditorIsLight,
        BaseAtmosphere = EditorBaseAtmosphere,
        IsBuiltIn = false,
        Colors = new ThemeColorTokens
        {
            BgTop = EditorBgTop,
            BgBottom = EditorBgBottom,
            Surface = EditorSurface,
            AccentPrimary = EditorAccentPrimary,
            AccentSecondary = EditorAccentSecondary,
            TextPrimary = EditorTextPrimary,
            TextSecondary = EditorIsLight ? "#475569" : "#94A3B8",
            TextMuted = "#64748B",
            Border = EditorBorder,
            NebulaPrimary = EditorAccentPrimary,
            NebulaSecondary = EditorAccentSecondary,
            ParticlePrimary = EditorAccentSecondary,
            ParticleSecondary = EditorAccentPrimary,
            StateHover = EditorIsLight ? "#0E0F172A" : "#14FFFFFF",
            StateActive = EditorAccentPrimary,
            StateDisabled = EditorIsLight ? "#6694A3B8" : "#55475569"
        },
        Typography = new ThemeTypographyTokens
        {
            FontPreset = EditorFontPreset.ToString(),
            Scale = 1.0
        },
        Shape = new ThemeShapeTokens
        {
            CardRadius = Math.Round(EditorCardRadius),
            ControlRadius = Math.Round(EditorControlRadius),
            DockRadius = Math.Clamp(Math.Round(EditorCardRadius) + 6, 12, 28)
        },
        Effects = new ThemeEffectsTokens
        {
            ShadowIntensity = Math.Round(EditorShadowIntensity, 2),
            CardOpacity = CardOpacity,
            AnimationsEnabled = AnimationsEnabled,
            AnimationSpeed = Math.Round(EditorAnimationSpeed, 2),
            IconStyle = "filled"
        }
    };

    private void TriggerLiveEditorPreview()
    {
        if (_isBinding || !IsThemeEditorOpen) return;
        var draft = BuildDraftDefinition();
        var check = ThemeValidator.ValidateDefinition(draft);
        if (!check.IsValid)
        {
            ThemeFeedbackError = check.SummaryError;
            return;
        }

        ThemeFeedbackError = string.Empty;
        _themeService.PreviewThemeDefinition(check.SanitizedTheme!, CardOpacity, BlurEnabled, SelectedDensity);
    }

    [RelayCommand]
    private void CancelThemeEditor()
    {
        IsThemeEditorOpen = false;
        ThemeFeedbackError = string.Empty;
        // Restore persisted theme cleanly
        _themeService.ApplyThemeById(SelectedCustomThemeId, SelectedTheme, CardOpacity, BlurEnabled, SelectedDensity, out _);
        if (string.IsNullOrWhiteSpace(SelectedCustomThemeId))
            _themeService.ApplyFontPreset(SelectedFontPreset);
    }

    [RelayCommand]
    private async Task SaveEditorThemeAsync()
    {
        ThemeFeedbackError = string.Empty;
        ThemeFeedbackSuccess = string.Empty;

        var draft = BuildDraftDefinition();
        var res = await _themeService.SaveCustomThemeAsync(draft, _settings.ThemesDirectory);
        if (!res.IsValid || res.SanitizedTheme is null)
        {
            ThemeFeedbackError = res.SummaryError;
            return;
        }

        RefreshCustomThemeCards();
        SelectedCustomThemeId = res.SanitizedTheme.Id;
        if (Enum.TryParse<ThemeType>(res.SanitizedTheme.BaseAtmosphere, true, out var parsedAtmo))
            SelectedTheme = parsedAtmo;
        IsThemeEditorOpen = false;
        ThemeFeedbackSuccess = $"Тема «{res.SanitizedTheme.Name}» сохранена в data/themes/{res.SanitizedTheme.Id}.dltheme.json";
        await PersistAsync();
        _notify("Тема сохранена", ThemeFeedbackSuccess, WarningSeverity.Info);
    }

    public async Task ImportThemeFromPathAsync(string filePath)
    {
        ThemeFeedbackError = string.Empty;
        ThemeFeedbackSuccess = string.Empty;

        var res = await _themeService.ImportThemeFromFileAsync(filePath, _settings.ThemesDirectory);
        if (!res.IsValid || res.SanitizedTheme is null)
        {
            ThemeFeedbackError = $"Ошибка импорта «{System.IO.Path.GetFileName(filePath)}»:\n{res.SummaryError}";
            _notify("Невалидная тема", res.Errors.FirstOrDefault() ?? "Не удалось импортировать файл темы.", WarningSeverity.Error);
            return;
        }

        RefreshCustomThemeCards();
        SelectedCustomThemeId = res.SanitizedTheme.Id;
        if (Enum.TryParse<ThemeType>(res.SanitizedTheme.BaseAtmosphere, true, out var parsedAtmo))
            SelectedTheme = parsedAtmo;
        ThemeFeedbackSuccess = $"Импортирована и применена тема «{res.SanitizedTheme.Name}» (by {res.SanitizedTheme.Author})";
        await PersistAsync();
        _notify("Тема импортирована", ThemeFeedbackSuccess, WarningSeverity.Info);
    }

    public async Task ExportCurrentThemeToPathAsync(string destinationPath)
    {
        var def = IsThemeEditorOpen
            ? BuildDraftDefinition()
            : (_themeService.CurrentPalette.Definition?.DeepClone() ?? new ThemeDefinition());

        await _themeService.ExportThemeToFileAsync(def, destinationPath);
        ThemeFeedbackSuccess = $"Тема экспортирована в {System.IO.Path.GetFileName(destinationPath)}";
        _notify("Экспорт темы", ThemeFeedbackSuccess, WarningSeverity.Info);
    }

    [RelayCommand]
    private async Task DeleteCustomThemeAsync(ThemeCardItem? card)
    {
        if (card is null || !card.IsCustom) return;
        var deleted = _themeService.DeleteCustomTheme(card.ThemeId, _settings.ThemesDirectory);
        if (!deleted) return;

        if (string.Equals(SelectedCustomThemeId, card.ThemeId, StringComparison.OrdinalIgnoreCase))
        {
            SelectedCustomThemeId = null;
            SelectedTheme = ThemeType.Midnight;
        }

        RefreshCustomThemeCards();
        await PersistAsync();
        _notify("Тема удалена", $"Пользовательская тема «{card.ShortTitle}» удалена.", WarningSeverity.Info);
    }

    [RelayCommand]
    private void ReloadCustomThemes()
    {
        _themeService.ReloadCustomThemes(_settings.ThemesDirectory);
        RefreshCustomThemeCards();
        ThemeFeedbackSuccess = $"Папка themes/ обновлена (найдено тем: {CustomThemeCards.Count})";
    }

    [RelayCommand]
    private void OpenThemesFolder()
    {
        try
        {
            System.IO.Directory.CreateDirectory(_settings.ThemesDirectory);
            UrlSecurityGuard.SafeOpenDirectory(_settings.ThemesDirectory);
        }
        catch { /* ignore */ }
    }

    [RelayCommand]
    private void OpenOnboardingWizard() => _openOnboardingWizard?.Invoke();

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
            UrlSecurityGuard.SafeOpenDirectory(_settings.LogsDirectory);
        }
        catch { /* ignore */ }
    }

    [ObservableProperty] private bool _isCheckingIntegrity;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIntegrityStatus))]
    private string _integrityStatusText = string.Empty;

    [ObservableProperty] private bool _hasIntegrityIssues;
    [ObservableProperty] private bool _isConfirmingResetDefaults;
    [ObservableProperty] private bool _isRotatingVaultKey;

    public bool HasIntegrityStatus => !string.IsNullOrWhiteSpace(IntegrityStatusText);

    [RelayCommand]
    private async Task RunIntegrityCheckAsync()
    {
        if (IsCheckingIntegrity) return;
        IsCheckingIntegrity = true;
        IntegrityStatusText = "Крипто-проверка EXE, HMAC, журнала и архивов...";
        HasIntegrityIssues = false;

        try
        {
            var report = await _settings.RunDetailedIntegrityCheckAsync();
            var hasIssues = !report.IsHealthy || report.HasCriticalTamper;
            HasIntegrityIssues = hasIssues;
            IntegrityStatusText = report.Summary;
            _notify(
                report.HasCriticalTamper ? "КРИТИЧЕСКАЯ проверка целостности" : "Проверка целостности",
                report.Summary,
                report.HasCriticalTamper ? WarningSeverity.Error : (hasIssues ? WarningSeverity.Warning : WarningSeverity.Info));
        }
        catch (Exception ex)
        {
            HasIntegrityIssues = true;
            IntegrityStatusText = $"Ошибка проверки целостности: {ex.Message}";
            _notify("Проверка целостности", IntegrityStatusText, WarningSeverity.Warning);
        }
        finally
        {
            IsCheckingIntegrity = false;
        }
    }

    [RelayCommand]
    private async Task RotateVaultKeyAsync()
    {
        if (IsRotatingVaultKey) return;
        IsRotatingVaultKey = true;
        try
        {
            var version = await _settings.TokenStore.RotateVaultKeyAsync();
            SecurityAuditService.Current?.Record("VAULT_KEY_ROTATED_UI", WarningSeverity.Info,
                $"Vault master key rotated manually from Settings (keyVersion={version}).");
            HasIntegrityIssues = false;
            IntegrityStatusText = $"Ключ крипто-хранилища ротирован (версия ключа #{version}, токены перешифрованы).";
            _notify("Безопасность хранилища", IntegrityStatusText, WarningSeverity.Info);
        }
        catch (Exception ex)
        {
            HasIntegrityIssues = true;
            IntegrityStatusText = $"Не удалось выполнить ротацию ключа: {ex.Message}";
            _notify("Безопасность хранилища", IntegrityStatusText, WarningSeverity.Warning);
        }
        finally
        {
            IsRotatingVaultKey = false;
        }
    }

    public async Task ExportSettingsBackupAsync(string destinationPath)
    {
        try
        {
            await _settings.ExportBackupAsync(destinationPath);
            var msg = $"Настройки сохранены в {System.IO.Path.GetFileName(destinationPath)}";
            _notify("Резервная копия", msg, WarningSeverity.Info);
        }
        catch (Exception ex)
        {
            _notify("Резервная копия", $"Не удалось сохранить резервную копию: {ex.Message}", WarningSeverity.Warning);
        }
    }

    public async Task ImportSettingsBackupAsync(string sourcePath)
    {
        var (ok, message) = await _settings.ImportBackupAsync(sourcePath);
        if (ok)
        {
            LoadFromConfig();
            _themeService.ApplyThemeById(SelectedCustomThemeId, SelectedTheme, CardOpacity, BlurEnabled, SelectedDensity, out _);
            if (string.IsNullOrWhiteSpace(SelectedCustomThemeId))
                _themeService.ApplyFontPreset(SelectedFontPreset);
        }
        _notify("Восстановление настроек", message, ok ? WarningSeverity.Info : WarningSeverity.Warning);
    }

    [RelayCommand]
    private void RequestResetDefaults() => IsConfirmingResetDefaults = true;

    [RelayCommand]
    private void CancelResetDefaults() => IsConfirmingResetDefaults = false;

    [RelayCommand]
    private async Task ConfirmResetDefaultsAsync()
    {
        IsConfirmingResetDefaults = false;
        await _settings.ResetToDefaultsAsync();
        LoadFromConfig();
        _themeService.ApplyThemeById(SelectedCustomThemeId, SelectedTheme, CardOpacity, BlurEnabled, SelectedDensity, out _);
        if (string.IsNullOrWhiteSpace(SelectedCustomThemeId))
            _themeService.ApplyFontPreset(SelectedFontPreset);
        _notify("Сброс настроек", "Все параметры восстановлены до значений по умолчанию.", WarningSeverity.Info);
    }

    [RelayCommand]
    private Task ResetDefaultsAsync() => ConfirmResetDefaultsAsync();

    public void SyncPendingUpdate(UpdateCheckResult? res)
    {
        if (res is null || !res.IsUpdateAvailable) return;
        _pendingUpdate = res;
        IsUpdateAvailable = true;
        IsUpToDate = false;
        IsUpdateCheckError = false;
        LatestAvailableVersion = res.LatestVersion;
        UpdateReleaseNotes = res.ReleaseNotes;
        UpdateStatusText = $"Доступна новая версия v{res.LatestVersion} (текущая v{res.CurrentVersion})";
    }

    [RelayCommand]
    private async Task HeaderUpdateActionAsync()
    {
        if (IsUpdateAvailable && _pendingUpdate is not null)
        {
            _onUpdateFound?.Invoke(_pendingUpdate);
            return;
        }
        await CheckUpdatesAsync();
    }

    [RelayCommand]
    private void DismissUpdateBanner()
    {
        if (IsDownloadingUpdate || IsCheckingUpdates) return;
        UpdateStatusText = string.Empty;
        IsUpdateCheckError = false;
    }

    [RelayCommand]
    private async Task CheckUpdatesAsync()
    {
        if (IsCheckingUpdates) return;
        IsCheckingUpdates = true;
        IsUpdateAvailable = false;
        IsUpToDate = false;
        IsUpdateCheckError = false;
        UpdateStatusText = "Проверка релизов на GitHub…";

        try
        {
            var res = await _updateService.CheckForUpdatesAsync();
            _pendingUpdate = res;
            LastCheckedText = $"Проверено в {DateTime.Now:HH:mm}";

            if (!string.IsNullOrWhiteSpace(res.ErrorMessage))
            {
                IsUpdateCheckError = true;
                UpdateStatusText = $"Не удалось проверить обновления: {res.ErrorMessage}";
                _notify("Обновления", UpdateStatusText, WarningSeverity.Warning);
                return;
            }

            if (res.IsUpdateAvailable)
            {
                IsUpdateAvailable = true;
                LatestAvailableVersion = res.LatestVersion;
                UpdateStatusText = $"Доступна новая версия v{res.LatestVersion} (у вас v{res.CurrentVersion})";
                UpdateReleaseNotes = res.ReleaseNotes;
                _onUpdateFound?.Invoke(res);
                _notify("Доступно обновление", $"Вышла версия DL Launcher v{res.LatestVersion}!", WarningSeverity.Info);
            }
            else
            {
                IsUpToDate = true;
                LatestAvailableVersion = res.CurrentVersion;
                UpdateStatusText = $"Установлена актуальная версия DL Launcher v{res.CurrentVersion}";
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
        UpdateStatusText = $"Скачивание {_pendingUpdate.AssetFileName ?? "обновления"}…";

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

    [RelayCommand]
    private void OpenWebsite()
        => UpdateService.OpenUrl(UpdateService.WebsiteUrl);

    [RelayCommand]
    private void OpenGitHubRepo()
        => UpdateService.OpenUrl(UpdateService.RepoUrl);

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
