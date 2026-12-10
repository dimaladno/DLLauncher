using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DLLauncher.Services;
using DLLauncher.Services.Interfaces;
using DLLauncher.ViewModels;

namespace DLLauncher.Views;

public partial class MainWindow : Window
{
    private readonly ISettingsService? _settings;

    public MainWindow()
    {
        InitializeComponent();

        Activated += (_, _) =>
        {
            PerformanceGovernor.SetSuspended(false);
            PerformanceGovernor.SetBackgroundThrottled(false);
        };
        Deactivated += (_, _) => PerformanceGovernor.SetBackgroundThrottled(true);
        PropertyChanged += OnWindowPropertyChanged;
    }

    public MainWindow(IThemeService themeService, ISettingsService? settings = null) : this()
    {
        _settings = settings;
        CosmicBg.AttachThemeService(themeService);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (DataContext is not MainWindowViewModel vm) return;

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);

        if (e.Key == Key.Escape && vm.IsUpdateModalOpen)
        {
            vm.DismissUpdateModal();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && vm.IsCommandPaletteOpen)
        {
            vm.CloseCommandPalette();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.K)
        {
            vm.ToggleCommandPalette();
            if (vm.IsCommandPaletteOpen)
                Dispatcher.UIThread.Post(() => CommandPaletteInput.Focus(), DispatcherPriority.Input);
            e.Handled = true;
            return;
        }

        if (vm.IsCommandPaletteOpen)
        {
            if (e.Key == Key.Down)
            {
                vm.MoveQuickItemSelection(1);
                if (vm.SelectedQuickItem is not null)
                    CommandPaletteList.ScrollIntoView(vm.SelectedQuickItem);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Up)
            {
                vm.MoveQuickItemSelection(-1);
                if (vm.SelectedQuickItem is not null)
                    CommandPaletteList.ScrollIntoView(vm.SelectedQuickItem);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter)
            {
                var target = vm.SelectedQuickItem ?? (vm.FilteredQuickItems.Count > 0 ? vm.FilteredQuickItems[0] : null);
                if (target is not null)
                    _ = vm.ExecuteQuickItemCommand.ExecuteAsync(target);
                e.Handled = true;
            }
            return;
        }

        // Never hijack typing inside TextBox fields for global F5/Ctrl+Enter launch
        var focusedInTextBox = FocusManager?.GetFocusedElement() is TextBox
            || (e.Source is Visual srcV && srcV.FindAncestorOfType<TextBox>(includeSelf: true) is not null);

        if (!focusedInTextBox && ((ctrl && e.Key == Key.Enter) || e.Key == Key.F5))
        {
            if (!vm.PlayVm.IsLaunching)
                _ = vm.PlayVm.PlayOrStopCommand.ExecuteAsync(null);
            e.Handled = true;
            return;
        }

        if (!ctrl) return;

        string? navTarget = e.Key switch
        {
            Key.D1 => "Play",
            Key.D2 => "Mods",
            Key.D3 => "Skins",
            Key.D4 => "Accounts",
            Key.D5 or Key.OemComma => "Settings",
            Key.D6 => "Logs",
            _ => null
        };

        if (navTarget is not null)
        {
            _ = vm.NavigateCommand.ExecuteAsync(navTarget);
            e.Handled = true;
        }
    }

    private void OnAccountFlyoutCloseClick(object? sender, RoutedEventArgs e)
    {
        Dispatcher.UIThread.Post(() => AccountMenuBtn.Flyout?.Hide(), DispatcherPriority.Background);
    }

    private void OnAppearanceFlyoutCloseClick(object? sender, RoutedEventArgs e)
    {
        Dispatcher.UIThread.Post(() => AppearanceMenuBtn.Flyout?.Hide(), DispatcherPriority.Background);
    }

    private void OnNotificationsFlyoutOpened(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.MarkNotificationsReadCommand.Execute(null);
    }

    private void OnPaletteBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.CloseCommandPalette();
    }

    private void OnUpdateBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && !vm.IsDownloadingUpdate)
            vm.DismissUpdateModal();
    }

    private void OnPaletteCardPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnPaletteListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (e.Source is Visual v && v.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is QuickSearchItem item)
        {
            _ = vm.ExecuteQuickItemCommand.ExecuteAsync(item);
            e.Handled = true;
        }
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != WindowStateProperty) return;

        if (WindowState == WindowState.Minimized)
        {
            PerformanceGovernor.SetSuspended(true);
            if (_settings?.Config.Launcher.MinimizeToTray == true)
            {
                Hide();
            }
        }
        else
        {
            PerformanceGovernor.SetSuspended(false);
            PerformanceGovernor.SetBackgroundThrottled(false);
        }
    }

    public void RestoreFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        PerformanceGovernor.SetSuspended(false);
        PerformanceGovernor.SetBackgroundThrottled(false);
        Activate();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        CosmicBg.UpdatePointerPosition(e.GetPosition(this), Bounds.Size);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        CosmicBg.ClearPointerPosition();
    }

    private void OnTopBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        // Never hijack clicks originating from top-bar buttons or flyout triggers
        if (e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) is not null)
            return;

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            return;
        }

        BeginMoveDrag(e);
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
