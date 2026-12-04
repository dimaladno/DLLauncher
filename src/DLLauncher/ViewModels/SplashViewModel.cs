using CommunityToolkit.Mvvm.ComponentModel;

namespace DLLauncher.ViewModels;

public sealed partial class SplashViewModel : ViewModelBase
{
    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string _statusMessage = "Подготовка интерфейса...";

    public string BrandTag => "DL✦";
    public string AppTitle => "DL Launcher";
    public string AuthorSubtitle => "by dimaladno";
    public string VersionTag => "v2.0.0";
}
