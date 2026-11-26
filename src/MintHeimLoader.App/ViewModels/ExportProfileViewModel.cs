using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MintHeimLoader.App.Services;
using MintHeimLoader.Core.Profiles;

namespace MintHeimLoader.App.ViewModels;

/// <summary>What a finished export wrote, for the status bar.</summary>
public sealed record ExportOutcome(string ProfileName, string Path, ExportSummary Summary);

/// <summary>The "Export profile" dialog: which profile, where to save it, and whether that worked.</summary>
public partial class ExportProfileViewModel : ViewModelBase
{
    private static readonly IBrush Good = Brush.Parse("#3DDC97");
    private static readonly IBrush Bad = Brush.Parse("#F0646E");

    private readonly Func<string, string, ExportSummary> _export;
    private readonly Func<string, Task<string?>> _pickPath;

    /// <param name="export">Writes the named profile to a file path.</param>
    /// <param name="pickPath">Asks where to save, given a suggested file name; null when cancelled.</param>
    public ExportProfileViewModel(
        IReadOnlyList<string> profiles, string? selected,
        Func<string, string, ExportSummary> export, Func<string, Task<string?>> pickPath)
    {
        _export = export;
        _pickPath = pickPath;
        Profiles = profiles;
        _selectedProfile = selected is not null && profiles.Contains(selected) ? selected : profiles.Count > 0 ? profiles[0] : null;
    }

    public IReadOnlyList<string> Profiles { get; }

    [ObservableProperty] private string? _selectedProfile;
    [ObservableProperty] private string _location = "";
    [ObservableProperty] private string _result = "";
    [ObservableProperty] private bool _succeeded;
    [ObservableProperty] private bool _isExporting;

    /// <summary>Set once an export has worked.</summary>
    public ExportOutcome? Outcome { get; private set; }

    public bool HasResult => Result.Length > 0;
    public bool Failed => HasResult && !Succeeded;
    public bool HasLocation => Location.Length > 0;
    public bool CanExport => SelectedProfile is not null && HasLocation && !IsExporting && !Succeeded;
    public bool CanChange => !IsExporting && !Succeeded;
    public string CloseLabel => Succeeded ? "Close" : "Cancel";
    public string ResultIcon => Succeeded ? "✔" : "✖";
    public IBrush ResultBrush => Succeeded ? Good : Bad;

    /// <summary>Shown under a successful export: settings go into the file exactly as they are.</summary>
    public string PrivacyNote =>
        "Settings are saved exactly as they are. Remove any private values (server passwords, webhook links) before sharing the file.";

    public string? SavedFolder => Outcome is null ? null : Path.GetDirectoryName(Outcome.Path);

    partial void OnSelectedProfileChanged(string? value)
    {
        // The file name came from the previous profile, so a location chosen for it no longer fits.
        Location = "";
        Result = "";
        Succeeded = false;
        Refresh();
    }

    partial void OnLocationChanged(string value) => Refresh();
    partial void OnResultChanged(string value) => Refresh();
    partial void OnSucceededChanged(bool value) => Refresh();
    partial void OnIsExportingChanged(bool value) => Refresh();

    private void Refresh()
    {
        OnPropertyChanged(nameof(HasResult));
        OnPropertyChanged(nameof(Failed));
        OnPropertyChanged(nameof(HasLocation));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanChange));
        OnPropertyChanged(nameof(CloseLabel));
        OnPropertyChanged(nameof(ResultIcon));
        OnPropertyChanged(nameof(ResultBrush));
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (SelectedProfile is null) return;

        var path = await _pickPath(SelectedProfile + ProfileArchiveFile.Extension);
        if (path is null) return;

        Location = Path.HasExtension(path) ? path : path + ProfileArchiveFile.Extension;
        Result = "";
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (!CanExport) return;

        var profile = SelectedProfile!;
        var path = Location;
        IsExporting = true;
        Result = "";

        try
        {
            var summary = await Task.Run(() => _export(profile, path));
            Outcome = new ExportOutcome(profile, path, summary);
            Result = $"Exported '{profile}': {Plural(summary.Mods, "mod")} and {Plural(summary.ConfigFiles, "settings file")}.";
            Succeeded = true;
            OnPropertyChanged(nameof(SavedFolder));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Result = "Couldn't export: " + ex.Message;
        }
        finally
        {
            IsExporting = false;
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (SavedFolder is { } folder) LinkOpener.OpenPath(folder);
    }

    private static string Plural(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";
}
