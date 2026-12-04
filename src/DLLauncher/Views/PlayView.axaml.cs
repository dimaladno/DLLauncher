using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace DLLauncher.Views;

public partial class PlayView : UserControl
{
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

    private void OnSkinViewFrontClick(object? sender, RoutedEventArgs e)
        => HeroSkin3D.SetCameraAngle(0.0, 0.04, autoRotate: false);

    private void OnSkinViewBackClick(object? sender, RoutedEventArgs e)
        => HeroSkin3D.SetCameraAngle(Math.PI, 0.05, autoRotate: false);

    private void OnSkinViewSpinClick(object? sender, RoutedEventArgs e)
        => HeroSkin3D.SetCameraAngle(-0.42, 0.08, autoRotate: true);
}
