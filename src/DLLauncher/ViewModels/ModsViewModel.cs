using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DLLauncher.Models;
using DLLauncher.Services;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.ViewModels;

public sealed partial class ModsViewModel : ViewModelBase
{
    private readonly ISettingsService _settings;
    private readonly IModService _modService;
    private readonly ModpackService _modpackService;
    private readonly Action<string, string, WarningSeverity> _notify;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _reloadCts;
    private readonly SemaphoreSlim _reloadLock = new(1, 1);

    public ObservableCollection<LaunchProfile> Profiles { get; } = [];

    [ObservableProperty]
    private LaunchProfile _activeProfile = LaunchProfile.CreateDefault();

    public ObservableCollection<InstalledMod> InstalledMods { get; } = [];
    public ObservableCollection<InstalledMod> FilteredInstalledMods { get; } = [];
    public ObservableCollection<ModDependencyWarning> Warnings { get; } = [];
    public ObservableCollection<RemoteModItem> SearchResults { get; } = [];
    public ObservableCollection<CuratedModpackPreset> CuratedModpacks { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBrowseTab))]
    [NotifyPropertyChangedFor(nameof(IsPacksTab))]
    private bool _isInstalledTab;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBrowseTab))]
    [NotifyPropertyChangedFor(nameof(IsInstalledTab))]
    private bool _isPacksTab;

    public bool IsBrowseTab => !IsInstalledTab && !IsPacksTab;

    [ObservableProperty]
    private bool _isInstallingPack;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModType))]
    [NotifyPropertyChangedFor(nameof(IsResourcePackType))]
    [NotifyPropertyChangedFor(nameof(IsShaderType))]
    [NotifyPropertyChangedFor(nameof(IsDatapackType))]
    private ModContentType _selectedContentType = ModContentType.Mod;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCatAll))]
    [NotifyPropertyChangedFor(nameof(IsCatOpt))]
    [NotifyPropertyChangedFor(nameof(IsCatAdv))]
    [NotifyPropertyChangedFor(nameof(IsCatTech))]
    [NotifyPropertyChangedFor(nameof(IsCatMagic))]
    private string _selectedCategory = "all";

    public bool IsModType => SelectedContentType == ModContentType.Mod && !IsPacksTab && !IsInstalledTab;
    public bool IsResourcePackType => SelectedContentType == ModContentType.ResourcePack && !IsPacksTab && !IsInstalledTab;
    public bool IsShaderType => SelectedContentType == ModContentType.Shader && !IsPacksTab && !IsInstalledTab;
    public bool IsDatapackType => SelectedContentType == ModContentType.Datapack && !IsPacksTab && !IsInstalledTab;
    public bool IsCatAll => SelectedCategory == "all";
    public bool IsCatOpt => SelectedCategory == "optimization";
    public bool IsCatAdv => SelectedCategory == "adventure";
    public bool IsCatTech => SelectedCategory == "technology";
    public bool IsCatMagic => SelectedCategory == "magic";

    public bool HasNoInstalledMods => !IsLoadingInstalled && InstalledMods.Count == 0;
    public bool HasNoFilteredInstalledMods => !IsLoadingInstalled && InstalledMods.Count > 0 && FilteredInstalledMods.Count == 0;
    public string InstalledTabLabel => InstalledMods.Count > 0 ? $"Установленные ({InstalledMods.Count})" : "Установленные";
    public string CuratedPacksTabLabel => $"Сборки ({CuratedModpacks.Count})";

    // Installed content search, category filter, sorting & safe delete confirmation
    [ObservableProperty] private string _installedSearchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInstFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsInstFilterMod))]
    [NotifyPropertyChangedFor(nameof(IsInstFilterResourcePack))]
    [NotifyPropertyChangedFor(nameof(IsInstFilterShader))]
    [NotifyPropertyChangedFor(nameof(IsInstFilterDatapack))]
    private string _installedTypeFilter = "All";

    [ObservableProperty] private string _installedSortBy = "По имени";
    public IReadOnlyList<string> InstalledSortOptions { get; } = ["По имени", "Сначала вкл.", "По размеру", "По типу"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSortDownloads))]
    [NotifyPropertyChangedFor(nameof(IsSortUpdated))]
    [NotifyPropertyChangedFor(nameof(IsSortNewest))]
    private string _onlineSortBy = "downloads";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingDelete))]
    [NotifyPropertyChangedFor(nameof(PendingDeletePrompt))]
    private InstalledMod? _pendingDeleteMod;

    public bool IsInstFilterAll => InstalledTypeFilter == "All";
    public bool IsInstFilterMod => InstalledTypeFilter == "Mod";
    public bool IsInstFilterResourcePack => InstalledTypeFilter == "ResourcePack";
    public bool IsInstFilterShader => InstalledTypeFilter == "Shader";
    public bool IsInstFilterDatapack => InstalledTypeFilter == "Datapack";

    public bool IsSortDownloads => OnlineSortBy == "downloads";
    public bool IsSortUpdated => OnlineSortBy == "updated";
    public bool IsSortNewest => OnlineSortBy == "newest";

    public bool HasPendingDelete => PendingDeleteMod is not null;
    public string PendingDeletePrompt => PendingDeleteMod is null
        ? string.Empty
        : $"Удалить «{PendingDeleteMod.Name}» ({PendingDeleteMod.FileName}) с диска?";

    partial void OnInstalledSearchQueryChanged(string value) => ApplyInstalledFilter();
    partial void OnInstalledTypeFilterChanged(string value) => ApplyInstalledFilter();
    partial void OnInstalledSortByChanged(string value) => ApplyInstalledFilter();

    [ObservableProperty]
    private bool _isLoadingInstalled;

    [ObservableProperty]
    private bool _isSearching;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModrinthSelected))]
    [NotifyPropertyChangedFor(nameof(IsCurseForgeSelected))]
    private ModSearchSource _searchSource = ModSearchSource.Modrinth;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    public bool IsModrinthSelected => SearchSource == ModSearchSource.Modrinth;
    public bool IsCurseForgeSelected => SearchSource == ModSearchSource.CurseForge;
    public bool HasWarnings => Warnings.Count > 0;

    public ModsViewModel(
        ISettingsService settings,
        IModService modService,
        ModpackService modpackService,
        Action<string, string, WarningSeverity> notify)
    {
        _settings = settings;
        _modService = modService;
        _modpackService = modpackService;
        _notify = notify;

        foreach (var pack in _modService.GetCuratedModpacks())
            CuratedModpacks.Add(pack);
    }

    public override async Task OnNavigatedToAsync()
    {
        Profiles.Clear();
        foreach (var p in _settings.Config.Profiles)
            Profiles.Add(p);

        ActiveProfile = _settings.Config.Profiles.FirstOrDefault(p => p.Id == _settings.Config.SelectedProfileId)
                        ?? _settings.Config.Profiles.FirstOrDefault()
                        ?? LaunchProfile.CreateDefault();

        await ReloadInstalledAsync();
        MarkInstalledSearchHits();
            if (SearchResults.Count == 0)
            await SearchOnlineModsAsync();
    }

    [RelayCommand]
    private async Task SelectContentTypeAsync(string contentTypeName)
    {
        if (Enum.TryParse<ModContentType>(contentTypeName, true, out var parsed))
        {
            SelectedContentType = parsed;
            IsPacksTab = false;
            IsInstalledTab = false;
            OnPropertyChanged(nameof(IsModType));
            OnPropertyChanged(nameof(IsResourcePackType));
            OnPropertyChanged(nameof(IsShaderType));
            OnPropertyChanged(nameof(IsDatapackType));
            await SearchOnlineModsAsync();
        }
    }

    [RelayCommand]
    private async Task SelectCategoryAsync(string category)
    {
        SelectedCategory = category;
        IsInstalledTab = false;
        await SearchOnlineModsAsync();
    }

    [RelayCommand]
    private async Task InstallFpsBoostPackAsync()
    {
        StatusMessage = $"Установка 1-клик FPS-пака для {ActiveProfile.MinecraftVersion} ({ActiveProfile.PrimaryLoader})...";
        try
        {
            var (count, summary) = await _modService.InstallFpsBoostPackAsync(ActiveProfile);
            StatusMessage = summary;
            if (count > 0)
            {
                await ReloadInstalledAsync();
                _notify("FPS-пак установлен", summary, WarningSeverity.Info);
            }
            else
            {
                _notify("FPS-пак", summary, WarningSeverity.Warning);
            }
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Error("Mods", $"Ошибка установки FPS-пака: {ex}");
            StatusMessage = $"Ошибка установки FPS-пака: {ex.Message}";
            _notify("Ошибка FPS-пака", ex.Message, WarningSeverity.Error);
        }
    }

    partial void OnActiveProfileChanged(LaunchProfile value)
    {
        if (value is null) return;
        _ = ReloadInstalledAsync();
    }

    [RelayCommand]
    private void SwitchTab(string tab)
    {
        IsPacksTab = string.Equals(tab, "packs", StringComparison.OrdinalIgnoreCase);
        IsInstalledTab = string.Equals(tab, "installed", StringComparison.OrdinalIgnoreCase);
        OnPropertyChanged(nameof(IsModType));
        OnPropertyChanged(nameof(IsResourcePackType));
        OnPropertyChanged(nameof(IsShaderType));
        OnPropertyChanged(nameof(IsDatapackType));
        if (IsBrowseTab && SearchResults.Count == 0)
            _ = SearchOnlineModsAsync();
    }

    [RelayCommand]
    private async Task InstallCuratedModpackAsync(CuratedModpackPreset? preset)
    {
        if (preset is null || IsInstallingPack) return;
        IsInstallingPack = true;
        StatusMessage = $"Установка сборки «{preset.Name}» ({preset.MinecraftVersion} • {preset.Loader})...";

        try
        {
            var (profile, count, summary) = await _modService.InstallCuratedModpackAsync(preset);
            StatusMessage = summary;

            Profiles.Clear();
            foreach (var p in _settings.Config.Profiles)
                Profiles.Add(p);

            ActiveProfile = profile;
            IsPacksTab = false;
            IsInstalledTab = true;
            await ReloadInstalledAsync();

            _notify(
                count > 0 ? "Сборка установлена" : "Сборка создана",
                summary,
                count > 0 ? WarningSeverity.Info : WarningSeverity.Warning);
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Error("Mods", $"Ошибка установки сборки «{preset.Name}»: {ex}");
            StatusMessage = $"Ошибка установки сборки: {ex.Message}";
            _notify("Ошибка сборки", ex.Message, WarningSeverity.Error);
        }
        finally
        {
            IsInstallingPack = false;
        }
    }

    [RelayCommand]
    private async Task SelectSourceAsync(string sourceName)
    {
        if (Enum.TryParse<ModSearchSource>(sourceName, true, out var src))
        {
            SearchSource = src;
            await SearchOnlineModsAsync();
        }
    }

    [RelayCommand]
    private async Task ReloadInstalledAsync()
    {
        var previous = Interlocked.Exchange(ref _reloadCts, new CancellationTokenSource());
        try { previous?.Cancel(); previous?.Dispose(); } catch { /* ignore */ }
        var ct = _reloadCts!.Token;

        try
        {
            await _reloadLock.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        IsLoadingInstalled = true;
        try
        {
            var mods = await _modService.ScanInstalledModsAsync(ActiveProfile, ct);
            if (ct.IsCancellationRequested) return;

            InstalledMods.Clear();
            foreach (var m in mods)
                InstalledMods.Add(m);

            ApplyInstalledFilter();
            MarkInstalledSearchHits();
            RebuildWarnings();
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer profile/reload request
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Error("Mods", $"Ошибка сканирования модов: {ex}");
            _notify("Ошибка сканирования модов", ex.Message, WarningSeverity.Error);
        }
        finally
        {
            IsLoadingInstalled = false;
            OnPropertyChanged(nameof(HasNoInstalledMods));
            OnPropertyChanged(nameof(HasNoFilteredInstalledMods));
            OnPropertyChanged(nameof(InstalledTabLabel));
            _reloadLock.Release();
        }
    }

    [RelayCommand]
    private async Task ToggleModAsync(InstalledMod? mod)
    {
        if (mod is null) return;
        await _modService.ToggleModAsync(mod);
        await ReloadInstalledAsync();
    }

    [RelayCommand]
    private void SetInstalledTypeFilter(string filter)
    {
        if (!string.IsNullOrWhiteSpace(filter))
            InstalledTypeFilter = filter;
    }

    [RelayCommand]
    private async Task SetOnlineSortAsync(string sortKey)
    {
        if (string.IsNullOrWhiteSpace(sortKey) || string.Equals(OnlineSortBy, sortKey, StringComparison.OrdinalIgnoreCase))
            return;
        OnlineSortBy = sortKey;
        await SearchOnlineModsAsync();
    }

    [RelayCommand]
    private void RequestDeleteMod(InstalledMod? mod)
    {
        PendingDeleteMod = mod;
    }

    [RelayCommand]
    private void CancelDeleteMod()
    {
        PendingDeleteMod = null;
    }

    [RelayCommand]
    private async Task ConfirmDeleteModAsync()
    {
        var mod = PendingDeleteMod;
        if (mod is null) return;
        PendingDeleteMod = null;
        await DeleteModAsync(mod);
    }

    [RelayCommand]
    private async Task DeleteModAsync(InstalledMod? mod)
    {
        if (mod is null) return;
        await _modService.DeleteModAsync(mod);
        InstalledMods.Remove(mod);
        ApplyInstalledFilter();
        ApplyInstalledFilter();
            MarkInstalledSearchHits();
            RebuildWarnings();
        MarkInstalledSearchHits();
        OnPropertyChanged(nameof(HasNoInstalledMods));
        OnPropertyChanged(nameof(InstalledTabLabel));
        _notify("Файл удалён", mod.Name, WarningSeverity.Info);
    }

    [RelayCommand]
    private async Task SearchOnlineModsAsync()
    {
        var previous = _searchCts;
        previous?.Cancel();
        previous?.Dispose();

        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var token = cts.Token;

        IsSearching = true;
        StatusMessage = string.Empty;
        try
        {
            if (SearchSource == ModSearchSource.CurseForge &&
                string.IsNullOrWhiteSpace(_settings.Config.Launcher.CurseForgeApiKey) &&
                string.IsNullOrWhiteSpace(EnvConfig.Get("DL_CURSEFORGE_API_KEY")))
            {
                SearchResults.Clear();
                StatusMessage = "Для поиска CurseForge укажите API-ключ в Настройки → Лаунчер или .env (Modrinth работает без ключа).";
                return;
            }

            var hits = await _modService.SearchModsAsync(
                SearchQuery,
                ActiveProfile.MinecraftVersion,
                ActiveProfile.PrimaryLoader,
                SearchSource,
                SelectedContentType,
                SelectedCategory,
                sortBy: OnlineSortBy,
                ct: token);

            token.ThrowIfCancellationRequested();

            SearchResults.Clear();
            foreach (var h in hits)
                SearchResults.Add(h);

            MarkInstalledSearchHits();
            if (SearchResults.Count == 0)
                StatusMessage = $"По запросу ничего не найдено для {ActiveProfile.MinecraftVersion} ({ActiveProfile.PrimaryLoader}).";
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer search request
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Error("Mods", $"Ошибка поиска модов: {ex}");
            StatusMessage = $"Ошибка каталога модов: {ex.Message}";
            _notify("Ошибка каталога", ex.Message, WarningSeverity.Error);
        }
        finally
        {
            if (ReferenceEquals(_searchCts, cts))
                IsSearching = false;
        }
    }

    [RelayCommand]
    private async Task InstallRemoteModAsync(RemoteModItem? mod)
    {
        if (mod is null) return;
        StatusMessage = $"Установка «{mod.Title}» (+ автопроверка зависимостей)...";

        try
        {
            var (ok, count, msg) = await _modService.DownloadAndInstallModAsync(ActiveProfile, mod);
            StatusMessage = msg;
            if (ok)
            {
                _notify("Установлено", msg, WarningSeverity.Info);
                await ReloadInstalledAsync();
            }
            else
            {
                _notify("Несовместимо", msg, WarningSeverity.Warning);
            }
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Error("Mods", $"Ошибка установки «{mod.Title}»: {ex}");
            StatusMessage = $"Ошибка установки «{mod.Title}»: {ex.Message}";
            _notify("Ошибка установки мода", ex.Message, WarningSeverity.Error);
        }
    }

    public async Task ExportDlPackToPathAsync(string destinationPath)
    {
        var author = _settings.Config.Accounts.FirstOrDefault(a => a.IsPrimary)?.Username ?? "DL Player";
        StatusMessage = $"Упаковка сборки «{ActiveProfile.Name}» в .dlpack...";
        try
        {
            var (ok, _, msg) = await _modpackService.ExportProfileAsync(ActiveProfile, destinationPath, author);
            StatusMessage = msg;
            _notify(ok ? "Экспорт .dlpack готов — можно делиться!" : "Ошибка экспорта", msg, ok ? WarningSeverity.Info : WarningSeverity.Error);

            // Highlight exported .dlpack in Explorer so the player can drag-and-drop it straight to Telegram/Discord
            if (ok && OperatingSystem.IsWindows() && File.Exists(destinationPath))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,\"{destinationPath}\"",
                        UseShellExecute = true
                    });
                }
                catch { /* non-fatal */ }
            }
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Error("Modpack", $"Ошибка экспорта .dlpack: {ex}");
            StatusMessage = $"Ошибка экспорта: {ex.Message}";
            _notify("Ошибка экспорта", ex.Message, WarningSeverity.Error);
        }
    }

    public async Task ImportDlPackFromPathAsync(string sourcePath)
    {
        StatusMessage = "Импорт модпака .dlpack...";
        try
        {
            var (ok, profile, _, msg) = await _modpackService.ImportDlPackAsync(sourcePath);
            StatusMessage = msg;
            if (ok && profile is not null)
            {
                Profiles.Clear();
                foreach (var p in _settings.Config.Profiles)
                    Profiles.Add(p);
                ActiveProfile = profile;
                IsInstalledTab = true;
                await ReloadInstalledAsync();
                _notify("Модпак импортирован", msg, WarningSeverity.Info);
            }
            else
            {
                _notify("Ошибка .dlpack", msg, WarningSeverity.Warning);
            }
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Error("Modpack", $"Ошибка импорта .dlpack: {ex}");
            StatusMessage = $"Ошибка импорта: {ex.Message}";
            _notify("Ошибка импорта", ex.Message, WarningSeverity.Error);
        }
    }

    public async Task HandleDroppedFilesAsync(IEnumerable<string> filePaths)
    {
        var allPaths = filePaths.ToList();
        var dlPacks = allPaths.Where(p =>
            p.EndsWith(".dlpack", StringComparison.OrdinalIgnoreCase) ||
            p.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)).ToList();
        var modFiles = allPaths.Where(p =>
            !p.EndsWith(".dlpack", StringComparison.OrdinalIgnoreCase) &&
            !p.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)).ToList();

        foreach (var pack in dlPacks)
            await ImportDlPackFromPathAsync(pack);

        if (modFiles.Count == 0) return;

        try
        {
            var count = await _modService.InstallLocalFilesAsync(ActiveProfile, modFiles);
            if (count > 0)
            {
                await ReloadInstalledAsync();
                _notify("Моды добавлены", $"Установлено {count} .jar файл(ов) в {ActiveProfile.Name}.", WarningSeverity.Info);
            }
        }
        catch (Exception ex)
        {
            LauncherLogger.Current?.Error("Mods", $"Ошибка добавления файлов: {ex}");
            _notify("Ошибка импорта", ex.Message, WarningSeverity.Error);
        }
    }

    [RelayCommand]
    private void OpenModsFolder()
    {
        var dir = _modService.GetModsDirectory(ActiveProfile);
        try
        {
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    private void RebuildWarnings()
    {
        Warnings.Clear();
        var list = _modService.AnalyzeCompatibility(ActiveProfile, InstalledMods);
        foreach (var w in list)
            Warnings.Add(w);
        OnPropertyChanged(nameof(HasWarnings));
    }

    public void ApplyInstalledFilter()
    {
        IEnumerable<InstalledMod> q = InstalledMods;

        if (!string.Equals(InstalledTypeFilter, "All", StringComparison.OrdinalIgnoreCase) &&
            Enum.TryParse<ModContentType>(InstalledTypeFilter, true, out var filterType))
        {
            q = q.Where(m => m.ContentType == filterType);
        }

        if (!string.IsNullOrWhiteSpace(InstalledSearchQuery))
        {
            var term = InstalledSearchQuery.Trim();
            q = q.Where(m =>
                m.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                m.FileName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                m.Description.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        q = InstalledSortBy switch
        {
            "Сначала вкл." => q.OrderByDescending(m => m.IsEnabled).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase),
            "По размеру" => q.OrderByDescending(m => m.FileSizeBytes).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase),
            "По типу" => q.OrderBy(m => m.ContentType).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase),
            _ => q.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
        };

        FilteredInstalledMods.Clear();
        foreach (var item in q)
            FilteredInstalledMods.Add(item);

        OnPropertyChanged(nameof(HasNoFilteredInstalledMods));
    }

    private void MarkInstalledSearchHits()
    {
        if (SearchResults.Count == 0) return;
        foreach (var hit in SearchResults)
        {
            hit.IsInstalled = InstalledMods.Any(m =>
                m.ContentType == hit.ContentType &&
                (!string.IsNullOrWhiteSpace(hit.Slug) && (m.FileName.Contains(hit.Slug, StringComparison.OrdinalIgnoreCase) || m.ModId.Equals(hit.Slug, StringComparison.OrdinalIgnoreCase)) ||
                 !string.IsNullOrWhiteSpace(hit.Title) && m.Name.Contains(hit.Title, StringComparison.OrdinalIgnoreCase)));
        }
    }
}