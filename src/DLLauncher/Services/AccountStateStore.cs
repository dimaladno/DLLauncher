using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Services;

/// <summary>
/// Reactive view-state wrapper for a single account (analogous to a Pinia/Zustand store item).
/// Holds skin bytes, loading/refreshing indicators, token expiry state, and actionable error messages.
/// </summary>
public sealed partial class AccountItemState : ObservableObject
{
    public AccountProfile Profile { get; }

    public string Id => Profile.Id;
    public string Username => Profile.Username;
    public AccountType Type => Profile.Type;
    public string TypeDisplayName => Profile.TypeDisplayName;
    public string Uuid => Profile.Uuid;
    public string ShortUuid => Profile.ShortUuid;
    public string? AuthServerUrl => Profile.AuthServerUrl;
    public string AvatarInitials => Profile.AvatarInitials;

    [ObservableProperty]
    private bool _isPrimary;

    [ObservableProperty]
    private byte[]? _skinBytes;

    [ObservableProperty]
    private string _skinModel = "classic";

    [ObservableProperty]
    private bool _isRefreshing;

    [ObservableProperty]
    private bool _isSkinLoading = true;

    [ObservableProperty]
    private string _statusLabel = "Готов";

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string _errorDetail = string.Empty;

    [ObservableProperty]
    private bool _isSkinFallback;

    public AccountItemState(AccountProfile profile)
    {
        Profile = profile;
        _isPrimary = profile.IsPrimary;
        _skinModel = string.Equals(profile.SkinModel, "slim", StringComparison.OrdinalIgnoreCase) ? "slim" : "classic";
        SyncTokenHealthLabel();
    }

    public void SyncTokenHealthLabel()
    {
        if (Profile.Type == AccountType.Offline)
        {
            HasError = false;
            ErrorDetail = string.Empty;
            StatusLabel = "Локальный профиль";
            return;
        }

        if (Profile.TokenExpiresAtUtc.HasValue && Profile.TokenExpiresAtUtc.Value <= DateTime.UtcNow)
        {
            HasError = true;
            ErrorDetail = "Срок действия токена истёк — нажмите «Обновить».";
            StatusLabel = "Токен истёк";
        }
        else
        {
            HasError = false;
            ErrorDetail = string.Empty;
            StatusLabel = "Сессия активна";
        }
    }

    public void NotifyProfileFieldsChanged()
    {
        OnPropertyChanged(nameof(Username));
        OnPropertyChanged(nameof(Uuid));
        OnPropertyChanged(nameof(ShortUuid));
        OnPropertyChanged(nameof(TypeDisplayName));
        OnPropertyChanged(nameof(AuthServerUrl));
        OnPropertyChanged(nameof(AvatarInitials));
    }
}

