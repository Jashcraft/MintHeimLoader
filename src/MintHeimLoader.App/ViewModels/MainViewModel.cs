using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MintHeimLoader.Core;
using MintHeimLoader.Core.Game;
using MintHeimLoader.Core.Profiles;
using MintHeimLoader.Core.Thunderstore;

namespace MintHeimLoader.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    public const string SteamLaunchOption = "WINEDLLOVERRIDES=\"winhttp=n,b\" %command%";
    private const int MaxBrowseResults = 80;

    private readonly ProfileStore _store = new(AppPaths.DataRoot);
    private readonly ModInstaller _installer;
    private readonly ThunderstoreClient _client;
    private readonly string? _gameDirectory;
    private readonly ProfileActivator? _activator;

    private Catalog? _catalog;
    private ProfileManifest? _profile;

    public MainViewModel()
    {
        _installer = new ModInstaller(_store);
        _client = new ThunderstoreClient(new HttpClient(), AppPaths.CacheDirectory);

        _gameDirectory = GameLocator.FindValheim();
        if (_gameDirectory is not null) _activator = new ProfileActivator(_gameDirectory);

        GameStatus = _gameDirectory ?? "Valheim not found. Install it through Steam first.";
    }

    public ObservableCollection<string> Profiles { get; } = [];
    public ObservableCollection<InstalledModViewModel> Installed { get; } = [];
    public ObservableCollection<BrowseModViewModel> Browse { get; } = [];

    [ObservableProperty] private string _status = "Starting…";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _isProgressIndeterminate;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _newProfileName = "";
    [ObservableProperty] private string? _selectedProfileName;
    [ObservableProperty] private string _activeProfileName = "none";
    [ObservableProperty] private string _gameStatus;
    [ObservableProperty] private int _updateCount;

    public bool CanUseGame => _activator is not null;
    public bool HasUpdates => UpdateCount > 0;
    public string UpdateAllText => $"Update all ({UpdateCount})";

    partial void OnUpdateCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasUpdates));
        OnPropertyChanged(nameof(UpdateAllText));
    }

    partial void OnSelectedProfileNameChanged(string? value) => LoadProfile(value);
    partial void OnSearchTextChanged(string value) => RefreshBrowse();

    // ---- startup -------------------------------------------------------------------------------

    public async Task InitializeAsync()
    {
        try
        {
            if (_store.List().Count == 0) _store.Create("Default");
            ReloadProfileList();

            if (_activator?.ActiveOverlay is { } overlay)
                ActiveProfileName = Directory.GetParent(overlay)?.Name ?? "none";

            SelectedProfileName = Profiles.Contains(ActiveProfileName) ? ActiveProfileName : Profiles.FirstOrDefault();

            await RunBusyAsync("Loading the Thunderstore catalog…", async () =>
            {
                IsProgressIndeterminate = false;
                var progress = new Progress<double>(p => Progress = p);
                _catalog = await _client.LoadCatalogAsync(progress);
                Status = $"Catalog ready: {_catalog.Packages.Count:N0} Valheim packages.";
            });

            RefreshAll();
        }
        catch (Exception ex)
        {
            Status = "Startup failed: " + ex.Message;
        }
    }

    // ---- profiles ------------------------------------------------------------------------------

    private void ReloadProfileList()
    {
        var selected = SelectedProfileName;
        Profiles.Clear();
        foreach (var name in _store.List()) Profiles.Add(name);
        if (selected is not null && Profiles.Contains(selected)) SelectedProfileName = selected;
    }

    private void LoadProfile(string? name)
    {
        _profile = name is not null && _store.Exists(name) ? _store.Load(name) : null;
        RefreshAll();
    }

    [RelayCommand]
    private void CreateProfile()
    {
        var name = NewProfileName.Trim();
        if (name.Length == 0) return;

        try
        {
            _store.Create(name);
            NewProfileName = "";
            ReloadProfileList();
            SelectedProfileName = name;
            Status = $"Created profile '{name}'.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Status = ex.Message;
        }
    }

    [RelayCommand]
    private void CloneProfile()
    {
        if (_profile is null) return;

        var name = NewProfileName.Trim();
        if (name.Length == 0) { Status = "Type a name for the copy in the box above first."; return; }

        try
        {
            _store.Clone(_profile.Name, name);
            NewProfileName = "";
            ReloadProfileList();
            SelectedProfileName = name;
            Status = $"Copied to '{name}'.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Status = ex.Message;
        }
    }

    [RelayCommand]
    private void DeleteProfile()
    {
        if (_profile is null) return;
        if (_profile.Name == ActiveProfileName) { Status = "Deactivate this profile before deleting it."; return; }
        if (Profiles.Count == 1) { Status = "You need at least one profile."; return; }

        var name = _profile.Name;
        _store.Delete(name);
        SelectedProfileName = null;
        ReloadProfileList();
        SelectedProfileName = Profiles.FirstOrDefault();
        Status = $"Deleted '{name}'.";
    }

    [RelayCommand]
    private void Activate()
    {
        if (_profile is null || _activator is null) return;
        if (GameLocator.IsRunning()) { Status = "Close Valheim before switching profiles."; return; }

        try
        {
            _activator.Activate(_store.OverlayPath(_profile.Name));
            ActiveProfileName = _profile.Name;
            Status = $"'{_profile.Name}' is now active. Launch Valheim to play with it.";
        }
        catch (ProfileActivationException ex)
        {
            Status = ex.Message;
        }
    }

    [RelayCommand]
    private void Deactivate()
    {
        if (_activator is null) return;
        if (GameLocator.IsRunning()) { Status = "Close Valheim first."; return; }

        _activator.Deactivate();
        ActiveProfileName = "none";
        Status = "Profile deactivated. Valheim will start unmodded.";
    }

    [RelayCommand]
    private void LaunchGame()
    {
        try
        {
            Process.Start(new ProcessStartInfo("xdg-open", $"steam://rungameid/{GameLocator.SteamAppId}")
            {
                UseShellExecute = false,
            });
            Status = "Asked Steam to start Valheim.";
        }
        catch (Exception ex)
        {
            Status = "Could not start Steam: " + ex.Message;
        }
    }

    // ---- installed mods ------------------------------------------------------------------------

    private IReadOnlyDictionary<string, PackageVersion> InstalledVersions() =>
        _profile?.Mods.ToDictionary(m => m.FullName, m => PackageVersion.Parse(m.Version), StringComparer.OrdinalIgnoreCase)
        ?? new Dictionary<string, PackageVersion>();

    private void RefreshAll()
    {
        RefreshInstalled();
        RefreshBrowse();
    }

    private void RefreshInstalled()
    {
        Installed.Clear();
        UpdateCount = 0;
        if (_profile is null) return;

        var updates = _catalog is null
            ? new Dictionary<string, string>()
            : DependencyResolver.FindUpdates(_catalog, InstalledVersions())
                .ToDictionary(u => u.FullName, u => u.Latest.Version.ToString(), StringComparer.OrdinalIgnoreCase);

        foreach (var mod in _profile.Mods)
            Installed.Add(new InstalledModViewModel(this, mod, updates.GetValueOrDefault(mod.FullName)));

        UpdateCount = updates.Count;
    }

    internal void SetEnabled(InstalledModViewModel row, bool enabled)
    {
        if (_profile is null) return;
        _installer.SetEnabled(_profile, row.Mod, enabled);
        Status = $"{(enabled ? "Enabled" : "Disabled")} {row.Name}.";
    }

    internal void Uninstall(InstalledModViewModel row)
    {
        if (_profile is null) return;

        if (_catalog is not null)
        {
            var dependents = DependencyResolver.FindDependents(_catalog, InstalledVersions(), row.FullName);
            if (dependents.Count > 0)
            {
                Status = $"Can't remove {row.Name}: {string.Join(", ", dependents)} need it.";
                return;
            }
        }

        _installer.Uninstall(_profile, row.FullName);
        Status = $"Removed {row.Name}.";
        RefreshAll();
    }

    internal void Move(InstalledModViewModel row, int delta)
    {
        if (_profile is null) return;

        var index = _profile.Mods.IndexOf(row.Mod);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= _profile.Mods.Count) return;

        (_profile.Mods[index], _profile.Mods[target]) = (_profile.Mods[target], _profile.Mods[index]);
        _store.Save(_profile);
        RefreshInstalled();
    }

    // ---- browsing and installing ---------------------------------------------------------------

    private void RefreshBrowse()
    {
        Browse.Clear();
        if (_catalog is null) return;

        var installed = InstalledVersions();
        var query = SearchText.Trim();

        IEnumerable<ModPackage> results = _catalog.Packages.Where(p => !p.IsDeprecated && p.FullName != ModInstaller.LoaderPackage);

        if (query.Length > 0)
            results = results
                .Where(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || p.Owner.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || p.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(p => p.RatingScore);
        else
            results = results.OrderByDescending(p => p.RatingScore);

        foreach (var package in results.Take(MaxBrowseResults))
            Browse.Add(new BrowseModViewModel(this, package, installed.ContainsKey(package.FullName)));
    }

    internal Task InstallAsync(ModPackage package) => InstallCoreAsync(package, null);

    internal Task UpdateAsync(InstalledModViewModel row)
    {
        var package = _catalog?.Find(row.FullName);
        return package is null ? Task.CompletedTask : InstallCoreAsync(package, null);
    }

    [RelayCommand]
    private async Task UpdateAll()
    {
        if (_catalog is null || _profile is null) return;

        var updates = DependencyResolver.FindUpdates(_catalog, InstalledVersions());
        foreach (var update in updates)
            if (_catalog.Find(update.FullName) is { } package)
                await InstallCoreAsync(package, null);
    }

    /// <summary>Installs <paramref name="package"/> (latest) together with everything it depends on.</summary>
    private async Task InstallCoreAsync(ModPackage package, PackageVersion? version)
    {
        if (_catalog is null || _profile is null || IsBusy) return;
        var profile = _profile;

        await RunBusyAsync($"Resolving {package.Name}…", async () =>
        {
            // BepInEx itself is always needed, even if the mod forgets to declare it.
            var requests = new List<(string, PackageVersion?)> { (package.FullName, version) };
            if (!profile.Mods.Any(m => m.FullName == ModInstaller.LoaderPackage))
                requests.Add((ModInstaller.LoaderPackage, null));

            var plan = DependencyResolver.Resolve(_catalog, requests, InstalledVersions());

            for (var i = 0; i < plan.Install.Count; i++)
            {
                var item = plan.Install[i];
                Status = $"Installing {item.Package.Name} {item.Version.Version} ({i + 1}/{plan.Install.Count})…";
                Progress = (double)i / plan.Install.Count;

                var zip = Path.Combine(AppPaths.DownloadsDirectory, $"{item.Reference}.zip");
                if (!File.Exists(zip)) await _client.DownloadAsync(item.Version, zip);

                var isDependency = item.IsDependency || item.Package.FullName == ModInstaller.LoaderPackage;
                await Task.Run(() => _installer.Install(
                    profile, item.Package.FullName, item.Version.Version.ToString(), zip, isDependency));
            }

            var notes = new List<string>();
            if (plan.Missing.Count > 0)
                notes.Add($"{plan.Missing.Count} dependencies are no longer on Thunderstore: {string.Join(", ", plan.Missing.Select(m => m.FullName))}");
            if (plan.Conflicts.Count > 0)
                notes.Add($"version conflict resolved in favour of the newest for {string.Join(", ", plan.Conflicts.Select(c => c.FullName))}");

            Status = notes.Count == 0
                ? $"Installed {package.Name} ({plan.Install.Count} package{(plan.Install.Count == 1 ? "" : "s")})."
                : $"Installed {package.Name}, but {string.Join("; ", notes)}.";
        });

        RefreshAll();
    }

    // ---- helpers -------------------------------------------------------------------------------

    private async Task RunBusyAsync(string message, Func<Task> work)
    {
        IsBusy = true;
        Progress = 0;
        Status = message;
        try
        {
            await work();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or TaskCanceledException)
        {
            Status = "Failed: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
            Progress = 0;
        }
    }
}
