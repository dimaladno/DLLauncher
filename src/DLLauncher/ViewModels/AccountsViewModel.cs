using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DLLauncher.Models;
using DLLauncher.Services;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.ViewModels;

public sealed partial class AccountsViewModel : ViewModelBase
{
    public AccountStateStore Store { get; }

    private readonly IDialogService _dialogs;
    private readonly Action<string, string, WarningSeverity> _notify;
    private readonly Action _navigateToSkins;

    public ObservableCollection<AccountItemState> FilteredAccounts { get; } = [];

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsFilterMicrosoft))]
    [NotifyPropertyChangedFor(nameof(IsFilterElyBy))]
    [NotifyPropertyChangedFor(nameof(IsFilterAuthlib))]
    [NotifyPropertyChangedFor(nameof(IsFilterOffline))]
    private string _typeFilter = "All";

    public bool IsFilterAll => TypeFilter == "All";
    public bool IsFilterMicrosoft => TypeFilter == "Microsoft";
    public bool IsFilterElyBy => TypeFilter == "ElyBy";
    public bool IsFilterAuthlib => TypeFilter == "CustomAuthlib";
    public bool IsFilterOffline => TypeFilter == "Offline";

    public AccountsViewModel(
        AccountStateStore store,
        IDialogService dialogs,
        Action<string, string, WarningSeverity> notify,
        Action navigateToSkins)
    {
        Store = store;
        _dialogs = dialogs;
        _notify = notify;
        _navigateToSkins = navigateToSkins;

        Store.Accounts.CollectionChanged += OnStoreAccountsChanged;
        ApplyFilter();
    }

    private void OnStoreAccountsChanged(object? sender, NotifyCollectionChangedEventArgs e) => ApplyFilter();

    public override async Task OnNavigatedToAsync()
    {
        if (Store.Accounts.Count == 0)
            await Store.InitializeAsync();
        else
            ApplyFilter();
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    [RelayCommand]
    private void SetFilter(string filter)
    {
        TypeFilter = filter;
        ApplyFilter();
    }

    [RelayCommand]
    private async Task AddAccountAsync()
    {
        var added = await _dialogs.ShowAddAccountDialogAsync();
        if (added is not null)
        {
            await Store.RegisterAddedAccountAsync(added);
            ApplyFilter();
        }
    }

    [RelayCommand]
    private async Task SelectAccountAsync(AccountItemState? item)
    {
        if (item is null) return;
        await Store.SwitchAccountAsync(item);
    }

    [RelayCommand]
    private async Task OpenSkinForAccountAsync(AccountItemState? item)
    {
        if (item is null) return;
        await Store.SwitchAccountAsync(item);
        await _dialogs.ShowSkinManagerDialogAsync(item.Profile);
        await Store.RefreshSkinAsync(item, forceRefresh: false);
    }

    [RelayCommand]
    private void OpenSkinsSection() => _navigateToSkins();

    [RelayCommand]
    private async Task RefreshAccountAsync(AccountItemState? item)
    {
        if (item is null) return;
        await Store.RefreshSessionAsync(item);
    }

    [RelayCommand]
    private async Task DeleteAccountAsync(AccountItemState? item)
    {
        if (item is null) return;
        await Store.DeleteAccountAsync(item);
        ApplyFilter();
    }

    [RelayCommand]
    private async Task ReloadAccountsAsync()
    {
        await Store.InitializeAsync();
        ApplyFilter();
    }

    [RelayCommand]
    private void DismissGlobalError() => Store.ClearGlobalError();

    private void ApplyFilter()
    {
        var query = SearchQuery?.Trim() ?? string.Empty;
        var items = Store.Accounts.Where(a =>
        {
            var typeOk = TypeFilter switch
            {
                "Microsoft" => a.Type == AccountType.Microsoft,
                "ElyBy" => a.Type == AccountType.ElyBy,
                "CustomAuthlib" => a.Type == AccountType.CustomAuthlib,
                "Offline" => a.Type == AccountType.Offline,
                _ => true
            };

            if (!typeOk) return false;
            return string.IsNullOrEmpty(query) ||
                   a.Username.Contains(query, StringComparison.OrdinalIgnoreCase);
        }).ToList();

        FilteredAccounts.Clear();
        foreach (var item in items)
            FilteredAccounts.Add(item);
    }
}
