using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DLLauncher.Models;
using DLLauncher.Services;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.ViewModels;

public sealed partial class OnboardingViewModel : ViewModelBase
{
    private readonly ISettingsService _settings;
    private readonly IThemeService _themeService;

    public event EventHandler<bool>? Completed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStep1))]
    [NotifyPropertyChangedFor(nameof(IsStep2))]
    [NotifyPropertyChangedFor(nameof(IsStep3))]
    [NotifyPropertyChangedFor(nameof(IsStep4))]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    [NotifyPropertyChangedFor(nameof(IsLastStep))]
    [NotifyPropertyChangedFor(nameof(ProgressPercent))]
    [NotifyPropertyChangedFor(nameof(StepCounterLabel))]
    private int _currentStep = 1;

    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public bool IsStep3 => CurrentStep == 3;
    public bool IsStep4 => CurrentStep == 4;
    public bool CanGoBack => CurrentStep > 1;
    public bool IsLastStep => CurrentStep == 4;
    public double ProgressPercent => CurrentStep * 25.0;
    public string StepCounterLabel => $"ШАГ {CurrentStep} ИЗ 4";

    // Step 1: Featured Themes (live preview)
    public ObservableCollection<ThemeCardItem> FeaturedThemes { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedThemeDisplay))]
    private ThemeType _selectedTheme = ThemeType.Midnight;

    public string SelectedThemeDisplay => _themeService.GetPalette(SelectedTheme).DisplayNameRu.Split('•')[0].Trim();

    // Step 2: Game Directory & RAM
    [ObservableProperty]
    private string _gameDirectory = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RamGbLabel))]
    private int _maxRamMb = 4096;

    public int SystemRamLimitMb { get; } = Math.Max(4096, GameLaunchService.GetSafeSystemRamLimitMb());
    public string HardwareHint { get; } = HardwareProfileService.Detect().SummaryRu;
    public string RamGbLabel => $"{MaxRamMb / 1024.0:0.#} ГБ RAM";

    // Step 3: Profile, Version & Loader
    [ObservableProperty]
    private string _profileName = "DL Space 1.21.4";

    [ObservableProperty]
    private string _selectedVersion = "1.21.4";

    public ObservableCollection<string> PopularVersions { get; } =
    [
        "1.21.4", "1.21.1", "1.20.4", "1.20.1", "1.19.4", "1.16.5", "1.12.2"
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVanilla))]
    [NotifyPropertyChangedFor(nameof(IsFabric))]
    [NotifyPropertyChangedFor(nameof(IsForge))]
    [NotifyPropertyChangedFor(nameof(IsNeoForge))]
    [NotifyPropertyChangedFor(nameof(IsOptiFine))]
    [NotifyPropertyChangedFor(nameof(IsQuilt))]
    private LoaderType _selectedLoader = LoaderType.Fabric;

    public bool IsVanilla => SelectedLoader == LoaderType.Vanilla;
    public bool IsFabric => SelectedLoader == LoaderType.Fabric;
    public bool IsForge => SelectedLoader == LoaderType.Forge;
    public bool IsNeoForge => SelectedLoader == LoaderType.NeoForge;
    public bool IsOptiFine => SelectedLoader == LoaderType.OptiFine;
    public bool IsQuilt => SelectedLoader == LoaderType.Quilt;

    public OnboardingViewModel(ISettingsService settings, IThemeService themeService)
    {
        _settings = settings;
        _themeService = themeService;

        var cfg = settings.Config;
        SelectedTheme = ThemeService.NormalizeTheme(cfg.Appearance.Theme);
        GameDirectory = cfg.Game.GameDirectory;
        MaxRamMb = Math.Clamp(cfg.Game.MaxRamMb, 1024, SystemRamLimitMb);

        var profile = cfg.Profiles.FirstOrDefault(p => p.Id == cfg.SelectedProfileId)
                      ?? cfg.Profiles.FirstOrDefault()
                      ?? LaunchProfile.CreateDefault();
        ProfileName = profile.Name;
        SelectedVersion = profile.MinecraftVersion;
        SelectedLoader = profile.PrimaryLoader;

        if (!string.IsNullOrWhiteSpace(SelectedVersion) && !PopularVersions.Contains(SelectedVersion))
            PopularVersions.Insert(0, SelectedVersion);

        ThemeType[] curated =
        [
            ThemeType.Midnight, ThemeType.Light, ThemeType.Winter,
            ThemeType.Golden, ThemeType.Forest, ThemeType.Sakura
        ];

        foreach (var t in curated)
        {
            var pal = _themeService.GetPalette(t);
            FeaturedThemes.Add(new ThemeCardItem(pal, t == SelectedTheme));
        }
    }

    [RelayCommand]
    private void PickTheme(ThemeType theme)
    {
        SelectedTheme = theme;
        foreach (var item in FeaturedThemes)
            item.IsSelected = item.Theme == theme;

        var cfg = _settings.Config.Appearance;
        _themeService.ApplyTheme(theme, cfg.CardOpacity, cfg.BlurEnabled, cfg.Density);
    }

    [RelayCommand]
    private void PickLoader(string loaderName)
    {
        if (Enum.TryParse<LoaderType>(loaderName, ignoreCase: true, out var parsed))
            SelectedLoader = parsed;
    }

    [RelayCommand]
    private void NextStep()
    {
        if (CurrentStep < 4)
            CurrentStep++;
    }

    [RelayCommand]
    private void PreviousStep()
    {
        if (CurrentStep > 1)
            CurrentStep--;
    }

    [RelayCommand]
    private async Task FinishAsync()
    {
        var cfg = _settings.Config;
        cfg.Appearance.Theme = SelectedTheme;
        cfg.Appearance.CustomThemeId = null;
        cfg.Game.GameDirectory = string.IsNullOrWhiteSpace(GameDirectory) ? cfg.Game.GameDirectory : GameDirectory.Trim();
        cfg.Game.MaxRamMb = Math.Clamp(MaxRamMb, 1024, SystemRamLimitMb);
        cfg.Game.MinRamMb = Math.Min(cfg.Game.MinRamMb, cfg.Game.MaxRamMb);
        cfg.Launcher.HasCompletedOnboarding = true;

        var profile = cfg.Profiles.FirstOrDefault(p => p.Id == cfg.SelectedProfileId)
                      ?? cfg.Profiles.FirstOrDefault();
        if (profile is not null)
        {
            if (!string.IsNullOrWhiteSpace(ProfileName))
                profile.Name = ProfileName.Trim();
            if (!string.IsNullOrWhiteSpace(SelectedVersion))
                profile.MinecraftVersion = SelectedVersion.Trim();
            profile.PrimaryLoader = SelectedLoader;
            profile.CustomMaxRamMb = cfg.Game.MaxRamMb;
        }

        _themeService.ApplyTheme(cfg.Appearance.Theme, cfg.Appearance.CardOpacity, cfg.Appearance.BlurEnabled, cfg.Appearance.Density);
        await _settings.SaveAsync();
        Completed?.Invoke(this, true);
    }

    [RelayCommand]
    private async Task SkipAsync()
    {
        _settings.Config.Launcher.HasCompletedOnboarding = true;
        await _settings.SaveAsync();
        Completed?.Invoke(this, false);
    }
}
