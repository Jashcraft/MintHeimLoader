using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MintHeimLoader.Core.Thunderstore;

namespace MintHeimLoader.App.ViewModels;

public partial class BrowseModViewModel : ViewModelBase
{
    private readonly MainViewModel _owner;

    public BrowseModViewModel(MainViewModel owner, ModPackage package, bool isInstalled)
    {
        _owner = owner;
        Package = package;
        IsInstalled = isInstalled;
    }

    public ModPackage Package { get; }

    public string Name => Package.Name.Replace('_', ' ');
    public string Owner => Package.Owner;
    public string Version => Package.Latest.Version.ToString();
    public string Description => Package.Description;
    public string Rating => $"★ {Package.RatingScore}";
    public string Size => Package.Latest.FileSize switch
    {
        < 1024 * 1024 => $"{Package.Latest.FileSize / 1024.0:0} KB",
        var b => $"{b / 1024.0 / 1024.0:0.0} MB",
    };

    public bool IsInstalled { get; }
    public bool CanInstall => !IsInstalled;
    public string ButtonText => IsInstalled ? "Installed" : "Install";

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private Task Install() => _owner.InstallAsync(Package);
}
