using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DLLauncher.ViewModels;

namespace DLLauncher.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnThemeDragOver);
        AddHandler(DragDrop.DropEvent, OnThemeDrop);
    }

    private void OnThemeDragOver(object? sender, DragEventArgs e)
    {
        if (e.Data.Contains(DataFormats.Files))
            e.DragEffects = DragDropEffects.Copy;
        else
            e.DragEffects = DragDropEffects.None;
    }

    private async void OnThemeDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var files = e.Data.GetFiles();
        if (files is null) return;

        foreach (var item in files)
        {
            var path = item.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                await vm.ImportThemeFromPathAsync(path);
            }
        }
    }

    private async void OnImportThemeClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Импорт темы оформления (.json / .dltheme.json)",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Темы DL Launcher (JSON)") { Patterns = ["*.dltheme.json", "*.json"] }
            ]
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            await vm.ImportThemeFromPathAsync(path);
    }

    private async void OnExportThemeClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        var suggestedName = vm.IsThemeEditorOpen
            ? $"{Services.ThemeValidator.SanitizeSlug(vm.EditorName)}.dltheme.json"
            : $"{(string.IsNullOrWhiteSpace(vm.SelectedCustomThemeId) ? vm.SelectedTheme.ToString().ToLowerInvariant() : vm.SelectedCustomThemeId)}.dltheme.json";

        if (suggestedName.StartsWith(".", StringComparison.Ordinal))
            suggestedName = "my-theme.dltheme.json";

        var saved = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Экспорт темы в JSON",
            SuggestedFileName = suggestedName,
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType("DL Launcher Theme JSON") { Patterns = ["*.dltheme.json", "*.json"] }
            ]
        });

        if (saved?.TryGetLocalPath() is { } path)
            await vm.ExportCurrentThemeToPathAsync(path);
    }

    private async void OnBrowseJavaClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Выберите исполняемый файл Java (javaw.exe / java)",
            AllowMultiple = false
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            vm.JavaPath = path;
    }

    private async void OnBrowseMinecraftDirClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Выберите папку .minecraft",
            AllowMultiple = false
        });

        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            vm.GameDirectory = path;
    }

    private async void OnExportSettingsBackupClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        var saved = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Экспорт резервной копии настроек DL Launcher",
            SuggestedFileName = $"dl-launcher-backup-{DateTime.Now:yyyyMMdd}.json",
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType("Резервная копия настроек (JSON)") { Patterns = ["*.json"] }
            ]
        });

        if (saved?.TryGetLocalPath() is { } path)
            await vm.ExportSettingsBackupAsync(path);
    }

    private async void OnImportSettingsBackupClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Восстановление настроек из резервной копии (.json)",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Резервная копия настроек (JSON)") { Patterns = ["*.json"] }
            ]
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            await vm.ImportSettingsBackupAsync(path);
    }
}
