using System;
using Avalonia.Controls;
using Avalonia.Input;
using DLLauncher.Models;
using DLLauncher.ViewModels;

namespace DLLauncher.Views;

public partial class AddAccountDialog : Window
{
    public AccountProfile? CreatedAccount { get; private set; }

    public AddAccountDialog()
    {
        InitializeComponent();
    }

    public AddAccountDialog(AddAccountDialogViewModel vm) : this()
    {
        DataContext = vm;
        vm.AuthenticationSucceeded += (_, account) => CreatedAccount = account;
        vm.RequestClose += (_, _) => Close(CreatedAccount);
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (DataContext is AddAccountDialogViewModel vm)
            vm.CancelPending();
        base.OnClosing(e);
    }
}
