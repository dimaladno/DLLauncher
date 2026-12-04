using System;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using DLLauncher.Services;
using DLLauncher.Services.Interfaces;
using DLLauncher.ViewModels;

namespace DLLauncher.Views;

public partial class MainWindow : Window
{
    private readonly ISettingsService? _settings;
    private MainWindowViewModel? _vm;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateSlidingNavIndicator();
        SizeChanged += (_, _) => UpdateSlidingNavIndicator();
        DataContextChanged += OnMainDataContextChanged;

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

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != WindowStateProperty) return;

        if (WindowState == WindowState.Minimized)
        {
            PerformanceGovernor.SetSuspended(true);
            // Always remain visible on the Windows taskbar when minimized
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

    private void OnMainDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
            _vm.PropertyChanged -= OnVmPropertyChanged;

        _vm = DataContext as MainWindowViewModel;
        if (_vm is not null)
        {
            _vm.PropertyChanged += OnVmPropertyChanged;
            Dispatcher.UIThread.Post(UpdateSlidingNavIndicator, DispatcherPriority.Loaded);
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.ActiveSection))
            Dispatcher.UIThread.Post(UpdateSlidingNavIndicator, DispatcherPriority.Render);
    }

    private void UpdateSlidingNavIndicator()
    {
        if (_vm is null || SidebarNavHost is null || SlidingNavIndicator is null)
            return;

        Button? activeBtn = _vm.ActiveSection switch
        {
            NavSection.Play => NavBtnPlay,
            NavSection.Mods => NavBtnMods,
            NavSection.Skins => NavBtnSkins,
            NavSection.Accounts => NavBtnAccounts,
            NavSection.Settings => NavBtnSettings,
            NavSection.Logs => NavBtnSettings,
            _ => NavBtnPlay
        };

        if (activeBtn is null || activeBtn.Bounds.Height <= 0)
            return;

        var offset = activeBtn.TranslatePoint(new Point(0, (activeBtn.Bounds.Height - SlidingNavIndicator.Height) * 0.5), SidebarNavHost);
        if (offset.HasValue)
        {
            SlidingNavIndicator.RenderTransform = TransformOperations.Parse(
                $"translateY({offset.Value.Y.ToString("F1", CultureInfo.InvariantCulture)}px)");
        }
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
