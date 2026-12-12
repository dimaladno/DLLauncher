using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DLLauncher.ViewModels;

namespace DLLauncher.Views;

public partial class PlayView : UserControl
{
    private bool _suppressVersionFlyoutClose;
    private bool _isAutoSpinning;

    public PlayView()
    {
        InitializeComponent();

        PlayCtaButton.AddHandler(
            InputElement.PointerPressedEvent,
            (_, e) => PlayRippleOverlay.TriggerRipple(e.GetPosition(PlayCtaButton)),
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble,
            handledEventsToo: true);

        PlayCtaButton.PointerEntered += (_, _) => PlayRippleOverlay.IsHovered = true;
        PlayCtaButton.PointerExited += (_, _) => PlayRippleOverlay.IsHovered = false;
    }

    private void OnProfileFlyoutCloseClick(object? sender, RoutedEventArgs e)
    {
        Dispatcher.UIThread.Post(() => ProfileMenuBtn.Flyout?.Hide(), DispatcherPriority.Background);
    }

    private void OnLoaderFlyoutCloseClick(object? sender, RoutedEventArgs e)
    {
        Dispatcher.UIThread.Post(() => LoaderPickerBtn.Flyout?.Hide(), DispatcherPriority.Background);
    }

    private void OnOptionsFlyoutCloseClick(object? sender, RoutedEventArgs e)
    {
        Dispatcher.UIThread.Post(() => ProfileOptionsBtn.Flyout?.Hide(), DispatcherPriority.Background);
    }

    private void OnVersionFlyoutOpened(object? sender, EventArgs e)
    {
        _suppressVersionFlyoutClose = true;
        Dispatcher.UIThread.Post(() =>
        {
            VersionSearchBox.Focus();
            if (VersionListBox.SelectedItem is not null)
                VersionListBox.ScrollIntoView(VersionListBox.SelectedItem);
            _suppressVersionFlyoutClose = false;
        }, DispatcherPriority.Input);
    }

    private void OnVersionFlyoutClosed(object? sender, EventArgs e)
    {
        if (DataContext is PlayViewModel vm && !string.IsNullOrEmpty(vm.SearchQuery))
        {
            vm.SearchQuery = string.Empty;
        }
    }

    private void OnVersionSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            VersionPickerBtn.Flyout?.Hide();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && DataContext is PlayViewModel vm && vm.FilteredVersions.Count > 0)
        {
            vm.SelectedVersionEntry = vm.FilteredVersions[0];
            Dispatcher.UIThread.Post(() => VersionPickerBtn.Flyout?.Hide(), DispatcherPriority.Background);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down && VersionListBox.ItemCount > 0)
        {
            VersionListBox.Focus();
            if (VersionListBox.SelectedIndex < 0)
                VersionListBox.SelectedIndex = 0;
            e.Handled = true;
        }
    }

    private void OnVersionListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressVersionFlyoutClose || VersionPickerBtn.Flyout?.IsOpen != true)
            return;

        if (e.AddedItems.Count > 0)
        {
            Dispatcher.UIThread.Post(() => VersionPickerBtn.Flyout?.Hide(), DispatcherPriority.Background);
        }
    }

    private void OnVersionListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_suppressVersionFlyoutClose || VersionPickerBtn.Flyout?.IsOpen != true)
            return;

        if (e.Source is Visual v && v.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
        {
            Dispatcher.UIThread.Post(() => VersionPickerBtn.Flyout?.Hide(), DispatcherPriority.Background);
        }
    }

    private void OnToggleSpinClick(object? sender, RoutedEventArgs e)
    {
        _isAutoSpinning = !_isAutoSpinning;
        HeroSkin3D.SetCameraAngle(-0.38, -0.14, autoRotate: _isAutoSpinning);
        CamSpinBtn.Classes.Set("active", _isAutoSpinning);
    }
}