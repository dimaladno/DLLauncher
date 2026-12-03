using Avalonia.Controls;
using Avalonia.Input;
using DLLauncher.ViewModels;

namespace DLLauncher.Views;

public partial class ServerView : UserControl
{
    public ServerView()
    {
        InitializeComponent();
    }

    private void OnCommandKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is ServerViewModel vm)
        {
            vm.SendCommandCommand.Execute(null);
            e.Handled = true;
        }
    }
}
