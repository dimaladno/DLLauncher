using System;
using System.Diagnostics;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DLLauncher.Services.Security;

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
        _detailsText = SensitiveDataRedactor.Redact(detailsText);
        _logsDir = logsDir;
        ErrorDetailsBox.Text = _detailsText;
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
                // Open logs safely
                UrlSecurityGuard.SafeOpenDirectory(_logsDir);
            }
        }
        catch { /* ignore */ }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
