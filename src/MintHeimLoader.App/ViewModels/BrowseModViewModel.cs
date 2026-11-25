using System;
using System.Linq;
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
    public string Rating => $"★ {Package.RatingScore:N0}";
    public string Downloads => $"{Compact(Package.TotalDownloads)} downloads";
    public string Updated => Package.DateUpdated == default ? "" : $"updated {Package.DateUpdated:yyyy-MM-dd}";
    public string Categories => string.Join(" · ", Package.Categories.Take(3));
    public bool HasCategories => Package.Categories.Count > 0;
    public bool IsDeprecated => Package.IsDeprecated;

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

    [RelayCommand]
    private void FilterByAuthor() => _owner.FilterByAuthor(Package.Owner);

    private static string Compact(long n) => n switch
    {
        >= 1_000_000 => $"{n / 1_000_000.0:0.#}M",
        >= 1_000 => $"{n / 1_000.0:0.#}k",
        _ => n.ToString(),
    };
}
