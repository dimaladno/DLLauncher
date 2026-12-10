using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DLLauncher.Services.Interfaces;
using DLLauncher.ViewModels;

namespace DLLauncher.Views;

public partial class OnboardingWindow : Window
{
    public OnboardingWindow()
    {
        InitializeComponent();
    }

    public OnboardingWindow(IThemeService themeService, OnboardingViewModel vm) : this()
    {
        DataContext = vm;
        SetupBg.AttachThemeService(themeService);
        vm.Completed += (_, _) => Close();
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private async void OnBrowseDirClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not OnboardingViewModel vm) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Выберите папку установки игры",
            AllowMultiple = false
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            vm.GameDirectory = path;
    }
}