/// <summary>
/// Centralized reactive state manager for accounts &amp; active skin synchronization across all launcher views.
/// </summary>
public sealed partial class AccountStateStore : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly IAuthService _authService;
    private readonly ISkinService _skinService;
    private readonly Action<string, string, WarningSeverity> _notify;
    private readonly SemaphoreSlim _syncLock = new(1, 1);

    public ObservableCollection<AccountItemState> Accounts { get; } = [];

    [ObservableProperty]
    private AccountItemState? _activeAccount;

    [ObservableProperty]
    private bool _isLoadingAccounts;

    [ObservableProperty]
    private string _globalError = string.Empty;

    public event EventHandler<AccountItemState?>? ActiveAccountChanged;

    public AccountStateStore(
        ISettingsService settings,
        IAuthService authService,
        ISkinService skinService,
        Action<string, string, WarningSeverity> notify)
    {
        _settings = settings;
        _authService = authService;
        _skinService = skinService;
        _notify = notify;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _syncLock.WaitAsync(ct);
        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                IsLoadingAccounts = true;
                GlobalError = string.Empty;
            });

            var profiles = _settings.Config.Accounts;
            if (profiles.Count == 0)
            {
                profiles.Add(AccountProfile.CreateDefault());
                await _settings.SaveAsync(ct);
            }

            if (!profiles.Any(p => p.IsPrimary))
                profiles[0].IsPrimary = true;

            var states = profiles.Select(p => new AccountItemState(p)).ToList();

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Accounts.Clear();
                foreach (var st in states)
                    Accounts.Add(st);

                var primary = Accounts.FirstOrDefault(a => a.IsPrimary) ?? Accounts.FirstOrDefault();
                SetActiveAccountInternal(primary);
                IsLoadingAccounts = false;
            });

            // Load skin textures asynchronously without blocking the account list UI
            foreach (var st in states)
            {
                _ = LoadSkinInternalAsync(st, forceRefresh: false, emitWarningOnError: false, ct);
            }
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() =>
            {
                IsLoadingAccounts = false;
                GlobalError = $"Не удалось загрузить аккаунты: {ex.Message}";
            });
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task SwitchAccountAsync(AccountItemState? item, CancellationToken ct = default)
    {
        if (item is null) return;

        await _syncLock.WaitAsync(ct);
        try
        {
            foreach (var acc in _settings.Config.Accounts)
                acc.IsPrimary = acc.Id == item.Id;

            item.Profile.LastUsedUtc = DateTime.UtcNow;

            foreach (var st in Accounts)
                st.IsPrimary = st.Id == item.Id;

            SetActiveAccountInternal(item);
            await _settings.SaveAsync(ct);
        }
        finally
        {
            _syncLock.Release();
        }

        if (item.SkinBytes is null || item.IsSkinLoading)
            await LoadSkinInternalAsync(item, forceRefresh: false, emitWarningOnError: true, ct);

        _notify("Смена аккаунта", $"Активный игрок: {item.Username} ({item.TypeDisplayName})", WarningSeverity.Info);
    }

    public async Task SwitchAccountByProfileIdAsync(string profileId, CancellationToken ct = default)
    {
        var match = Accounts.FirstOrDefault(a => a.Id == profileId);
        if (match is not null)
            await SwitchAccountAsync(match, ct);
    }

    public async Task RegisterAddedAccountAsync(AccountProfile added, CancellationToken ct = default)
    {
        if (added is null) return;

        AccountItemState existing;
        await _syncLock.WaitAsync(ct);
        try
        {
            var found = Accounts.FirstOrDefault(a => a.Id == added.Id);
            if (found is null)
            {
                existing = new AccountItemState(added);
                await Dispatcher.UIThread.InvokeAsync(() => Accounts.Add(existing));
            }
            else
            {
                existing = found;
                existing.NotifyProfileFieldsChanged();
                existing.SyncTokenHealthLabel();
            }
        }
        finally
        {
            _syncLock.Release();
        }

        await SwitchAccountAsync(existing, ct);
        await LoadSkinInternalAsync(existing, forceRefresh: true, emitWarningOnError: true, ct);
        _notify("Аккаунт добавлен", $"Профиль «{added.Username}» ({added.TypeDisplayName}) готов к игре.", WarningSeverity.Info);
    }

    public async Task RefreshSessionAsync(AccountItemState? item, CancellationToken ct = default)
    {
        if (item is null || item.IsRefreshing) return;

        item.IsRefreshing = true;
        item.HasError = false;
        item.ErrorDetail = string.Empty;
        item.StatusLabel = "Проверка сессии...";
        GlobalError = string.Empty;

        try
        {
            var res = await _authService.EnsureValidSessionAsync(item.Profile, ct);
            if (!res.Success)
            {
                item.HasError = true;
                item.StatusLabel = "Токен недействителен";
                item.ErrorDetail = res.ErrorMessage ?? "Не удалось обновить токен авторизации.";
                GlobalError = $"[{item.Username}] {item.ErrorDetail}";
                _notify("Ошибка сессии", item.ErrorDetail, WarningSeverity.Error);
                return;
            }

            item.NotifyProfileFieldsChanged();
            item.SyncTokenHealthLabel();
            await LoadSkinInternalAsync(item, forceRefresh: true, emitWarningOnError: true, ct);

            _notify("Сессия обновлена", $"Токен и скин «{item.Username}» актуальны.", WarningSeverity.Info);
        }
        catch (HttpRequestException ex)
        {
            item.HasError = true;
            item.StatusLabel = "Сервер недоступен";
            item.ErrorDetail = $"Сервер авторизации недоступен: {ex.Message}";
            GlobalError = $"[{item.Username}] {item.ErrorDetail}";
            _notify("Сервер недоступен", item.ErrorDetail, WarningSeverity.Error);
        }
        catch (Exception ex)
        {
            item.HasError = true;
            item.StatusLabel = "Ошибка обновления";
            item.ErrorDetail = ex.Message;
            GlobalError = $"[{item.Username}] {ex.Message}";
            _notify("Ошибка сессии", ex.Message, WarningSeverity.Error);
        }
        finally
        {
            item.IsRefreshing = false;
        }
    }

    public async Task RefreshSkinAsync(AccountItemState? item, bool forceRefresh = false, CancellationToken ct = default)
    {
        if (item is null) return;
        await LoadSkinInternalAsync(item, forceRefresh, emitWarningOnError: true, ct);
    }

    public async Task RefreshSkinByProfileAsync(AccountProfile? profile, bool forceRefresh = false, CancellationToken ct = default)
    {
        if (profile is null) return;
        var item = Accounts.FirstOrDefault(a => a.Id == profile.Id);
        if (item is not null)
            await LoadSkinInternalAsync(item, forceRefresh, emitWarningOnError: false, ct);
    }

    public async Task DeleteAccountAsync(AccountItemState? item, CancellationToken ct = default)
    {
        if (item is null) return;

        var removedName = item.Username;
        await _authService.RemoveAccountAsync(item.Id, ct);

        // Ensure at least one account remains
        if (_settings.Config.Accounts.Count == 0)
        {
            var fallback = AccountProfile.CreateDefault();
            _settings.Config.Accounts.Add(fallback);
            await _settings.SaveAsync(ct);
        }

        await InitializeAsync(ct);
        _notify("Аккаунт удалён", $"Профиль «{removedName}» удалён.", WarningSeverity.Warning);
    }

    public void ClearGlobalError() => GlobalError = string.Empty;

    private void SetActiveAccountInternal(AccountItemState? item)
    {
        ActiveAccount = item;
        ActiveAccountChanged?.Invoke(this, item);
    }

    private async Task LoadSkinInternalAsync(
        AccountItemState item,
        bool forceRefresh,
        bool emitWarningOnError,
        CancellationToken ct)
    {
        item.IsSkinLoading = true;
        try
        {
            var resolved = await _skinService.ResolveSkinAsync(item.Profile, forceRefresh, ct);
            Dispatcher.UIThread.Post(() =>
            {
                item.SkinBytes = resolved.PngBytes;
                item.SkinModel = resolved.Model;
                item.IsSkinFallback = resolved.IsFallbackDefault;
                item.IsSkinLoading = false;

                if (ActiveAccount?.Id == item.Id)
                    ActiveAccountChanged?.Invoke(this, item);
            });
        }
        catch (Exception ex)
        {
            var isSlim = string.Equals(item.SkinModel, "slim", StringComparison.OrdinalIgnoreCase);
            var fallbackPng = _skinService.GenerateDefaultSkinPng(isSlim);
            Dispatcher.UIThread.Post(() =>
            {
                item.SkinBytes = fallbackPng;
                item.IsSkinFallback = true;
                item.IsSkinLoading = false;

                if (ActiveAccount?.Id == item.Id)
                    ActiveAccountChanged?.Invoke(this, item);
            });

            if (emitWarningOnError)
            {
                _notify(
                    "Скин не загружен",
                    $"Не удалось получить скин для {item.Username} ({ex.Message}). Показан стандартный скин.",
                    WarningSeverity.Warning);
            }
        }
    }
}
