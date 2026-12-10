using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DLLauncher.ViewModels;

namespace DLLauncher.Views;

public partial class SkinsView : UserControl
{
    public SkinsView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void SetActiveCam(Button activeBtn)
    {
        WardrobeCamFront.Classes.Set("active", ReferenceEquals(activeBtn, WardrobeCamFront));
        WardrobeCamBack.Classes.Set("active", ReferenceEquals(activeBtn, WardrobeCamBack));
        WardrobeCamSpin.Classes.Set("active", ReferenceEquals(activeBtn, WardrobeCamSpin));
    }

    private void OnWardrobeFrontClick(object? sender, RoutedEventArgs e)
    {
        WardrobeSkin3D.SetCameraAngle(-0.28, -0.06, autoRotate: false);
        SetActiveCam(WardrobeCamFront);
    }

    private void OnWardrobeBackClick(object? sender, RoutedEventArgs e)
    {
        WardrobeSkin3D.SetCameraAngle(Math.PI - 0.24, -0.06, autoRotate: false);
        SetActiveCam(WardrobeCamBack);
    }

    private void OnWardrobeSpinClick(object? sender, RoutedEventArgs e)
    {
        WardrobeSkin3D.SetCameraAngle(-0.34, -0.07, autoRotate: true);
        SetActiveCam(WardrobeCamSpin);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not SkinsViewModel vm) return;
        var files = e.Data.GetFiles();
        var png = files?.Select(f => f.TryGetLocalPath())
            .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && p.EndsWith(".png", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(png))
            await vm.ImportLocalPngAsync(png);
    }

    private async void OnPickSkinPngClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SkinsViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Выберите PNG-скин Minecraft (64×64 или 64×32)",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("PNG-скин") { Patterns = ["*.png"] }]
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            await vm.ImportLocalPngAsync(path);
    }
}
