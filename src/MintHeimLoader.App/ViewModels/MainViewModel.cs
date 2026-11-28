using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MintHeimLoader.App.Services;
using MintHeimLoader.Core;
using MintHeimLoader.Core.Diagnostics;
using MintHeimLoader.Core.Game;
using MintHeimLoader.Core.Profiles;
using MintHeimLoader.Core.Thunderstore;

namespace MintHeimLoader.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly ProfileStore _store = new(AppPaths.DataRoot);
    private readonly string _hangReportDirectory = Path.Combine(AppPaths.DataRoot, "hang-reports");

    private readonly LaunchHistoryStore _history = new(Path.Combine(AppPaths.DataRoot, "launch-history.json"));
    private readonly ModInstaller _installer;
    private readonly ProfileImporter _importer;
    private readonly ThunderstoreClient _client;
    private readonly ThunderstoreClient _hexium;
    private readonly AppSettingsStore _settings = new(Path.Combine(AppPaths.DataRoot, "settings.json"));
    private readonly Func<string?> _autoDetectGame;
    private string? _gameDirectory;
    private ProfileActivator? _activator;

    private Catalog? _catalog;
    private ProfileManifest? _profile;
    private DispatcherTimer? _hangWatch;
    private bool _capturingHang;
    private bool _gameWasRunning;
    private DateTimeOffset? _lastCapturedLaunch;

    /// <param name="autoDetectGame">Finds Valheim without the user's help; replaced in tests so they never touch a real install.</param>
    public MainViewModel(Func<string?>? autoDetectGame = null)
    {
        _autoDetectGame = autoDetectGame ?? (() => GameLocator.FindValheim());
        Setup = new SetupViewModel(RefreshSetup, DisableMods, () => _ = CaptureHangAsync(automatic: false),
            () => _ = ChooseGameFolderAsync(), UseAutomaticGameFolder, ClearLogsAndHistory);
        Setup.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SetupViewModel.TabHeader)) OnPropertyChanged(nameof(SetupTabHeader));
        };
        _installer = new ModInstaller(_store);
        _importer = new ProfileImporter(_store, _installer);
        _client = new ThunderstoreClient(new HttpClient(), AppPaths.CacheDirectory);
        _hexium = new ThunderstoreClient(new HttpClient(), AppPaths.CacheDirectory, source: ModSource.Hexium);

        var chosen = _settings.Load().GameDirectory;
        var location = GameLocator.Resolve(chosen, _autoDetectGame);
        ApplyGameLocation(location);
        if (chosen is not null && location?.Source != GameLocator.Source.ChosenByUser)
            Setup.GameFolderMessage = $"The folder you chose earlier ({chosen}) no longer holds Valheim, so it was found automatically instead.";
    }

    /// <summary>Points the app at a Valheim folder (or at none) and refreshes what depends on it.</summary>
    private void ApplyGameLocation(GameLocator.Location? location)
    {
        _gameDirectory = location?.Path;
        _activator = _gameDirectory is null ? null : new ProfileActivator(_gameDirectory);

        GameStatus = _gameDirectory ?? "Valheim not found. Use Choose folder… on the Setup tab to locate it.";
        Setup.ShowGameFolder(location);
        OnPropertyChanged(nameof(CanUseGame));
    }

    /// <summary>The file pickers and import dialog; replaced in tests.</summary>
    public IFileDialogs Dialogs { get; set; } = new AvaloniaFileDialogs();

    public SetupViewModel Setup { get; }
    public string SetupTabHeader => Setup.TabHeader;

    public ObservableCollection<string> Profiles { get; } = [];
    public ObservableCollection<InstalledModViewModel> Installed { get; } = [];
    public ObservableCollection<BrowseModViewModel> Browse { get; } = [];

    [ObservableProperty] private string _status = "Starting…";

    /// <summary>A reason an action was refused, shown beside the profile buttons where it can't be missed.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNotice))] private string _notice = "";
    public bool HasNotice => Notice.Length > 0;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _isProgressIndeterminate;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _newProfileName = "";
    [ObservableProperty] private string? _selectedProfileName;
    [ObservableProperty] private string _activeProfileName = "none";
    [ObservableProperty] private string _gameStatus = "";
    [ObservableProperty] private int _updateCount;

    // Browse filters. The index properties line up with SortOrder / InstalledFilter.
    private const string AllCategories = "All categories";
    private const int PageSize = 50;
    private const string LoadingMessage = "Loading the Thunderstore and Hexium catalogs… the first launch downloads about 185 MB.";
    private int _browseLimit = PageSize;

    public IReadOnlyList<string> SortLabels { get; } =
        ["Best match", "Top rated", "Most downloaded", "Recently updated", "Name (A–Z)", "Largest download"];
    public IReadOnlyList<string> InstalledLabels { get; } = ["All mods", "Not installed", "Installed in this profile"];
    public ObservableCollection<string> Categories { get; } = [AllCategories];

    [ObservableProperty] private int _selectedSortIndex;
    [ObservableProperty] private int _selectedInstalledIndex;
    [ObservableProperty] private string? _selectedCategory = AllCategories;
    [ObservableProperty] private string? _authorFilter;
    [ObservableProperty] private bool _showDeprecated;
    [ObservableProperty] private string _browseSummary = "";
    [ObservableProperty] private string _browseMessage = LoadingMessage;
    [ObservableProperty] private bool _canShowMore;

    // The side panel. Selecting a row opens it; it stays open (with fresh state) when the list is rebuilt,
    // and only the close button dismisses it.
    [ObservableProperty] private BrowseModViewModel? _selectedBrowseMod;
    [ObservableProperty] private ModDetailViewModel? _detail;

    public bool HasDetail => Detail is not null;
    partial void OnDetailChanged(ModDetailViewModel? value) => OnPropertyChanged(nameof(HasDetail));

    partial void OnSelectedBrowseModChanged(BrowseModViewModel? value)
    {
        if (value is null) return;

        if (Detail?.Package.FullName == value.Package.FullName)
        {
            Detail.IsInstalled = value.IsInstalled;
            return;
        }

        Detail = new ModDetailViewModel(
            this, value.Package, value.IsInstalled, value.Icon,
            p => (p.Source == ModSource.Hexium ? _hexium : _client).GetReadmeAsync(p.Owner, p.Name, p.Latest.Version));
    }

    internal void CloseDetail()
    {
        Detail = null;
        SelectedBrowseMod = null;
    }

    public bool HasBrowseMessage => BrowseMessage.Length > 0;
    public bool HasAuthorFilter => AuthorFilter is not null;
    public string AuthorFilterText => $"Author: {AuthorFilter}";

    partial void OnBrowseMessageChanged(string value) => OnPropertyChanged(nameof(HasBrowseMessage));

    partial void OnAuthorFilterChanged(string? value)
    {
        OnPropertyChanged(nameof(HasAuthorFilter));
        OnPropertyChanged(nameof(AuthorFilterText));
        ResetBrowse();
    }

    partial void OnSelectedSortIndexChanged(int value) => ResetBrowse();
    partial void OnSelectedInstalledIndexChanged(int value) => ResetBrowse();
    partial void OnSelectedCategoryChanged(string? value) => ResetBrowse();
    partial void OnShowDeprecatedChanged(bool value) => ResetBrowse();

    public bool CanUseGame => _activator is not null;
    public bool HasUpdates => UpdateCount > 0;
    public string UpdateAllText => $"Update all ({UpdateCount})";

    partial void OnUpdateCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasUpdates));
        OnPropertyChanged(nameof(UpdateAllText));
    }

    partial void OnSelectedProfileNameChanged(string? value)
    {
        Notice = "";
        LoadProfile(value);
    }
    partial void OnSearchTextChanged(string value) => ResetBrowse();
    partial void OnNewProfileNameChanged(string value) => Notice = "";

    // ---- startup -------------------------------------------------------------------------------

    public async Task InitializeAsync()
    {
        try
        {
            _store.DiscardLeftovers(); // an import that was interrupted by a crash
            if (_store.List().Count == 0) _store.Create("Default");
            ReloadProfileList();

            SyncActiveProfile();

            SelectedProfileName = Profiles.Contains(ActiveProfileName) ? ActiveProfileName : Profiles.FirstOrDefault();

            await RunBusyAsync("Loading the Thunderstore and Hexium catalogs…", async () =>
            {
                IsProgressIndeterminate = false;
                var progress = new Progress<double>(p => Progress = p);
                // Hexium is small and optional: if it can't be reached, Thunderstore alone still works.
                var hexium = LoadHexiumAsync();
                var thunderstore = await _client.LoadCatalogAsync(progress);
                var extra = await hexium;
                _catalog = extra is null ? thunderstore : new Catalog([.. thunderstore.Packages, .. extra.Packages]);
                foreach (var category in CatalogSearch.Categories(_catalog)) Categories.Add(category);

                var fromHexium = _catalog.Packages.Count(p => p.Source == ModSource.Hexium);
                Status = $"Catalog ready: {_catalog.Packages.Count:N0} Valheim packages" +
                         (fromHexium > 0 ? $" ({fromHexium:N0} from Hexium)" : "") + _client.LastSource switch
                {
                    CatalogSource.SavedCopy => " (offline: using your saved copy).",
                    CatalogSource.Unchanged => " (up to date).",
                    _ => " (updated).",
                };
                if (extra is null) Status += " Hexium couldn't be reached, so its mods aren't listed.";
            });

            RefreshAll();
            StartHangWatch();
        }
        catch (Exception ex)
        {
            Status = "Startup failed: " + ex.Message;
        }
    }

    private async Task<Catalog?> LoadHexiumAsync()
    {
        try
        {
            return await _hexium.LoadCatalogAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException
                                       or System.IO.InvalidDataException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private void SyncActiveProfile() =>
        ActiveProfileName = _activator?.ActiveOverlay is { } overlay ? Directory.GetParent(overlay)?.Name ?? "none" : "none";

    // ---- the Valheim folder --------------------------------------------------------------------

    /// <summary>A profile linked into the current folder would be stranded there if the folder changed.</summary>
    private bool GameFolderIsLocked()
    {
        if (_activator?.ActiveOverlay is null) return false;

        Setup.GameFolderMessage = "A profile is currently active in this Valheim folder. Click Deactivate first, then change the folder.";
        Status = Setup.GameFolderMessage;
        return true;
    }

    private async Task ChooseGameFolderAsync()
    {
        if (GameFolderIsLocked()) return;

        var picked = await Dialogs.PickFolderAsync("Choose your Valheim folder");
        if (picked is null) return;

        if (GameLocator.FromChoice(picked) is not { } folder)
        {
            Setup.GameFolderMessage = $"That doesn't look like a Valheim folder ({picked}). Pick the folder that contains " +
                                      $"{GameLocator.ExecutableName}, usually …/steamapps/common/Valheim.";
            Status = Setup.GameFolderMessage;
            return;
        }

        Setup.GameFolderMessage = "";
        ApplyGameLocation(new GameLocator.Location(folder, GameLocator.Source.ChosenByUser));
        SyncActiveProfile();
        Status = $"Using the Valheim folder {folder}.";

        try
        {
            _settings.Save(new AppSettings { GameDirectory = folder });
        }
        catch (IOException ex)
        {
            Setup.GameFolderMessage = "This folder is in use now, but the choice couldn't be saved for next time: " + ex.Message;
        }

        RefreshAll();
    }

    /// <summary>Forgets past launches: the history, each profile's BepInEx log (which the history is rebuilt from) and hang reports.</summary>
    private void ClearLogsAndHistory()
    {
        if (GameLocator.IsRunning())
        {
            Setup.LogsMessage = "Close Valheim first: it is still writing its log.";
            Status = Setup.LogsMessage;
            return;
        }

        try
        {
            var logs = _store.ClearLogs();
            var launches = _history.Clear();
            var reports = HangReports.Clear(_hangReportDirectory);
            Setup.LogsMessage = $"Cleared {launches} remembered launches, {logs} BepInEx logs and {reports} hang reports. Your mods and settings are untouched.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Setup.LogsMessage = "Couldn't clear everything: " + ex.Message;
        }

        Status = Setup.LogsMessage;
        RefreshSetup();
    }

    private void UseAutomaticGameFolder()
    {
        if (GameFolderIsLocked()) return;

        try
        {
            _settings.Save(new AppSettings());
        }
        catch (IOException ex)
        {
            Setup.GameFolderMessage = "Couldn't save the change: " + ex.Message;
            return;
        }

        var location = GameLocator.Resolve(null, _autoDetectGame);
        Setup.GameFolderMessage = "";
        ApplyGameLocation(location);
        SyncActiveProfile();
        Status = location is null
            ? "Valheim wasn't found automatically. Use Choose folder… to point to it."
            : $"Using the Valheim folder found automatically: {location.Path}.";
        RefreshAll();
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
        if (name.Length == 0) { Refuse("Type a name for the new profile in the \"Profile name\" box above, then click New."); return; }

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
            Refuse(ex.Message);
        }
    }

    [RelayCommand]
    private void CloneProfile()
    {
        if (_profile is null) return;

        var name = NewProfileName.Trim();
        if (name.Length == 0) { Refuse("Type a name for the copy in the \"Profile name\" box above, then click Copy."); return; }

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
            Refuse(ex.Message);
        }
    }

    private void Refuse(string message)
    {
        Notice = message;
        Status = message;
    }

    [RelayCommand]
    private void DeleteProfile()
    {
        if (_profile is null) return;
        if (_profile.Name == ActiveProfileName)
        {
            Refuse($"Can't delete '{_profile.Name}' because it's the active profile. " +
                   "Select another profile and click Activate (or click Deactivate), then delete it.");
            return;
        }

        if (Profiles.Count == 1) { Refuse("Can't delete your only profile. Create another one first."); return; }

        var name = _profile.Name;
        Notice = "";
        _store.Delete(name);
        SelectedProfileName = null;
        ReloadProfileList();
        SelectedProfileName = Profiles.FirstOrDefault();
        Status = $"Deleted '{name}'.";
    }

    [RelayCommand]
    private async Task ExportProfileAsync()
    {
        var dialog = new ExportProfileViewModel(
            Profiles.ToList(), SelectedProfileName,
            (name, path) => ProfileArchiveFile.Export(_store, _store.Load(name), path),
            Dialogs.PickSavePathAsync);

        await Dialogs.ShowExportAsync(dialog);

        if (dialog.Outcome is { } done)
            Status = $"Exported '{done.ProfileName}' ({done.Summary.Mods} mods, {done.Summary.ConfigFiles} settings files) to {done.Path}.";
    }

    [RelayCommand]
    private async Task ImportProfileAsync()
    {
        if (IsBusy) return;

        var path = await Dialogs.PickOpenPathAsync();
        if (path is null) return;

        ProfileArchive archive;
        try
        {
            archive = ProfileArchiveFile.Read(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = ex.Message;
            return;
        }

        if (_catalog is null) { Status = "Wait for the mod catalog to finish loading, then import again."; return; }

        var dialog = new ImportProfileViewModel(
            archive, Profiles.ToList(), SelectedProfileName,
            (choice, progress, ct) => RunImportAsync(path, archive, choice, progress, ct));
        IsBusy = true;
        try
        {
            await Dialogs.ShowImportAsync(dialog);
        }
        finally
        {
            IsBusy = false;
        }

        Status = dialog.Attempt switch
        {
            { Result: { } result } => DescribeImport(result),
            { Problem: { } problem } => problem,
            { Cancelled: true } => "Import cancelled.",
            _ => Status,
        };
    }

    /// <summary>Does the import the dialog asked for, and brings the profile list and Valheim's link up to date afterwards.</summary>
    private async Task<ImportAttempt> RunImportAsync(
        string path, ProfileArchive archive, ImportChoice choice, IProgress<ImportProgress> progress, System.Threading.CancellationToken ct)
    {
        // Replacing the profile that is linked into Valheim's folder: unlink it first, link the new one afterwards.
        var replacingActive = choice.Mode == ImportMode.Replace && choice.TargetName == ActiveProfileName;
        if (replacingActive)
        {
            if (GameLocator.IsRunning()) return new ImportAttempt(null, "Close Valheim before replacing the active profile.");
            _activator?.Deactivate();
        }

        try
        {
            var result = await _importer.ImportAsync(path, archive, choice.TargetName, choice.Mode, FetchForImportAsync, progress, ct);

            if (replacingActive) ReactivateAfterImport(choice.TargetName);
            ReloadProfileList();
            if (result.Completed)
            {
                SelectedProfileName = choice.TargetName;
                LoadProfile(choice.TargetName);
            }
            else
            {
                RefreshAll();
            }

            return new ImportAttempt(result);
        }
        catch (OperationCanceledException)
        {
            Restore();
            return new ImportAttempt(null, Cancelled: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or InvalidOperationException)
        {
            Restore();
            return new ImportAttempt(null, "The import failed: " + ex.Message);
        }

        // Nothing was changed, so put back what was unlinked.
        void Restore()
        {
            if (replacingActive) ReactivateAfterImport(choice.TargetName);
            ReloadProfileList();
            RefreshAll();
        }
    }

    private async Task<FetchedMod?> FetchForImportAsync(ArchivedMod mod, IProgress<double> download, System.Threading.CancellationToken ct)
    {
        if (_catalog?.Find(mod.FullName) is not { } package) return null;

        // The recorded version if it's still published; otherwise the newest, which the importer reports.
        var version = PackageVersion.TryParse(mod.Version, out var wanted) ? package.Find(wanted) : null;
        version ??= package.Latest;

        var zip = Path.Combine(AppPaths.DownloadsDirectory, $"{package.FullName}-{version.Version}.zip");
        if (!File.Exists(zip)) await _client.DownloadAsync(version, zip, ct, download);

        return new FetchedMod(zip, version.Version.ToString());
    }

    private void ReactivateAfterImport(string name)
    {
        if (_activator is null || !_store.Exists(name)) { ActiveProfileName = "none"; return; }

        try
        {
            _activator.Activate(_store.OverlayPath(name));
            ActiveProfileName = name;
        }
        catch (ProfileActivationException ex)
        {
            ActiveProfileName = "none";
            Status = ex.Message;
        }
    }

    private static string DescribeImport(ImportResult result)
    {
        static string Few(IReadOnlyList<string> items) =>
            string.Join("; ", items.Take(3)) + (items.Count > 3 ? $"; and {items.Count - 3} more" : "");

        if (!result.Completed)
            return $"Nothing was changed: {result.Failed.Count} mod{(result.Failed.Count == 1 ? "" : "s")} couldn't be installed ({Few(result.Failed)}). " +
                   "Try again later, or import it as a new profile.";

        var text = $"Imported '{result.ProfileName}': {result.ModsInstalled} mods, {result.ConfigFiles} settings files.";
        if (result.Failed.Count > 0) text += $" Couldn't install {result.Failed.Count}: {Few(result.Failed)}.";
        if (result.Notes.Count > 0) text += $" {Few(result.Notes)}";
        return text;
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
            RefreshSetup();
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
        RefreshSetup();
    }

    [RelayCommand]
    private void LaunchGame()
    {
        try
        {
            var steamUrl = $"steam://rungameid/{GameLocator.SteamAppId}";
            Process.Start(OperatingSystem.IsWindows()
                ? new ProcessStartInfo(steamUrl) { UseShellExecute = true } // Windows routes steam:// to Steam
                : new ProcessStartInfo("xdg-open", steamUrl) { UseShellExecute = false });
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
        RefreshSetup();
    }

    /// <summary>Re-reads the game folder, Steam's settings and BepInEx's log. Cheap enough to run whenever the window is focused.</summary>
    public void RefreshSetup()
    {
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var overlay = _profile is null ? null : _store.OverlayPath(_profile.Name);
            var log = overlay is null ? null : BepInExLog.Read(Path.Combine(overlay, "BepInEx", "LogOutput.log"));

            var roots = GameLocator.SteamRoots(home).ToList();
            var running = GameLocator.IsRunning();
            var now = DateTimeOffset.UtcNow;

            // BepInEx overwrites its log each launch, so remember every profile's latest one before it's lost.
            var active = _activator?.ActiveOverlay;
            var seen = new List<LaunchRecord>();
            foreach (var name in _store.List())
            {
                var profileOverlay = _store.OverlayPath(name);
                if (BepInExLog.Read(Path.Combine(profileOverlay, "BepInEx", "LogOutput.log")) is not { } profileLog) continue;

                var isActive = active is not null
                               && PathUtil.Same(active, profileOverlay);
                seen.Add(LaunchHistory.ToRecord(name, profileLog, LaunchHistory.Classify(profileLog, running && isActive, now)));
            }

            var history = _history.Add(seen);

            Setup.Apply(SetupChecker.Evaluate(new SetupInputs(
                _gameDirectory, _profile, overlay, active,
                SteamLaunchOptions.Find(GameLocator.SteamAppId, roots), log,
                LaunchModeDetector.Detect(_gameDirectory, GameLocator.SteamAppId, roots),
                history, running, now)));

            Setup.GameRunning = running;
            Setup.ShowHangReport(HangReports.Latest(_hangReportDirectory));
            Setup.ShowLogs(history.Count, seen.Count, HangReports.All(_hangReportDirectory).Count);

            var playerLogs = GameLocator.PlayerLogDirectory(home);
            Setup.GameLogFolder = File.Exists(Path.Combine(playerLogs, "Player.log")) ? playerLogs : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Setup.Summary = "Couldn't run the checks: " + ex.Message;
        }

        OnPropertyChanged(nameof(SetupTabHeader));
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

    // ---- hang watching -------------------------------------------------------------------------

    private void StartHangWatch()
    {
        if (_hangWatch is not null) return;

        _hangWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _hangWatch.Tick += (_, _) => _ = WatchGameAsync();
        _hangWatch.Start();
    }

    /// <summary>
    /// While Valheim runs, keeps the Setup tab current (so "still loading" turns into "reached the main menu" by
    /// itself), records the launch when the game exits, and takes a hang report if the game looks stuck.
    /// </summary>
    private async Task WatchGameAsync()
    {
        try
        {
            var running = GameLocator.FindRunningGame() is not null;
            if (!running && !_gameWasRunning) return;

            _gameWasRunning = running;
            RefreshSetup();

            if (running && !OperatingSystem.IsWindows() && ActiveLaunchLog() is { ReachedMenu: false } log
                && DateTimeOffset.UtcNow - log.Modified >= LaunchHistory.StuckAfter
                && _lastCapturedLaunch != (log.Started ?? log.Modified))
                await CaptureHangAsync(automatic: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next tick tries again.
        }
    }

    private LaunchLog? ActiveLaunchLog() => _activator?.ActiveOverlay is { } overlay
        ? BepInExLog.Read(Path.Combine(overlay, "BepInEx", "LogOutput.log"))
        : null;

    private async Task CaptureHangAsync(bool automatic)
    {
        if (_capturingHang || OperatingSystem.IsWindows()) return; // sampling threads reads /proc, which Windows lacks
        if (GameLocator.FindRunningGame() is not { } pid) { Status = "Valheim isn't running."; return; }

        _capturingHang = true;
        Setup.Capturing = true;
        try
        {
            Status = "Sampling the game for a hang report…";
            var (threads, elapsed) = await HangDiagnostics.SampleAsync(pid, TimeSpan.FromSeconds(2));

            var log = ActiveLaunchLog();
            var profile = _activator?.ActiveOverlay is { } overlay ? Directory.GetParent(overlay)?.Name ?? "?" : "(no profile)";
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            var snapshot = new HangSnapshot(
                DateTimeOffset.UtcNow, profile, pid, elapsed, threads, HangDiagnostics.Verdict(threads),
                log?.Plugins.Select(p => $"{p.Name} {p.Version}").ToList() ?? [],
                HangDiagnostics.Tail(Path.Combine(GameLocator.PlayerLogDirectory(home), "Player.log"), 25),
                log is null ? [] : HangDiagnostics.Tail(log.Path, 15));

            var path = HangReports.Save(_hangReportDirectory, snapshot);
            if (log is not null) _lastCapturedLaunch = log.Started ?? log.Modified;

            Status = (automatic ? "Valheim looks stuck while loading. " : "") + "Saved a hang report. " + snapshot.Verdict;
            RefreshSetup();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = "Couldn't save the hang report: " + ex.Message;
        }
        finally
        {
            _capturingHang = false;
            Setup.Capturing = false;
        }
    }

    /// <summary>Switches off the mods the Setup tab suspects of stalling the game, so the next launch can confirm it.</summary>
    private void DisableMods(IReadOnlyList<string> fullNames)
    {
        if (_profile is null) return;
        if (GameLocator.IsRunning()) { Status = "Close Valheim first."; return; }

        var names = new List<string>();
        foreach (var fullName in fullNames)
        {
            if (_profile.Find(fullName) is not { Enabled: true } mod) continue;
            _installer.SetEnabled(_profile, mod, false);
            names.Add(fullName[(fullName.IndexOf('-') + 1)..]);
        }

        RefreshInstalled();
        RefreshSetup();
        Status = names.Count == 0
            ? "Nothing to disable."
            : $"Disabled {string.Join(", ", names)}. Launch Valheim to see if it reaches the main menu.";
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

    /// <summary>A filter or search change: go back to the first page and rebuild the list.</summary>
    private void ResetBrowse()
    {
        _browseLimit = PageSize;
        RefreshBrowse();
    }

    [RelayCommand]
    private void ShowMore()
    {
        _browseLimit += PageSize;
        RefreshBrowse();
    }

    [RelayCommand]
    private void ClearAuthorFilter() => AuthorFilter = null;

    [RelayCommand]
    private void ResetFilters()
    {
        SearchText = "";
        AuthorFilter = null;
        SelectedCategory = AllCategories;
        SelectedInstalledIndex = 0;
        SelectedSortIndex = 0;
        ShowDeprecated = false;
    }

    internal void FilterByAuthor(string owner) => AuthorFilter = owner;

    private void RefreshBrowse()
    {
        Browse.Clear();

        if (_catalog is null)
        {
            BrowseMessage = LoadingMessage;
            BrowseSummary = "";
            CanShowMore = false;
            return;
        }

        var installed = InstalledVersions().Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var query = new CatalogQuery(
            SearchText,
            SelectedCategory is null or AllCategories ? null : SelectedCategory,
            AuthorFilter,
            (InstalledFilter)Math.Clamp(SelectedInstalledIndex, 0, InstalledLabels.Count - 1),
            (SortOrder)Math.Clamp(SelectedSortIndex, 0, SortLabels.Count - 1),
            ShowDeprecated);

        var results = CatalogSearch.Run(_catalog, query, installed);

        foreach (var package in results.Take(_browseLimit))
            Browse.Add(new BrowseModViewModel(this, package, installed.Contains(package.FullName)));

        if (Detail is not null)
        {
            Detail.IsInstalled = installed.Contains(Detail.Package.FullName);
            SelectedBrowseMod = Browse.FirstOrDefault(b => b.Package.FullName == Detail.Package.FullName);
        }

        BrowseSummary = results.Count > Browse.Count
            ? $"{results.Count:N0} mods · showing the first {Browse.Count:N0}"
            : $"{results.Count:N0} mod{(results.Count == 1 ? "" : "s")}";
        BrowseMessage = results.Count == 0 ? "No mods match these filters. Try fewer words or reset the filters." : "";
        CanShowMore = results.Count > Browse.Count;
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
                notes.Add($"{plan.Missing.Count} dependencies are no longer available: {string.Join(", ", plan.Missing.Select(m => m.FullName))}");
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
