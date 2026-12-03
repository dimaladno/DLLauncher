using System;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using DLLauncher.ViewModels;
using DLLauncher.Views;

namespace DLLauncher;

/// <summary>
/// Trimming-safe explicit ViewLocator mapping ViewModels to Views without reflection.
/// </summary>
public sealed class ViewLocator : IDataTemplate
{
    public Control? Build(object? param)
    {
        return param switch
        {
            PlayViewModel => new PlayView(),
            AccountsViewModel => new AccountsView(),
            ModsViewModel => new ModsView(),
            SkinsViewModel => new SkinsView(),
            ServerViewModel => new ServerView(),
            LogsViewModel => new LogsView(),
            SettingsViewModel => new SettingsView(),
            null => null,
            _ => new TextBlock { Text = $"View not registered for {param.GetType().Name}" }
        };
    }

    public bool Match(object? data) => data is ViewModelBase;
}
