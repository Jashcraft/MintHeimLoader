using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MintHeimLoader.App.Services;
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
        _ = LoadIconAsync();
    }

    public ModPackage Package { get; }

    public string Name => Package.Name.Replace('_', ' ');
    public string Owner => Package.Owner;
    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";
    public string Description => Package.Description;

    /// <summary>Hexium mods say so up front; Thunderstore is the default and needs no label.</summary>
    public string Meta => Package.Source == ModSource.Hexium ? "Hexium  ·  " + ModFormat.Meta(Package) : ModFormat.Meta(Package);
    public bool IsDeprecated => Package.IsDeprecated;
    public string DeprecatedTag => Package.IsDeprecated ? "  deprecated" : "";

    public bool IsInstalled { get; }
    public bool CanInstall => !IsInstalled;
    public string ButtonText => IsInstalled ? "Installed" : "Install";

    /// <summary>Null until the icon has downloaded; the row shows the mod's initial meanwhile.</summary>
    [ObservableProperty] private Bitmap? _icon;

    private async Task LoadIconAsync() => Icon = await ImageCache.LoadAsync(Package.IconUrl, 128);

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private Task Install() => _owner.InstallAsync(Package);

    [RelayCommand]
    private void FilterByAuthor() => _owner.FilterByAuthor(Package.Owner);
}
