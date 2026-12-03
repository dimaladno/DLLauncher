using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using DLLauncher.Models;
using DLLauncher.Services.Interfaces;
using DLLauncher.ViewModels;

namespace DLLauncher.Views;

/// <summary>
/// Presents Avalonia modal dialogs owned by MainWindow without coupling ViewModels to Views.
/// </summary>
public sealed class DialogService : IDialogService
{
    private readonly IAuthService _authService;
    private readonly ISkinService _skinService;
    private Window? _owner;

    public DialogService(IAuthService authService, ISkinService skinService)
    {
        _authService = authService;
        _skinService = skinService;
    }

    public void AttachOwner(Window owner) => _owner = owner;

    public async Task<AccountProfile?> ShowAddAccountDialogAsync()
    {
        var vm = new AddAccountDialogViewModel(_authService);
        var dialog = new AddAccountDialog(vm);

        if (_owner is not null)
            return await dialog.ShowDialog<AccountProfile?>(_owner);

        var tcs = new TaskCompletionSource<AccountProfile?>();
        dialog.Closed += (_, _) => tcs.TrySetResult(dialog.CreatedAccount);
        dialog.Show();
        return await tcs.Task;
    }

    public async Task ShowSkinManagerDialogAsync(AccountProfile account)
    {
        var vm = new SkinManagerViewModel(_skinService, account);
        var dialog = new SkinManagerDialog(vm);

        if (_owner is not null)
        {
            await dialog.ShowDialog(_owner);
            return;
        }

        var tcs = new TaskCompletionSource();
        dialog.Closed += (_, _) => tcs.TrySetResult();
        dialog.Show();
        await tcs.Task;
    }
}
