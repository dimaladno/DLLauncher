using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DLLauncher.ViewModels;

namespace DLLauncher.Views;

public partial class SkinManagerDialog : Window
{
    public SkinManagerDialog()
    {
        InitializeComponent();
    }

    public SkinManagerDialog(SkinManagerViewModel vm) : this()
    {
        DataContext = vm;
        vm.RequestClose += (_, _) => Close();
        Opened += async (_, _) => await vm.LoadSkinAsync();
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private async void OnBrowseSkinPngClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SkinManagerViewModel vm) return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Выберите PNG-файл скина Minecraft (64×64 или 64×32)",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("PNG-скин Minecraft") { Patterns = ["*.png"] }
            ]
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            await vm.StageLocalPngFileAsync(path);
    }
}
