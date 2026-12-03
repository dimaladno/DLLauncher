using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DLLauncher.Models;
using DLLauncher.Services;
using DLLauncher.Services.Auth;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.ViewModels;

public sealed partial class AddAccountDialogViewModel : ViewModelBase
{
    private static readonly Regex OfflineNickRegex = new("^[A-Za-z0-9_]{3,16}$", RegexOptions.Compiled);

    private readonly IAuthService _authService;
    private CancellationTokenSource? _authCts;

    public event EventHandler<AccountProfile>? AuthenticationSucceeded;
    public event EventHandler? RequestClose;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOfflineSelected))]
    [NotifyPropertyChangedFor(nameof(IsMicrosoftSelected))]
    [NotifyPropertyChangedFor(nameof(IsElyBySelected))]
    [NotifyPropertyChangedFor(nameof(IsCustomAuthlibSelected))]
    [NotifyPropertyChangedFor(nameof(ProviderDescription))]
    [NotifyPropertyChangedFor(nameof(SubmitButtonText))]
    private AccountType _selectedType = AccountType.Offline;

    // Shared / Offline / Credentials fields
    [ObservableProperty] private string _username = string.Empty;
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private string _twoFactorCode = string.Empty;
    [ObservableProperty] private bool _showTwoFactorField;

    // Field validation states (red outline + inline message)
    [ObservableProperty] private bool _hasUsernameError;
    [ObservableProperty] private string _usernameErrorText = string.Empty;
    [ObservableProperty] private bool _hasPasswordError;
    [ObservableProperty] private string _passwordErrorText = string.Empty;
    [ObservableProperty] private bool _hasServerUrlError;
    [ObservableProperty] private string _serverUrlErrorText = string.Empty;
    [ObservableProperty] private bool _hasMicrosoftCodeError;
    [ObservableProperty] private string _microsoftCodeErrorText = string.Empty;

    // Microsoft OAuth fields
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMicrosoftBrowserFlow))]
    [NotifyPropertyChangedFor(nameof(SubmitButtonText))]
    private bool _useMicrosoftDeviceFlow;

    [ObservableProperty] private string _microsoftAuthCode = string.Empty;
    [ObservableProperty] private string _microsoftCustomClientId = string.Empty;
    [ObservableProperty] private string _deviceUserCode = string.Empty;
    [ObservableProperty] private string _deviceVerificationUrl = string.Empty;
    [ObservableProperty] private bool _hasDeviceCodePrompt;

    // Ely.by OAuth2 fields
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsElyDirectFlow))]
    private bool _useElyOAuthFlow;

    [ObservableProperty] private string _elyOAuthClientId = string.Empty;
    [ObservableProperty] private string _elyOAuthClientSecret = string.Empty;

    // Custom Authlib fields
    [ObservableProperty] private string _customServerUrl = "https://auth.myserver.com";

    // UI Status
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;

    public bool IsOfflineSelected => SelectedType == AccountType.Offline;
    public bool IsMicrosoftSelected => SelectedType == AccountType.Microsoft;
    public bool IsElyBySelected => SelectedType == AccountType.ElyBy;
    public bool IsCustomAuthlibSelected => SelectedType == AccountType.CustomAuthlib;
    public bool IsMicrosoftBrowserFlow => !UseMicrosoftDeviceFlow;
    public bool IsElyDirectFlow => !UseElyOAuthFlow;

    public string ProviderDescription => _authService.GetProvider(SelectedType).Description;

    public string SubmitButtonText => SelectedType switch
    {
        AccountType.Offline => "Создать офлайн-аккаунт",
        AccountType.Microsoft when UseMicrosoftDeviceFlow => "Запросить код Microsoft",
        AccountType.Microsoft => "Войти через Microsoft",
        AccountType.ElyBy => "Войти в Ely.by",
        AccountType.CustomAuthlib => "Войти на Authlib-сервер",
        _ => "Войти"
    };

    public AddAccountDialogViewModel(IAuthService authService)
    {
        _authService = authService;
        MicrosoftCustomClientId = EnvConfig.Get("DL_MS_CLIENT_ID");
        ElyOAuthClientId = EnvConfig.Get("DL_ELYBY_CLIENT_ID");
        ElyOAuthClientSecret = EnvConfig.Get("DL_ELYBY_CLIENT_SECRET");
    }

    partial void OnUsernameChanged(string value)
    {
        HasUsernameError = false;
        UsernameErrorText = string.Empty;
    }

    partial void OnPasswordChanged(string value)
    {
        HasPasswordError = false;
        PasswordErrorText = string.Empty;
    }

    partial void OnCustomServerUrlChanged(string value)
    {
        HasServerUrlError = false;
        ServerUrlErrorText = string.Empty;
    }

    partial void OnMicrosoftAuthCodeChanged(string value)
    {
        HasMicrosoftCodeError = false;
        MicrosoftCodeErrorText = string.Empty;
    }

    private void ClearValidationErrors()
    {
        HasUsernameError = false;
        UsernameErrorText = string.Empty;
        HasPasswordError = false;
        PasswordErrorText = string.Empty;
        HasServerUrlError = false;
        ServerUrlErrorText = string.Empty;
        HasMicrosoftCodeError = false;
        MicrosoftCodeErrorText = string.Empty;
    }

    private bool ValidateInputs()
    {
        ClearValidationErrors();
        bool valid = true;

        switch (SelectedType)
        {
            case AccountType.Offline:
                var nick = Username?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(nick))
                {
                    HasUsernameError = true;
                    UsernameErrorText = "Введите игровой никнейм.";
                    valid = false;
                }
                else if (!OfflineNickRegex.IsMatch(nick))
                {
                    HasUsernameError = true;
                    UsernameErrorText = "Допустимо 3–16 символов: латиница A-Z, цифры 0-9 и _.";
                    valid = false;
                }
                break;

            case AccountType.Microsoft:
                if (!UseMicrosoftDeviceFlow && string.IsNullOrWhiteSpace(MicrosoftAuthCode))
                {
                    HasMicrosoftCodeError = true;
                    MicrosoftCodeErrorText = "Сначала войдите в браузере и вставьте ссылку ?code=... или код.";
                    valid = false;
                }
                break;

            case AccountType.ElyBy:
                if (!UseElyOAuthFlow)
                {
                    if (string.IsNullOrWhiteSpace(Username))
                    {
                        HasUsernameError = true;
                        UsernameErrorText = "Укажите никнейм или Email от Ely.by.";
                        valid = false;
                    }
                    if (string.IsNullOrWhiteSpace(Password))
                    {
                        HasPasswordError = true;
                        PasswordErrorText = "Введите пароль аккаунта Ely.by.";
                        valid = false;
                    }
                }
                break;

            case AccountType.CustomAuthlib:
                if (!Uri.TryCreate(CustomServerUrl?.Trim(), UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    HasServerUrlError = true;
                    ServerUrlErrorText = "Укажите корректный URL сервера (например, https://auth.myserver.com).";
                    valid = false;
                }
                if (string.IsNullOrWhiteSpace(Username))
                {
                    HasUsernameError = true;
                    UsernameErrorText = "Введите логин на Authlib-сервере.";
                    valid = false;
                }
                if (string.IsNullOrWhiteSpace(Password))
                {
                    HasPasswordError = true;
                    PasswordErrorText = "Введите пароль.";
                    valid = false;
                }
                break;
        }

        return valid;
    }

    [RelayCommand]
    private void SelectType(string typeName)
    {
        if (IsBusy) return;
        if (Enum.TryParse<AccountType>(typeName, ignoreCase: true, out var parsed))
        {
            SelectedType = parsed;
            ErrorMessage = string.Empty;
            StatusMessage = string.Empty;
            ShowTwoFactorField = false;
            HasDeviceCodePrompt = false;
            ClearValidationErrors();
        }
    }

    [RelayCommand]
    private void OpenMicrosoftBrowserLogin()
    {
        try
        {
            var url = MicrosoftAuthProvider.BuildNativeAuthorizeUrl();
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            StatusMessage = "Войдите в Microsoft в открывшемся браузере и скопируйте ссылку из адресной строки (содержащую ?code=...).";
            ErrorMessage = string.Empty;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Не удалось открыть браузер: {ex.Message}";
        }
    }

    [RelayCommand]
    private void OpenDeviceVerificationUrl()
    {
        if (string.IsNullOrWhiteSpace(DeviceVerificationUrl)) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = DeviceVerificationUrl, UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (IsBusy) return;

        ErrorMessage = string.Empty;
        if (!ValidateInputs())
            return;

        StatusMessage = SelectedType == AccountType.Microsoft
            ? "Выполняется цепочка Microsoft → Xbox Live (XBL) → XSTS → Minecraft..."
            : "Выполняется авторизация...";
        IsBusy = true;

        _authCts?.Cancel();
        _authCts = new CancellationTokenSource();

        try
        {
            var credentials = new AuthCredentials
            {
                Username = Username,
                Password = Password,
                TwoFactorCode = TwoFactorCode,
                AuthServerUrl = CustomServerUrl,
                AuthorizationCode = MicrosoftAuthCode,
                UseDeviceCodeFlow = SelectedType == AccountType.Microsoft ? UseMicrosoftDeviceFlow : UseElyOAuthFlow,
                OAuthClientId = SelectedType == AccountType.Microsoft ? MicrosoftCustomClientId : ElyOAuthClientId,
                OAuthClientSecret = ElyOAuthClientSecret,
                OnDeviceCodeReady = prompt => Dispatcher.UIThread.Post(() =>
                {
                    DeviceUserCode = prompt.UserCode;
                    DeviceVerificationUrl = prompt.VerificationUri;
                    HasDeviceCodePrompt = true;
                    StatusMessage = $"Введите код {prompt.UserCode} на {prompt.VerificationUri} — ждём подтверждения...";
                })
            };

            var result = await _authService.SignInAsync(SelectedType, credentials, _authCts.Token);
            if (result.Success && result.Account is not null)
            {
                StatusMessage = $"Успешный вход: {result.Account.Username}!";
                AuthenticationSucceeded?.Invoke(this, result.Account);
                RequestClose?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                ErrorMessage = result.ErrorMessage ?? "Не удалось выполнить авторизацию.";
                StatusMessage = string.Empty;
                if (result.RequiresTwoFactor)
                    ShowTwoFactorField = true;
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Непредвиденная ошибка: {ex.Message}";
            StatusMessage = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        _authCts?.Cancel();
        RequestClose?.Invoke(this, EventArgs.Empty);
    }

    public void CancelPending() => _authCts?.Cancel();
}
