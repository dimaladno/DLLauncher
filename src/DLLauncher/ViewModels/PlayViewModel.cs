using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DLLauncher.Models;
using DLLauncher.Services;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.ViewModels;

public sealed partial class PlayViewModel : ViewModelBase
{
    private readonly ISettingsService _settings;
    private readonly IVersionService _versions;
    private readonly ILoaderService _loaders;
    private readonly IJavaService _java;
    private readonly IGameLaunchService _launchService;
    private readonly ISkinService _skinService;
    private readonly IDialogService _dialogs;
    private readonly AccountStateStore _accountStore;
    private readonly Action<string, string, WarningSeverity> _notify;
    private readonly Action _navigateToAccounts;
    private readonly Action<string>? _switchTheme;
    private readonly Action? _navigateToLogs;
    private readonly Action? _navigateToMods;
    private readonly Action? _navigateToSkins;
    private readonly IModService? _modService;
    private readonly Action<CuratedModpackPreset>? _openFeaturedModpack;

    private IReadOnlyList<MinecraftVersionEntry> _allVersions = [];
    private bool _initialized;
    private CancellationTokenSource? _loaderFetchCts;

    // Profiles
    public ObservableCollection<LaunchProfile> Profiles { get; } = [];
    public ObservableCollection<CuratedModpackPreset> FeaturedModpacks { get; } = [];

    [ObservableProperty]
    private LaunchProfile _selectedProfile = LaunchProfile.CreateDefault();

