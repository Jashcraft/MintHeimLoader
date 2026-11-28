using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MintHeimLoader.App.Services;
using MintHeimLoader.Core.Thunderstore;

namespace MintHeimLoader.App.ViewModels;

/// <summary>The side panel shown when a mod is clicked in Browse.</summary>
public partial class ModDetailViewModel : ViewModelBase
{
    private readonly MainViewModel _owner;

    public ModDetailViewModel(
        MainViewModel owner, ModPackage package, bool isInstalled, Bitmap? icon,
        Func<ModPackage, Task<string?>> loadReadme)
    {
        _owner = owner;
        Package = package;
        _isInstalled = isInstalled;
        _icon = icon;
        Dependencies = package.Latest.Dependencies
            .Select(d => $"{d.Name.Replace('_', ' ')} {d.Version}  ·  {d.Owner}").ToList();

        _ = LoadIconAsync();
        _ = LoadReadmeAsync(loadReadme);
    }

    public ModPackage Package { get; }

    public string Name => Package.Name.Replace('_', ' ');
    public string Owner => Package.Owner;
    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";
    public string Description => Package.Description;
    public string Meta => ModFormat.Meta(Package);
    public bool IsDeprecated => Package.IsDeprecated;

    public IReadOnlyList<string> Categories => Package.Categories;
    public bool HasCategories => Package.Categories.Count > 0;

    public IReadOnlyList<string> Dependencies { get; }
    public bool HasDependencies => Dependencies.Count > 0;
    public IReadOnlyList<string> Versions =>
        Package.Versions.OrderByDescending(v => v.Version).Take(8)
            .Select(v => $"v{v.Version}  ·  {ModFormat.Size(v.FileSize)}").ToList();

    public bool HasWebsite => Package.WebsiteUrl is not null && LinkOpener.IsWebUrl(Package.WebsiteUrl);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanInstall), nameof(ButtonText))]
    private bool _isInstalled;

    public bool CanInstall => !IsInstalled;
    public string ButtonText => IsInstalled ? "Installed" : "Install";

    [ObservableProperty] private Bitmap? _icon;
    [ObservableProperty] private string? _markdown;
    [ObservableProperty] private bool _isLoadingReadme = true;
    [ObservableProperty] private string _readmeMessage = "";

    public bool HasReadmeMessage => ReadmeMessage.Length > 0;
    partial void OnReadmeMessageChanged(string value) => OnPropertyChanged(nameof(HasReadmeMessage));

    private async Task LoadIconAsync()
    {
        // The row's 128px icon is already there; fetch a sharper copy for the larger header image.
        var sharp = await ImageCache.LoadAsync(Package.IconUrl, 256);
        if (sharp is not null) Icon = sharp;
    }

    private async Task LoadReadmeAsync(Func<ModPackage, Task<string?>> loadReadme)
    {
        try
        {
            Markdown = await loadReadme(Package);
            if (string.IsNullOrWhiteSpace(Markdown)) ReadmeMessage = "This mod doesn't have a README.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            ReadmeMessage = "Couldn't load the README. Check your connection and select the mod again.";
        }
        finally
        {
            IsLoadingReadme = false;
        }
    }

    [RelayCommand] private void Close() => _owner.CloseDetail();
    [RelayCommand(CanExecute = nameof(CanInstall))] private Task Install() => _owner.InstallAsync(Package);
    [RelayCommand] private void FilterByAuthor() => _owner.FilterByAuthor(Package.Owner);
    public string PageButtonText => Package.Source == ModSource.Hexium ? "Hexium page" : "Thunderstore page";

    [RelayCommand] private void OpenPage() => LinkOpener.Open(Package.PageUrl);
    [RelayCommand] private void OpenWebsite() => LinkOpener.Open(Package.WebsiteUrl);
}
