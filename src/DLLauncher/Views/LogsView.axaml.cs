using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DLLauncher.ViewModels;

namespace DLLauncher.Views;

public partial class LogsView : UserControl
{
    public LogsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is LogsViewModel vm)
        {
            vm.LogTextUpdated += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (vm.AutoScroll)
                    LogScroller.ScrollToEnd();
            });
        }
    }

    private async void OnCopyLogsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LogsViewModel vm) return;
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard is not null)
                await top.Clipboard.SetTextAsync(vm.GetAllFormattedText());
        }
        catch { /* ignore */ }
    }
}