    // Loader selector & tabs
    public IReadOnlyList<LoaderType> AllLoaders { get; } =
    [
        LoaderType.Vanilla,
        LoaderType.OptiFine,
        LoaderType.Fabric,
        LoaderType.Forge,
        LoaderType.NeoForge,
        LoaderType.Quilt,
        LoaderType.LiteLoader
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVanillaSelected))]
    [NotifyPropertyChangedFor(nameof(IsOptiFineSelected))]
    [NotifyPropertyChangedFor(nameof(IsFabricSelected))]
    [NotifyPropertyChangedFor(nameof(IsForgeSelected))]
    [NotifyPropertyChangedFor(nameof(IsNeoForgeSelected))]
    [NotifyPropertyChangedFor(nameof(IsQuiltSelected))]
    [NotifyPropertyChangedFor(nameof(IsLiteLoaderSelected))]
    [NotifyPropertyChangedFor(nameof(ShowYarnSelector))]
    [NotifyPropertyChangedFor(nameof(SelectedLoaderDescription))]
    private LoaderType _selectedLoader = LoaderType.Vanilla;

    public ObservableCollection<LoaderVersionInfo> AvailableLoaderVersions { get; } = [];

    [ObservableProperty]
    private LoaderVersionInfo? _selectedLoaderVersion;

    [ObservableProperty]
    private bool _isLoadingLoaderVersions;

    [ObservableProperty]
    private string _loaderCompatibilityMessage = "Полная совместимость";

    [ObservableProperty]
    private bool _isLoaderCompatible = true;

    // Fabric Yarn mappings
    public ObservableCollection<string> AvailableYarnVersions { get; } = [];

    [ObservableProperty]
    private string? _selectedYarnVersion;

    // Secondary stacked loader (e.g. Forge + OptiFine)
    public ObservableCollection<LoaderType> StackableSecondaryLoaders { get; } = [];

    [ObservableProperty]
    private bool _canStackSecondaryLoader;

    [ObservableProperty]
    private bool _enableSecondaryOptiFine;

    public ObservableCollection<LoaderVersionInfo> SecondaryLoaderVersions { get; } = [];

    [ObservableProperty]
    private LoaderVersionInfo? _selectedSecondaryLoaderVersion;

    // Versions Grid + Search + Filter
    public ObservableCollection<MinecraftVersionEntry> FilteredVersions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedVersionLabel))]
    [NotifyPropertyChangedFor(nameof(SelectedVersionBadge))]
    private MinecraftVersionEntry? _selectedVersionEntry;

    public string SelectedVersionLabel => SelectedVersionEntry?.Id ?? SelectedProfile.MinecraftVersion;
    public string SelectedVersionBadge => SelectedVersionEntry?.TypeBadge ?? "Release";

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsFilterRelease))]
    [NotifyPropertyChangedFor(nameof(IsFilterSnapshot))]
    [NotifyPropertyChangedFor(nameof(IsFilterLegacy))]
    private string _versionFilter = "Release";

    [ObservableProperty]
    private bool _isLoadingVersions = true;

    // Quick RAM & Java controls
    [ObservableProperty]
    private int _ramMb = 4096;

    public ObservableCollection<JavaInstallation> DetectedJavas { get; } = [];

    [ObservableProperty]
    private JavaInstallation? _selectedJava;

    // Launch state & mini game console
    [ObservableProperty]
    private bool _isLaunching;

    [ObservableProperty]
    private bool _isGameRunning;

    [ObservableProperty]
    private string _launchStatusText = string.Empty;

    [ObservableProperty]
    private double _launchProgressPercent;

    [ObservableProperty]
    private bool _showGameLog;

    [ObservableProperty]
    private string _gameLogText = string.Empty;

    // Active account skin preview on Play Hero
    [ObservableProperty]
    private byte[]? _activeSkinBytes;

    [ObservableProperty]
    private string _activeSkinModel = "classic";

    [ObservableProperty]
    private string _activeAccountName = "DL";

    [ObservableProperty]
    private string _activeAccountTypeBadge = "Offline";

    [ObservableProperty]
    private AccountType _activeAccountType = AccountType.Offline;

    [ObservableProperty]
    private string _activeAccountInitials = "DL";

    [ObservableProperty]
    private bool _isCharacterWalking = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstalledModsSummary))]
    [NotifyPropertyChangedFor(nameof(HeroSpecsLine))]
    private int _installedModsCount;

    [ObservableProperty]
    private bool _includeSnapshots;

    [ObservableProperty]
    private string _optimizationPresetLabel = "Сбалансированный";

    public string ProfileCapsuleSummary => $"{SelectedProfile.MinecraftVersion} • {SelectedProfile.LoaderSummary}";
    public string RamAllocatedBadge => $"{RamMb / 1024.0:0.#} ГБ";
    public string JavaShortLabel => SelectedJava is not null ? $"Java {SelectedJava.MajorVersion}" : "Авто";
    public string LoaderShortLabel => SelectedProfile.LoaderSummary;
    public string InstalledModsSummary => FormatModsCountRu(InstalledModsCount);
    public string HeroSpecsLine => InstalledModsCount > 0
        ? $"{SelectedProfile.MinecraftVersion}  ·  {SelectedProfile.LoaderSummary}  ·  {RamAllocatedBadge}  ·  {InstalledModsSummary}"
        : $"{SelectedProfile.MinecraftVersion}  ·  {SelectedProfile.LoaderSummary}  ·  {RamAllocatedBadge}";

    private static string FormatModsCountRu(int count)
    {
        var mod100 = count % 100;
        var mod10 = count % 10;
        if (mod100 is >= 11 and <= 14) return $"{count} модов";
        return mod10 switch
        {
            1 => $"{count} мод",
            2 or 3 or 4 => $"{count} мода",
            _ => $"{count} модов"
        };
    }

    private void RefreshInstalledModsCount()
    {
        try
        {
            var modsDir = System.IO.Path.Combine(_settings.GetProfileDirectory(SelectedProfile), "mods");
            if (!System.IO.Directory.Exists(modsDir))
            {
                InstalledModsCount = 0;
                return;
            }
            var count = 0;
            foreach (var file in System.IO.Directory.EnumerateFiles(modsDir, "*.jar"))
            {
                _ = file;
                count++;
            }
            InstalledModsCount = count;
        }
        catch
        {
            InstalledModsCount = 0;
        }
    }

    partial void OnIncludeSnapshotsChanged(bool value)
    {
        VersionFilter = value ? "All" : "Release";
        ApplyVersionFilter();
    }

    private bool _suppressVersionSync;

    partial void OnSelectedVersionEntryChanged(MinecraftVersionEntry? value)
    {
        if (value is null || !_initialized || _suppressVersionSync) return;
        if (SelectedProfile.MinecraftVersion == value.Id) return;
        SelectedProfile.MinecraftVersion = value.Id;
        OnPropertyChanged(nameof(HeroVersionTitle));
        OnPropertyChanged(nameof(ProfileCapsuleSummary));
        OnPropertyChanged(nameof(HeroSpecsLine));
        OnPropertyChanged(nameof(LoaderShortLabel));
        OnPropertyChanged(nameof(SelectedVersionLabel));
        OnPropertyChanged(nameof(SelectedVersionBadge));
        _ = _settings.SaveAsync();
        _ = RefreshLoaderVersionsAsync();
        if (EnableSecondaryOptiFine)
            _ = LoadSecondaryOptiFineAsync();
    }

    partial void OnSelectedLoaderChanged(LoaderType value)
    {
        if (!_initialized) return;
        if (SelectedProfile.PrimaryLoader == value) return;
        SelectedProfile.PrimaryLoader = value;
        SelectedProfile.PrimaryLoaderVersion = null;

        var stackable = _loaders.GetStackableSecondaryLoaders(value);
        CanStackSecondaryLoader = stackable.Contains(LoaderType.OptiFine);
        if (!CanStackSecondaryLoader && EnableSecondaryOptiFine)
            EnableSecondaryOptiFine = false;

        OnPropertyChanged(nameof(HeroVersionTitle));
        OnPropertyChanged(nameof(ProfileCapsuleSummary));
        OnPropertyChanged(nameof(HeroSpecsLine));
        OnPropertyChanged(nameof(LoaderShortLabel));
        OnPropertyChanged(nameof(SelectedVersionLabel));
        OnPropertyChanged(nameof(SelectedVersionBadge));
        _ = _settings.SaveAsync();
        _ = RefreshLoaderVersionsAsync();
    }

    [RelayCommand]
    private void ToggleCharacterWalk() => IsCharacterWalking = !IsCharacterWalking;

    [RelayCommand]
    private void QuickSwitchTheme(string themeName) => _switchTheme?.Invoke(themeName);

    [RelayCommand]
    private void OpenMinecraftFolder()
    {
        try
        {
            var dir = _settings.GetProfileDirectory(SelectedProfile);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch { /* ignore */ }
    }

    // Helper properties for loader pill active states
    public bool IsVanillaSelected => SelectedLoader == LoaderType.Vanilla;
    public bool IsOptiFineSelected => SelectedLoader == LoaderType.OptiFine;
    public bool IsFabricSelected => SelectedLoader == LoaderType.Fabric;
    public bool IsForgeSelected => SelectedLoader == LoaderType.Forge;
    public bool IsNeoForgeSelected => SelectedLoader == LoaderType.NeoForge;
    public bool IsQuiltSelected => SelectedLoader == LoaderType.Quilt;
    public bool IsLiteLoaderSelected => SelectedLoader == LoaderType.LiteLoader;
    public bool ShowYarnSelector => SelectedLoader == LoaderType.Fabric && AvailableYarnVersions.Count > 0;
    public string SelectedLoaderDescription => _loaders.GetProvider(SelectedLoader).Description;

    public bool IsFilterAll => VersionFilter == "All";
    public bool IsFilterRelease => VersionFilter == "Release";
    public bool IsFilterSnapshot => VersionFilter == "Snapshot";
    public bool IsFilterLegacy => VersionFilter == "Legacy";

    public string HeroVersionTitle => $"{SelectedProfile.MinecraftVersion} • {SelectedProfile.LoaderSummary}";

    public PlayViewModel(
        ISettingsService settings,
        IVersionService versions,
        ILoaderService loaders,
        IJavaService java,
        IGameLaunchService launchService,
        ISkinService skinService,
        IDialogService dialogs,
        AccountStateStore accountStore,
        Action<string, string, WarningSeverity> notify,
        Action navigateToAccounts,
        Action<string>? switchTheme = null,
        Action? navigateToLogs = null,
        Action? navigateToMods = null,
        Action? navigateToSkins = null,
        IModService? modService = null,
        Action<CuratedModpackPreset>? openFeaturedModpack = null)
    {
        _settings = settings;
        _versions = versions;
        _loaders = loaders;
        _java = java;
        _launchService = launchService;
        _skinService = skinService;
        _dialogs = dialogs;
        _accountStore = accountStore;
        _notify = notify;
        _navigateToAccounts = navigateToAccounts;
        _switchTheme = switchTheme;
        _navigateToLogs = navigateToLogs;
        _navigateToMods = navigateToMods;
        _navigateToSkins = navigateToSkins;
        _modService = modService;
        _openFeaturedModpack = openFeaturedModpack;
        if (_modService is not null)
        {
            foreach (var pack in _modService.GetCuratedModpacks().Take(4))
                FeaturedModpacks.Add(pack);
        }

        _accountStore.ActiveAccountChanged += (_, item) => Dispatcher.UIThread.Post(() => SyncActiveAccountFromStore(item));

        _launchService.GameLogReceived += (_, line) => Dispatcher.UIThread.Post(() =>
        {
            GameLogText = GameLogText.Length > 14000
                ? GameLogText[^10000..] + "\n" + line
                : (string.IsNullOrEmpty(GameLogText) ? line : GameLogText + "\n" + line);
        });

        _launchService.GameExited += (_, code) => Dispatcher.UIThread.Post(() =>
        {
            IsGameRunning = false;
            IsLaunching = false;
            LaunchProgressPercent = 0;
            LaunchStatusText = code == 0 ? "Игра завершена" : $"Код выхода: {code}";
            if (code != 0)
            {
                _notify("Игра завершилась с ошибкой", $"Код выхода: {code}. Откройте «Логи» для подробностей.", WarningSeverity.Error);
            }
        });

        SyncProfilesFromConfig();
    }

    public override async Task OnNavigatedToAsync()
    {
        SyncProfilesFromConfig();
        RefreshOptimizationPresetLabel();

        if (_initialized)
        {
            await RefreshActiveSkinAsync();
            return;
        }
        _initialized = true;

        var versionsTask = LoadVersionsAsync(false);
        var javaTask = DetectJavasAsync();
        var skinTask = RefreshActiveSkinAsync();
        await Task.WhenAll(versionsTask, javaTask, skinTask);
    }

    private void RefreshOptimizationPresetLabel()
    {
        OptimizationPresetLabel = _settings.Config.Appearance.LowGpuMode
            ? "Слабый ПК (240+ FPS)"
            : "Сбалансированный";
    }

    private void SyncActiveAccountFromStore(AccountItemState? item)
    {
        if (item is null) return;
        ActiveAccountName = item.Username;
        ActiveAccountTypeBadge = item.TypeDisplayName;
        ActiveAccountType = item.Type;
        ActiveAccountInitials = item.AvatarInitials;
        if (item.SkinBytes is { Length: > 24 })
            ActiveSkinBytes = item.SkinBytes;
        ActiveSkinModel = item.SkinModel;
    }

    public async Task RefreshActiveSkinAsync()
    {
        if (_accountStore.ActiveAccount is { } current)
        {
            await _accountStore.RefreshSkinAsync(current, forceRefresh: false);
            SyncActiveAccountFromStore(current);
            return;
        }

        var active = _settings.Config.Accounts.FirstOrDefault(a => a.IsPrimary)
                     ?? _settings.Config.Accounts.FirstOrDefault()
                     ?? AccountProfile.CreateDefault();

        ActiveAccountName = active.Username;
        ActiveAccountTypeBadge = active.TypeDisplayName;
        ActiveAccountType = active.Type;
        ActiveAccountInitials = active.AvatarInitials;

        try
        {
            var resolved = await _skinService.ResolveSkinAsync(active, forceRefresh: false);
            ActiveSkinBytes = resolved.PngBytes;
            ActiveSkinModel = resolved.Model;
        }
        catch
        {
            ActiveSkinBytes = _skinService.GenerateDefaultSkinPng(active.SkinModel == "slim");
            ActiveSkinModel = active.SkinModel;
        }
    }

    [RelayCommand]
    private void OpenAccountsSection() => _navigateToAccounts();

    [RelayCommand]
    private async Task OpenSkinManagerAsync()
    {
        var active = _settings.Config.Accounts.FirstOrDefault(a => a.IsPrimary)
                     ?? _settings.Config.Accounts.FirstOrDefault()
                     ?? AccountProfile.CreateDefault();

        await _dialogs.ShowSkinManagerDialogAsync(active);
        await RefreshActiveSkinAsync();
    }

    private void SyncProfilesFromConfig()
    {
        Profiles.Clear();
        foreach (var p in _settings.Config.Profiles.OrderByDescending(p => p.LastPlayedUtc))
            Profiles.Add(p);

        SelectedProfile = _settings.Config.Profiles.FirstOrDefault(p => p.Id == _settings.Config.SelectedProfileId)
                          ?? _settings.Config.Profiles.FirstOrDefault()
                          ?? LaunchProfile.CreateDefault();

        RamMb = SelectedProfile.CustomMaxRamMb ?? _settings.Config.Game.MaxRamMb;
        SelectedLoader = SelectedProfile.PrimaryLoader;
        EnableSecondaryOptiFine = SelectedProfile.SecondaryLoader == LoaderType.OptiFine;
        RefreshInstalledModsCount();
        OnPropertyChanged(nameof(HeroVersionTitle));
        OnPropertyChanged(nameof(ProfileCapsuleSummary));
        OnPropertyChanged(nameof(HeroSpecsLine));
        OnPropertyChanged(nameof(LoaderShortLabel));
        OnPropertyChanged(nameof(SelectedVersionLabel));
        OnPropertyChanged(nameof(SelectedVersionBadge));
        OnPropertyChanged(nameof(RamAllocatedBadge));
    }

    partial void OnSelectedProfileChanged(LaunchProfile value)
    {
        if (value is null || !_initialized) return;
        _settings.Config.SelectedProfileId = value.Id;
        RamMb = value.CustomMaxRamMb ?? _settings.Config.Game.MaxRamMb;
        SelectedLoader = value.PrimaryLoader;
        EnableSecondaryOptiFine = value.SecondaryLoader == LoaderType.OptiFine;
        _suppressVersionSync = true;
        SelectedVersionEntry = FilteredVersions.FirstOrDefault(v => v.Id == value.MinecraftVersion)
                               ?? _allVersions.FirstOrDefault(v => v.Id == value.MinecraftVersion);
        _suppressVersionSync = false;
        RefreshInstalledModsCount();
        OnPropertyChanged(nameof(HeroVersionTitle));
        OnPropertyChanged(nameof(ProfileCapsuleSummary));
        OnPropertyChanged(nameof(HeroSpecsLine));
        OnPropertyChanged(nameof(LoaderShortLabel));
        OnPropertyChanged(nameof(SelectedVersionLabel));
        OnPropertyChanged(nameof(SelectedVersionBadge));
        OnPropertyChanged(nameof(RamAllocatedBadge));
        _ = RefreshLoaderVersionsAsync();
        _ = _settings.SaveAsync();
    }

    partial void OnSearchQueryChanged(string value) => ApplyVersionFilter();

    partial void OnRamMbChanged(int value)
    {
        SelectedProfile.CustomMaxRamMb = value;
        _settings.Config.Game.MaxRamMb = value;
        OnPropertyChanged(nameof(RamAllocatedBadge));
        OnPropertyChanged(nameof(HeroSpecsLine));
        OnPropertyChanged(nameof(LoaderShortLabel));
        _ = _settings.SaveAsync();
    }

    partial void OnSelectedJavaChanged(JavaInstallation? value)
    {
        OnPropertyChanged(nameof(JavaShortLabel));
        if (value is null) return;
        SelectedProfile.CustomJavaPath = value.ExecutablePath;
        _settings.Config.Game.JavaPath = value.ExecutablePath;
        _ = _settings.SaveAsync();
    }

    partial void OnEnableSecondaryOptiFineChanged(bool value)
    {
        if (value && CanStackSecondaryLoader)
        {
            SelectedProfile.SecondaryLoader = LoaderType.OptiFine;
            _ = LoadSecondaryOptiFineAsync();
        }
        else
        {
            SelectedProfile.SecondaryLoader = null;
            SelectedProfile.SecondaryLoaderVersion = null;
            SecondaryLoaderVersions.Clear();
        }

        OnPropertyChanged(nameof(HeroVersionTitle));
        OnPropertyChanged(nameof(ProfileCapsuleSummary));
        OnPropertyChanged(nameof(HeroSpecsLine));
        OnPropertyChanged(nameof(LoaderShortLabel));
        OnPropertyChanged(nameof(SelectedVersionLabel));
        OnPropertyChanged(nameof(SelectedVersionBadge));
        _ = _settings.SaveAsync();
    }

    partial void OnSelectedLoaderVersionChanged(LoaderVersionInfo? value)
    {
        if (value is null) return;
        SelectedProfile.PrimaryLoaderVersion = value.LoaderVersion;
        _ = _settings.SaveAsync();
    }

    partial void OnSelectedSecondaryLoaderVersionChanged(LoaderVersionInfo? value)
    {
        if (value is null) return;
        SelectedProfile.SecondaryLoaderVersion = value.LoaderVersion;
        _ = _settings.SaveAsync();
    }

    partial void OnSelectedYarnVersionChanged(string? value)
    {
        SelectedProfile.YarnVersion = value;
        _ = _settings.SaveAsync();
    }

    [RelayCommand]
    private async Task SelectLoaderAsync(string loaderName)
    {
        if (!Enum.TryParse<LoaderType>(loaderName, ignoreCase: true, out var parsed))
            return;

        SelectedLoader = parsed;
        SelectedProfile.PrimaryLoader = parsed;

        var stackable = _loaders.GetStackableSecondaryLoaders(parsed);
        StackableSecondaryLoaders.Clear();
        foreach (var s in stackable) StackableSecondaryLoaders.Add(s);
        CanStackSecondaryLoader = stackable.Contains(LoaderType.OptiFine);

        if (!CanStackSecondaryLoader)
            EnableSecondaryOptiFine = false;

        OnPropertyChanged(nameof(HeroVersionTitle));
        OnPropertyChanged(nameof(ProfileCapsuleSummary));
        OnPropertyChanged(nameof(HeroSpecsLine));
        OnPropertyChanged(nameof(LoaderShortLabel));
        OnPropertyChanged(nameof(SelectedVersionLabel));
        OnPropertyChanged(nameof(SelectedVersionBadge));
        await _settings.SaveAsync();
        await RefreshLoaderVersionsAsync();
    }

    [RelayCommand]
    private void SetVersionFilter(string filter)
    {
        VersionFilter = filter;
        ApplyVersionFilter();
    }

    [RelayCommand]
    private async Task SelectVersionAsync(MinecraftVersionEntry? version)
    {
        if (version is null) return;
        SelectedVersionEntry = version;
        SelectedProfile.MinecraftVersion = version.Id;
        OnPropertyChanged(nameof(HeroVersionTitle));
        OnPropertyChanged(nameof(ProfileCapsuleSummary));
        OnPropertyChanged(nameof(HeroSpecsLine));
        OnPropertyChanged(nameof(LoaderShortLabel));
        OnPropertyChanged(nameof(SelectedVersionLabel));
        OnPropertyChanged(nameof(SelectedVersionBadge));
        await _settings.SaveAsync();
        await RefreshLoaderVersionsAsync();
        if (EnableSecondaryOptiFine)
            await LoadSecondaryOptiFineAsync();
    }

    [RelayCommand]
    private async Task RefreshVersionsAsync()
    {
        await LoadVersionsAsync(forceRefresh: true);
    }

    [RelayCommand]
    private void SelectProfile(LaunchProfile? profile)
    {
        if (profile is not null)
            SelectedProfile = profile;
    }

    [RelayCommand]
    private async Task CreateNewProfileAsync()
    {
        var count = _settings.Config.Profiles.Count + 1;
        var profile = new LaunchProfile
        {
            Name = $"DL Profile #{count} ({SelectedProfile.MinecraftVersion})",
            MinecraftVersion = SelectedProfile.MinecraftVersion,
            PrimaryLoader = SelectedLoader,
            PrimaryLoaderVersion = SelectedLoaderVersion?.LoaderVersion,
            SecondaryLoader = EnableSecondaryOptiFine ? LoaderType.OptiFine : null,
            SecondaryLoaderVersion = SelectedSecondaryLoaderVersion?.LoaderVersion,
            ProfileDirectoryName = $"profile-{count}-{SelectedProfile.MinecraftVersion}"
        };

        _settings.Config.Profiles.Add(profile);
        _settings.Config.SelectedProfileId = profile.Id;
        await _settings.SaveAsync();

        Profiles.Add(profile);
        SelectedProfile = profile;
        _notify("Новый профиль", $"Создан профиль «{profile.Name}»", WarningSeverity.Info);
    }

    [RelayCommand]
    private async Task PlayOrStopAsync()
    {
        if (IsGameRunning)
        {
            _launchService.StopGame();
            return;
        }

        if (IsLaunching) return;

        IsLaunching = true;
        ShowGameLog = true;
        GameLogText = string.Empty;
        LaunchProgressPercent = 0;
        LaunchStatusText = $"Подготовка {SelectedProfile.MinecraftVersion} ({SelectedProfile.LoaderSummary})...";

        var progress = new Progress<DownloadProgressReport>(r => Dispatcher.UIThread.Post(() =>
        {
            if (!string.IsNullOrWhiteSpace(r.StageName))
                LaunchStatusText = $"{r.StageName} ({r.Percentage:F0}%)";
            LaunchProgressPercent = r.Percentage;
        }));

        try
        {
            var account = _settings.Config.Accounts.FirstOrDefault(a => a.IsPrimary)
                          ?? AccountProfile.CreateDefault();

            var started = await _launchService.LaunchProfileAsync(SelectedProfile, account, progress);
            IsGameRunning = started;
            LaunchProgressPercent = started ? 100 : 0;
            LaunchStatusText = started
                ? $"Minecraft {SelectedProfile.MinecraftVersion} запущен"
                : "Не удалось запустить игру (см. логи)";

            if (!started)
            {
                _notify("Ошибка запуска", "Не удалось запустить игру. Откройте «Логи» для подробностей.", WarningSeverity.Error);
            }
        }
        catch (Exception ex)
        {
            LaunchProgressPercent = 0;
            LaunchStatusText = $"Ошибка: {ex.Message}";
            GameLogText += $"\n[ERROR] {ex.Message}";
            LauncherLogger.Current?.Error("Game", $"Ошибка запуска: {ex}");
            _notify("Ошибка запуска", ex.Message, WarningSeverity.Error);
        }
        finally
        {
            IsLaunching = false;
        }
    }

    [RelayCommand]
    private void OpenScreenshotsFolder()
    {
        try
        {
            var dir = System.IO.Path.Combine(_settings.GetProfileDirectory(SelectedProfile), "screenshots");
            System.IO.Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch { /* ignore */ }
    }

    [RelayCommand]
    private void OpenFeaturedModpack(CuratedModpackPreset? preset)
    {
        if (preset is null) return;
        var existing = Profiles.FirstOrDefault(p => string.Equals(p.Id, $"preset-{preset.Id}", StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            SelectedProfile = existing;
            _notify("Профиль активирован", $"Выбрана сборка «{existing.Name}» ({existing.MinecraftVersion}).", WarningSeverity.Info);
            return;
        }
        _openFeaturedModpack?.Invoke(preset);
    }

    [RelayCommand]
    private void OpenLogsSection() => _navigateToLogs?.Invoke();

    [RelayCommand]
    private void OpenModsSection() => _navigateToMods?.Invoke();

    [RelayCommand]
    private void OpenSkinsSection() => _navigateToSkins?.Invoke();

    [RelayCommand]
    private void ToggleGameLog() => ShowGameLog = !ShowGameLog;

    private async Task LoadVersionsAsync(bool forceRefresh)
    {
        IsLoadingVersions = true;
        try
        {
            _allVersions = await _versions.GetVersionsAsync(forceRefresh);
            ApplyVersionFilter();

            SelectedVersionEntry = _allVersions.FirstOrDefault(v => v.Id == SelectedProfile.MinecraftVersion)
                                   ?? _allVersions.FirstOrDefault(v => v.Type == VersionType.Release);

            if (SelectedVersionEntry is not null && SelectedProfile.MinecraftVersion != SelectedVersionEntry.Id)
            {
                SelectedProfile.MinecraftVersion = SelectedVersionEntry.Id;
                OnPropertyChanged(nameof(HeroVersionTitle));
                OnPropertyChanged(nameof(ProfileCapsuleSummary));
                OnPropertyChanged(nameof(HeroSpecsLine));
        OnPropertyChanged(nameof(LoaderShortLabel));
            }

            await RefreshLoaderVersionsAsync();
        }
        catch (Exception ex)
        {
            _notify("Сеть", $"Не удалось обновить список версий: {ex.Message}", WarningSeverity.Warning);
        }
        finally
        {
            IsLoadingVersions = false;
        }
    }

    private void ApplyVersionFilter()
    {
        var targetId = SelectedProfile.MinecraftVersion;
        var query = SearchQuery?.Trim() ?? string.Empty;
        var filtered = _allVersions.Where(v =>
        {
            var typeOk = VersionFilter switch
            {
                "Release" => v.Type == VersionType.Release,
                "Snapshot" => v.Type == VersionType.Snapshot,
                "Legacy" => v.Type is VersionType.OldBeta or VersionType.OldAlpha,
                _ => true
            };

            if (!typeOk) return false;
            return string.IsNullOrEmpty(query) || v.Id.Contains(query, StringComparison.OrdinalIgnoreCase);
        }).Take(500).ToList();

        // Ensure currently selected version is always present in the mini-bar dropdown
        if (!string.IsNullOrWhiteSpace(targetId) && filtered.All(v => v.Id != targetId))
        {
            var exact = _allVersions.FirstOrDefault(v => v.Id == targetId);
            if (exact is not null)
                filtered.Insert(0, exact);
        }

        _suppressVersionSync = true;
        try
        {
            FilteredVersions.Clear();
            foreach (var v in filtered)
                FilteredVersions.Add(v);

            SelectedVersionEntry = FilteredVersions.FirstOrDefault(v => v.Id == targetId)
                                   ?? FilteredVersions.FirstOrDefault();
        }
        finally
        {
            _suppressVersionSync = false;
        }
    }

    private async Task RefreshLoaderVersionsAsync()
    {
        _loaderFetchCts?.Cancel();
        _loaderFetchCts = new CancellationTokenSource();
        var ct = _loaderFetchCts.Token;

        IsLoadingLoaderVersions = true;
        AvailableLoaderVersions.Clear();
        AvailableYarnVersions.Clear();

        try
        {
            var mcVer = SelectedProfile.MinecraftVersion;
            var stackable = _loaders.GetStackableSecondaryLoaders(SelectedLoader);
            CanStackSecondaryLoader = stackable.Contains(LoaderType.OptiFine);

            var builds = await _loaders.GetLoaderVersionsAsync(SelectedLoader, mcVer, ct);
            if (ct.IsCancellationRequested) return;

            foreach (var b in builds.Take(60))
                AvailableLoaderVersions.Add(b);

            if (AvailableLoaderVersions.Count > 0)
            {
                SelectedLoaderVersion = AvailableLoaderVersions.FirstOrDefault(v => v.LoaderVersion == SelectedProfile.PrimaryLoaderVersion)
                                        ?? AvailableLoaderVersions.FirstOrDefault(v => v.IsRecommended)
                                        ?? AvailableLoaderVersions[0];
                IsLoaderCompatible = true;
                LoaderCompatibilityMessage = $"Совместимо с MC {mcVer} ({AvailableLoaderVersions.Count} сборок)";
            }
            else
            {
                SelectedLoaderVersion = null;
                IsLoaderCompatible = false;
                LoaderCompatibilityMessage = $"{SelectedLoader} недоступен для MC {mcVer}";
            }

            if (SelectedLoader == LoaderType.Fabric)
            {
                var yarns = await _loaders.GetMappingsAsync(LoaderType.Fabric, mcVer, ct);
                if (!ct.IsCancellationRequested)
                {
                    foreach (var y in yarns) AvailableYarnVersions.Add(y);
                    SelectedYarnVersion = AvailableYarnVersions.FirstOrDefault();
                    OnPropertyChanged(nameof(ShowYarnSelector));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer selection
        }
        finally
        {
            IsLoadingLoaderVersions = false;
        }
    }

    private async Task LoadSecondaryOptiFineAsync()
    {
        SecondaryLoaderVersions.Clear();
        var versions = await _loaders.GetLoaderVersionsAsync(LoaderType.OptiFine, SelectedProfile.MinecraftVersion);
        foreach (var v in versions.Take(30))
            SecondaryLoaderVersions.Add(v);

        SelectedSecondaryLoaderVersion = SecondaryLoaderVersions.FirstOrDefault();
    }

    private async Task DetectJavasAsync()
    {
        var list = await _java.DetectInstallationsAsync();
        DetectedJavas.Clear();
        foreach (var j in list)
            DetectedJavas.Add(j);

        var preferred = SelectedProfile.CustomJavaPath ?? _settings.Config.Game.JavaPath;
        SelectedJava = DetectedJavas.FirstOrDefault(j => string.Equals(j.ExecutablePath, preferred, StringComparison.OrdinalIgnoreCase))
                       ?? DetectedJavas.FirstOrDefault();
        OnPropertyChanged(nameof(JavaShortLabel));
    }
}
