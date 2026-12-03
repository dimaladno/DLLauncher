using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;

namespace DLLauncher.Controls;

public partial class AccountCard : UserControl
{
    public static readonly StyledProperty<ICommand?> SelectCommandProperty =
        AvaloniaProperty.Register<AccountCard, ICommand?>(nameof(SelectCommand));

    public static readonly StyledProperty<ICommand?> SkinCommandProperty =
        AvaloniaProperty.Register<AccountCard, ICommand?>(nameof(SkinCommand));

    public static readonly StyledProperty<ICommand?> RefreshCommandProperty =
        AvaloniaProperty.Register<AccountCard, ICommand?>(nameof(RefreshCommand));

    public static readonly StyledProperty<ICommand?> DeleteCommandProperty =
        AvaloniaProperty.Register<AccountCard, ICommand?>(nameof(DeleteCommand));

    public ICommand? SelectCommand
    {
        get => GetValue(SelectCommandProperty);
        set => SetValue(SelectCommandProperty, value);
    }

    public ICommand? SkinCommand
    {
        get => GetValue(SkinCommandProperty);
        set => SetValue(SkinCommandProperty, value);
    }

    public ICommand? RefreshCommand
    {
        get => GetValue(RefreshCommandProperty);
        set => SetValue(RefreshCommandProperty, value);
    }

    public ICommand? DeleteCommand
    {
        get => GetValue(DeleteCommandProperty);
        set => SetValue(DeleteCommandProperty, value);
    }

    public AccountCard()
    {
        InitializeComponent();
    }
}
