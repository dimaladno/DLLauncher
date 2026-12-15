using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DLLauncher.ViewModels;

namespace DLLauncher.Views;

public partial class ModsView : UserControl
{
    private static readonly FilePickerFileType DlPackExportFileType = new("DL Launcher Modpack (.dlpack)")
    {
        Patterns = ["*.dlpack"],
        MimeTypes = ["application/zip"]
    };

    private static readonly FilePickerFileType DlPackImportFileType = new("DL Launcher / Modrinth Modpack (.dlpack, .mrpack)")
    {
        Patterns = ["*.dlpack", "*.mrpack"],
        MimeTypes = ["application/zip"]
    };

    public ModsView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private async void OnExportDlPackClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ModsViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is not { CanSave: true } sp) return;

        var safeName = string.Join("_", (vm.ActiveProfile?.Name ?? "modpack").Split(System.IO.Path.GetInvalidFileNameChars()));
        var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Экспорт модпака в один файл .dlpack",
            SuggestedFileName = $"{safeName}.dlpack",
            DefaultExtension = "dlpack",
            FileTypeChoices = [DlPackExportFileType]
        });

        var localPath = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(localPath))
            await vm.ExportDlPackToPathAsync(localPath);
    }

    private async void OnImportDlPackClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ModsViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is not { CanOpen: true } sp) return;

        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Выберите файл модпака .dlpack или .mrpack",
            AllowMultiple = false,
            FileTypeFilter = [DlPackImportFileType]
        });

        var localPath = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(localPath))
            await vm.ImportDlPackFromPathAsync(localPath);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(DataFormats.Files)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not ModsViewModel vm) return;
        var files = e.Data.GetFiles();
        if (files is null) return;

        var localPaths = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .ToList();

        if (localPaths.Count > 0)
            await vm.HandleDroppedFilesAsync(localPaths);
    }

    private void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is ModsViewModel vm)
        {
            e.Handled = true;
            _ = vm.SearchOnlineModsCommand.ExecuteAsync(null);
        }
    }
}