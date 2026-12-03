using CommunityToolkit.Mvvm.ComponentModel;

namespace DLLauncher.ViewModels;

public sealed partial class SplashViewModel : ViewModelBase
{
    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string _statusMessage = "Инициализация орбитальных систем...";

    public string BrandTag => "DL";
    public string AppTitle => "DL Launcher";
    public string AuthorSubtitle => "by dimaladno";
    public string VersionTag => "v1.0.0";
}
