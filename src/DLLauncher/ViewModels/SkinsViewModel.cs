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

/// <summary>
/// Dedicated Skins Wardrobe section (Xneon-inspired) with animated 3D character preview,
/// universal licensed/Ely.by nickname skin grabber, drag&amp;drop PNG upload, and Wardrobe gallery.
/// </summary>
public sealed partial class SkinsViewModel : ViewModelBase
{
    private readonly ISettingsService _settings;
    private readonly ISkinService _skinService;
    private readonly AccountStateStore _accountStore;
    private readonly Action<string, string, WarningSeverity> _notify;

    public ObservableCollection<WardrobeSkinItem> WardrobeSkins { get; } = [];
    public IReadOnlyList<string> PopularNicknames { get; } = ["Dream", "Technoblade", "Notch", "MumboJumbo", "Grian", "jeb_", "Herobrine", "Dinnerbone"];

    [ObservableProperty] private AccountProfile _activeAccount = AccountProfile.CreateDefault();
    [ObservableProperty] private byte[]? _previewPngBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsClassicModel))]
    [NotifyPropertyChangedFor(nameof(IsSlimModel))]
    private string _selectedModel = "classic";

    [ObservableProperty] private bool _isWalking = false;
    [ObservableProperty] private string _nicknameLookup = string.Empty;
    [ObservableProperty] private string _sourceDescription = "Загрузка...";
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _isBusy;

    public bool IsClassicModel => !string.Equals(SelectedModel, "slim", StringComparison.OrdinalIgnoreCase);
    public bool IsSlimModel => string.Equals(SelectedModel, "slim", StringComparison.OrdinalIgnoreCase);
    public bool HasNoWardrobeSkins => WardrobeSkins.Count == 0;

    public SkinsViewModel(
        ISettingsService settings,
        ISkinService skinService,
        AccountStateStore accountStore,
        Action<string, string, WarningSeverity> notify)
    {
        _settings = settings;
        _skinService = skinService;
        _accountStore = accountStore;
        _notify = notify;
        WardrobeSkins.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNoWardrobeSkins));
    }

    public override async Task OnNavigatedToAsync()
    {
        ActiveAccount = _settings.Config.Accounts.FirstOrDefault(a => a.IsPrimary)
                        ?? _settings.Config.Accounts.FirstOrDefault()
                        ?? AccountProfile.CreateDefault();

        await Task.WhenAll(LoadActiveSkinAsync(), ReloadWardrobeAsync());
    }

    private async Task LoadActiveSkinAsync(bool force = false)
    {
        try
        {
            var resolved = await _skinService.ResolveSkinAsync(ActiveAccount, force);
            PreviewPngBytes = resolved.PngBytes;
            SelectedModel = resolved.Model;
            SourceDescription = resolved.SourceDescription;
        }
        catch
        {
            PreviewPngBytes = _skinService.GenerateDefaultSkinPng(IsSlimModel);
        }
    }

    private async Task ReloadWardrobeAsync()
    {
        var items = await _skinService.GetWardrobeSkinsAsync(ActiveAccount);
        WardrobeSkins.Clear();
        foreach (var item in items)
            WardrobeSkins.Add(item);
    }

    [RelayCommand]
    private void ToggleWalkAnimation() => IsWalking = !IsWalking;

    [RelayCommand]
    private void SetModel(string model)
    {
        SelectedModel = string.Equals(model, "slim", StringComparison.OrdinalIgnoreCase) ? "slim" : "classic";
        ActiveAccount.SkinModel = SelectedModel;
        _ = _settings.SaveAsync();
    }

    [RelayCommand]
    private async Task QuickFetchNicknameAsync(string? nick)
    {
        if (string.IsNullOrWhiteSpace(nick) || IsBusy) return;
        NicknameLookup = nick;
        await FetchSkinByNicknameAsync();
    }

    [RelayCommand]
    private async Task FetchSkinByNicknameAsync()
    {
        if (string.IsNullOrWhiteSpace(NicknameLookup) || IsBusy) return;

        IsBusy = true;
        ErrorMessage = string.Empty;
        StatusMessage = $"Поиск скина «{NicknameLookup.Trim()}» в Mojang (лицензия) и Ely.by...";

        try
        {
            var (ok, item, msg) = await _skinService.FetchSkinByNicknameAsync(NicknameLookup);
            if (!ok || item is null)
            {
                ErrorMessage = msg;
                StatusMessage = string.Empty;
                return;
            }

            PreviewPngBytes = item.PngBytes;
            SelectedModel = item.Model;
            NicknameLookup = string.Empty;

            // Immediately upload & bind to active account so friends see it in-game!
            var upload = await _skinService.UploadSkinAsync(ActiveAccount, item.FilePath, item.Model);
            StatusMessage = upload.Success ? $"{msg} Применён к {ActiveAccount.Username}." : msg;
            SourceDescription = $"Синхронизирован ({item.Name})";
            await ReloadWardrobeAsync();
            await _accountStore.RefreshSkinByProfileAsync(ActiveAccount, forceRefresh: false);
            _notify("Скин применён", StatusMessage, WarningSeverity.Info);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ImportLocalPngAsync(string filePath)
    {
        IsBusy = true;
        ErrorMessage = string.Empty;
        StatusMessage = "Загрузка и проверка PNG скина...";

        try
        {
            var result = await _skinService.UploadSkinAsync(ActiveAccount, filePath, SelectedModel);
            if (result.Success)
            {
                await LoadActiveSkinAsync(force: false);
                await ReloadWardrobeAsync();
                await _accountStore.RefreshSkinByProfileAsync(ActiveAccount, forceRefresh: false);
                StatusMessage = result.Message ?? "Скин успешно применён!";
                _notify("Скин обновлён", StatusMessage, WarningSeverity.Info);
            }
            else
            {
                ErrorMessage = result.Message ?? "Не удалось загрузить скин.";
                StatusMessage = string.Empty;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ApplyWardrobeSkinAsync(WardrobeSkinItem? item)
    {
        if (item is null || IsBusy) return;
        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            PreviewPngBytes = item.PngBytes;
            SelectedModel = item.Model;
            var res = await _skinService.UploadSkinAsync(ActiveAccount, item.FilePath, item.Model);
            StatusMessage = res.Message ?? $"Скин «{item.Name}» надет!";
            SourceDescription = $"Гардероб • {item.Name}";
            await ReloadWardrobeAsync();
            await _accountStore.RefreshSkinByProfileAsync(ActiveAccount, forceRefresh: false);
            _notify("Скин надет", $"{item.Name} → {ActiveAccount.Username}", WarningSeverity.Info);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DeleteWardrobeSkinAsync(WardrobeSkinItem? item)
    {
        if (item is null) return;
        await _skinService.DeleteWardrobeSkinAsync(item.FilePath);
        WardrobeSkins.Remove(item);
    }

    [RelayCommand]
    private async Task ResetToDefaultAsync()
    {
        await _skinService.ResetToDefaultSkinAsync(ActiveAccount, SelectedModel);
        await LoadActiveSkinAsync(force: false);
        await ReloadWardrobeAsync();
        await _accountStore.RefreshSkinByProfileAsync(ActiveAccount, forceRefresh: false);
        StatusMessage = IsSlimModel ? "Сброшено на Алекса." : "Сброшено на Стива.";
    }

    [RelayCommand]
    private async Task RefreshSkinAsync()
    {
        await LoadActiveSkinAsync(force: true);
        await ReloadWardrobeAsync();
    }

    [RelayCommand]
    private void OpenElySkins()
    {
        try { Process.Start(new ProcessStartInfo { FileName = "https://ely.by/skins", UseShellExecute = true }); }
        catch { /* ignore */ }
    }
}
