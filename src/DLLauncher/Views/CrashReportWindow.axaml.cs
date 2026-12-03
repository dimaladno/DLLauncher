using System;
using System.Diagnostics;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace DLLauncher.Views;

public partial class CrashReportWindow : Window
{
    private readonly string _logsDir;
    private readonly string _detailsText;

    public CrashReportWindow() : this("Неизвестная ошибка", string.Empty)
    {
    }

    public CrashReportWindow(string detailsText, string logsDir)
    {
        InitializeComponent();
        _detailsText = detailsText;
        _logsDir = logsDir;
        ErrorDetailsBox.Text = detailsText;
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard is not null)
                await Clipboard.SetTextAsync(_detailsText);
        }
        catch { /* ignore */ }
    }

    private void OnOpenLogsClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_logsDir))
            {
                Directory.CreateDirectory(_logsDir);
                Process.Start(new ProcessStartInfo { FileName = _logsDir, UseShellExecute = true });
            }
        }
        catch { /* ignore */ }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
