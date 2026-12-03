using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.ViewModels;

public sealed partial class SkinManagerViewModel : ViewModelBase
{
    private readonly ISkinService _skinService;
    private readonly AccountProfile _account;

    public event EventHandler? SkinUpdated;
    public event EventHandler? RequestClose;

    public string AccountUsername => _account.Username;
    public string AccountTypeBadge => _account.TypeDisplayName;
    public string AccountUuid => _account.Uuid;
    public bool IsElyByAccount => _account.Type == AccountType.ElyBy;

    [ObservableProperty] private byte[]? _previewPngBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsClassicModel))]
    [NotifyPropertyChangedFor(nameof(IsSlimModel))]
    private string _selectedModel = "classic";

    [ObservableProperty] private bool _showBackView;
    [ObservableProperty] private string? _pendingLocalFilePath;
    [ObservableProperty] private string _pendingFileName = "Файл не выбран";
    [ObservableProperty] private string _sourceDescription = "Загрузка предпросмотра...";
    [ObservableProperty] private string _skinUrlDisplay = "—";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;

    public bool IsClassicModel => !string.Equals(SelectedModel, "slim", StringComparison.OrdinalIgnoreCase);
    public bool IsSlimModel => string.Equals(SelectedModel, "slim", StringComparison.OrdinalIgnoreCase);
    public bool HasPendingUpload => !string.IsNullOrWhiteSpace(PendingLocalFilePath);

    public SkinManagerViewModel(ISkinService skinService, AccountProfile account)
    {
        _skinService = skinService;
        _account = account;
        _selectedModel = string.Equals(account.SkinModel, "slim", StringComparison.OrdinalIgnoreCase) ? "slim" : "classic";
    }

    public async Task LoadSkinAsync(bool forceRefresh = false)
    {
        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            var resolved = await _skinService.ResolveSkinAsync(_account, forceRefresh);
            PreviewPngBytes = resolved.PngBytes;
            SelectedModel = resolved.Model;
            SourceDescription = resolved.SourceDescription;
            SkinUrlDisplay = string.IsNullOrWhiteSpace(resolved.SkinUrl)
                ? "Fallback: Стив / Алекс"
                : resolved.SkinUrl;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Ошибка загрузки скина: {ex.Message}";
            PreviewPngBytes = _skinService.GenerateDefaultSkinPng(IsSlimModel);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task StageLocalPngFileAsync(string filePath)
    {
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;

        try
        {
            var bytes = await File.ReadAllBytesAsync(filePath);
            var (isValid, w, h, err) = _skinService.ValidateSkinPng(bytes);
            if (!isValid)
            {
                ErrorMessage = err ?? "Некорректный PNG-файл.";
                return;
            }

            PendingLocalFilePath = filePath;
            PendingFileName = $"{Path.GetFileName(filePath)} ({w}×{h})";
            PreviewPngBytes = bytes;
            SourceDescription = "Предпросмотр локального файла (ещё не загружен)";
            OnPropertyChanged(nameof(HasPendingUpload));
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Не удалось открыть файл: {ex.Message}";
        }
    }

    [RelayCommand]
    private void SetModel(string model)
    {
        SelectedModel = string.Equals(model, "slim", StringComparison.OrdinalIgnoreCase) ? "slim" : "classic";
        // Refresh procedural Steve/Alex fallback preview immediately if no custom file is loaded
        if (string.IsNullOrWhiteSpace(_account.SkinUrl) && string.IsNullOrWhiteSpace(PendingLocalFilePath) && string.IsNullOrWhiteSpace(_account.LocalSkinPath))
        {
            PreviewPngBytes = _skinService.GenerateDefaultSkinPng(IsSlimModel);
        }
    }

    [RelayCommand]
    private void ToggleOrientation() => ShowBackView = !ShowBackView;

    [RelayCommand]
    private async Task UploadAndApplyAsync()
    {
        if (string.IsNullOrWhiteSpace(PendingLocalFilePath))
        {
            ErrorMessage = "Сначала выберите PNG-файл скина (64×64 или 64×32).";
            return;
        }

        IsBusy = true;
        ErrorMessage = string.Empty;
        StatusMessage = "Загрузка скина на сервер...";

        try
        {
            var result = await _skinService.UploadSkinAsync(_account, PendingLocalFilePath, SelectedModel);
            if (result.Success)
            {
                StatusMessage = result.Message ?? "Скин успешно применён!";
                SkinUrlDisplay = string.IsNullOrWhiteSpace(result.SkinUrl) ? "Локальный кэш (LocalSkin)" : result.SkinUrl;
                SourceDescription = string.IsNullOrWhiteSpace(result.SkinUrl) ? "Локальный PNG" : "Публичный скин-сервер";
                PendingLocalFilePath = null;
                PendingFileName = "Применён";
                OnPropertyChanged(nameof(HasPendingUpload));
                SkinUpdated?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                ErrorMessage = result.Message ?? "Не удалось загрузить скин.";
                StatusMessage = string.Empty;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Ошибка: {ex.Message}";
            StatusMessage = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RefreshFromServerAsync()
    {
        PendingLocalFilePath = null;
        PendingFileName = "Файл не выбран";
        OnPropertyChanged(nameof(HasPendingUpload));
        await LoadSkinAsync(forceRefresh: true);
        SkinUpdated?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task ResetToDefaultAsync()
    {
        PendingLocalFilePath = null;
        PendingFileName = "Файл не выбран";
        OnPropertyChanged(nameof(HasPendingUpload));
        await _skinService.ResetToDefaultSkinAsync(_account, SelectedModel);
        await LoadSkinAsync(forceRefresh: false);
        StatusMessage = IsSlimModel ? "Установлен скин по умолчанию (Алекс)." : "Установлен скин по умолчанию (Стив).";
        SkinUpdated?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void OpenElySkinsCatalog()
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = "https://ely.by/skins", UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    [RelayCommand]
    private void CloseDialog() => RequestClose?.Invoke(this, EventArgs.Empty);
}
