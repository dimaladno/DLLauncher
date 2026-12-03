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
}
