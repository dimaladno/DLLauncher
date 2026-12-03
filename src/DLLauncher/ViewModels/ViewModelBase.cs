using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using DLLauncher.Services;

namespace DLLauncher.ViewModels;

public abstract partial class ViewModelBase : ObservableObject
{
    public LocalizationService Loc => LocalizationService.Instance;

    public virtual Task OnNavigatedToAsync() => Task.CompletedTask;
}
