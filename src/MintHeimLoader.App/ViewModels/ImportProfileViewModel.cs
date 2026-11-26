using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MintHeimLoader.Core.Profiles;

namespace MintHeimLoader.App.ViewModels;

public sealed record ImportChoice(ImportMode Mode, string TargetName);

/// <summary>How an import attempt ended. Exactly one of the three applies.</summary>
/// <param name="Result">The importer's result, when it ran to the end (even if it chose not to change anything).</param>
/// <param name="Problem">Why it couldn't run at all, such as the game being open.</param>
/// <param name="Cancelled">The user called it off.</param>
public sealed record ImportAttempt(ImportResult? Result, string? Problem = null, bool Cancelled = false);

/// <summary>Performs the import the user chose, reporting progress as it goes.</summary>
public delegate Task<ImportAttempt> ImportRunner(ImportChoice choice, IProgress<ImportProgress> progress, CancellationToken ct);

/// <summary>One mod of the file in the dialog's list, with how far along it is.</summary>
public partial class ImportModRowViewModel(string text) : ObservableObject
{
    private static readonly IBrush Good = Brush.Parse("#3DDC97");
    private static readonly IBrush Bad = Brush.Parse("#F0646E");
    private static readonly IBrush Active = Brush.Parse("#F5B642");
    private static readonly IBrush Quiet = Brush.Parse("#8793AB");

    public string Text { get; } = text;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Icon), nameof(IconBrush))]
    private ModImportState _state = ModImportState.Waiting;

    public string Icon => State switch
    {
        ModImportState.Installed => "✔",
        ModImportState.Failed => "✖",
        ModImportState.Downloading => "…",
        _ => "·",
    };

    public IBrush IconBrush => State switch
    {
        ModImportState.Installed => Good,
        ModImportState.Failed => Bad,
        ModImportState.Downloading => Active,
        _ => Quiet,
    };
}

/// <summary>
/// The "Import profile" dialog. It first asks whether the file becomes a new profile or replaces one, then stays
/// open while it installs everything, showing each mod's progress, and ends with a message saying how it went.
/// </summary>
public partial class ImportProfileViewModel : ViewModelBase
{
    public const int MaxNameLength = 60;

    private static readonly IBrush Good = Brush.Parse("#3DDC97");
    private static readonly IBrush Bad = Brush.Parse("#F0646E");
    private static readonly IBrush Warn = Brush.Parse("#F5B642");

    private readonly IReadOnlyList<string> _existing;
    private readonly ImportRunner? _run;
    private CancellationTokenSource? _cancel;

    public ImportProfileViewModel(
        ProfileArchive archive, IReadOnlyList<string> existingProfiles, string? selectedProfile, ImportRunner? run = null)
    {
        _existing = existingProfiles;
        _run = run;
        ArchiveName = archive.Name;
        ExistingProfiles = existingProfiles;
        _selectedExisting = selectedProfile is not null && existingProfiles.Contains(selectedProfile)
            ? selectedProfile
            : existingProfiles.FirstOrDefault();
        _newName = SuggestName(archive.Name, existingProfiles);

        Summary = $"{Plural(archive.Mods.Count, "mod")}  ·  {Plural(archive.ConfigFiles.Count, "settings file")}" +
                  (archive.ExportedAt == default ? "" : $"  ·  exported {archive.ExportedAt.ToLocalTime():yyyy-MM-dd}");
        Mods = archive.Mods.Select(m => new ImportModRowViewModel(
            $"{m.FullName} {m.Version}{(m.Enabled ? "" : "  (disabled)")}")).ToList();
    }

    public string ArchiveName { get; }
    public string Summary { get; }
    public IReadOnlyList<ImportModRowViewModel> Mods { get; }
    public IReadOnlyList<string> ExistingProfiles { get; }

    [ObservableProperty] private bool _createNew = true;
    [ObservableProperty] private string _newName;
    [ObservableProperty] private string? _selectedExisting;

    // ---- while and after importing ---------------------------------------------------------------

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isFinished;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private string _resultTitle = "";
    [ObservableProperty] private IBrush _resultBrush = Good;
    [ObservableProperty] private string _resultIcon = "✔";

    /// <summary>Extra lines under the result: mods that failed, versions that were swapped.</summary>
    public IReadOnlyList<string> ResultDetails { get; private set; } = [];

    /// <summary>What the attempt came to, once it is over.</summary>
    public ImportAttempt? Attempt { get; private set; }

    public bool IsEditing => !IsRunning && !IsFinished;
    public bool HasDetails => ResultDetails.Count > 0;

    // ---- choosing --------------------------------------------------------------------------------

    public bool ReplaceExisting
    {
        get => !CreateNew;
        set => CreateNew = !value;
    }

    /// <summary>Why the Import button is off, or null when the choice is valid.</summary>
    public string? Error => CreateNew ? ValidateName(NewName, _existing) : SelectedExisting is null ? "Pick the profile to replace." : null;

    public bool CanImport => Error is null && IsEditing;
    public bool HasError => Error is not null && IsEditing;

    public string ReplaceWarning => SelectedExisting is null
        ? ""
        : $"'{SelectedExisting}' will be replaced completely: its mods and settings are removed and can't be brought back.";

    partial void OnCreateNewChanged(bool value) => Changed(nameof(ReplaceExisting));
    partial void OnNewNameChanged(string value) => Changed();
    partial void OnSelectedExistingChanged(string? value) => Changed(nameof(ReplaceWarning));
    partial void OnIsRunningChanged(bool value) => Changed(nameof(IsEditing));
    partial void OnIsFinishedChanged(bool value) => Changed(nameof(IsEditing));

    private void Changed(string? also = null)
    {
        if (also is not null) OnPropertyChanged(also);
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(CanImport));
        OnPropertyChanged(nameof(HasError));
    }

    public ImportChoice? TryBuildChoice() => !CanImport
        ? null
        : CreateNew
            ? new ImportChoice(ImportMode.CreateNew, NewName.Trim())
            : new ImportChoice(ImportMode.Replace, SelectedExisting!);

    // ---- importing -------------------------------------------------------------------------------

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (_run is null || TryBuildChoice() is not { } choice) return;

        _cancel = new CancellationTokenSource();
        IsRunning = true;
        Progress = 0;
        ProgressText = "Starting…";
        var report = new Progress<ImportProgress>(Apply);

        ImportAttempt attempt;
        try
        {
            attempt = await _run(choice, report, _cancel.Token);
        }
        catch (OperationCanceledException)
        {
            attempt = new ImportAttempt(null, Cancelled: true);
        }
        finally
        {
            _cancel.Dispose();
            _cancel = null;
        }

        Finish(choice, attempt);
    }

    /// <summary>Stops a running import; the profile being replaced, if any, is left exactly as it was.</summary>
    [RelayCommand]
    public void CancelImport() => _cancel?.Cancel();

    private void Apply(ImportProgress step)
    {
        Progress = step.Fraction;
        ProgressText = step.State == ModImportState.Downloading && step.ModFraction > 0
            ? $"{step.Message} {step.ModFraction:P0}"
            : step.Message;

        if (step.ModIndex is >= 0 && step.ModIndex < Mods.Count)
        {
            // Progress arrives asynchronously, so a late report for a finished mod must not undo its tick.
            var row = Mods[step.ModIndex];
            var finished = row.State is ModImportState.Installed or ModImportState.Failed;
            if (!finished || step.State is ModImportState.Installed or ModImportState.Failed) row.State = step.State;
        }
    }

    private void Finish(ImportChoice choice, ImportAttempt attempt)
    {
        Attempt = attempt;
        List<string> details = [];

        foreach (var row in Mods.Where(m => m.State == ModImportState.Downloading)) row.State = ModImportState.Waiting;

        if (attempt.Cancelled)
        {
            (ResultIcon, ResultBrush) = ("!", Warn);
            ResultTitle = choice.Mode == ImportMode.Replace
                ? $"Import cancelled. '{choice.TargetName}' was not changed."
                : "Import cancelled. No profile was created.";
        }
        else if (attempt.Result is null)
        {
            (ResultIcon, ResultBrush) = ("✖", Bad);
            ResultTitle = attempt.Problem ?? "The import couldn't be completed.";
        }
        else if (!attempt.Result.Completed)
        {
            (ResultIcon, ResultBrush) = ("✖", Bad);
            ResultTitle = $"Nothing was changed. '{attempt.Result.ProfileName}' is exactly as it was, because " +
                          $"{Plural(attempt.Result.Failed.Count, "mod")} couldn't be installed.";
            details.AddRange(attempt.Result.Failed);
            details.AddRange(attempt.Result.Notes);
        }
        else
        {
            var r = attempt.Result;
            var partial = r.Failed.Count > 0;
            (ResultIcon, ResultBrush) = partial ? ("!", Warn) : ("✔", Good);
            ResultTitle = partial
                ? $"'{r.ProfileName}' was created, but {Plural(r.Failed.Count, "mod")} couldn't be installed."
                : $"'{r.ProfileName}' is ready: {Plural(r.ModsInstalled, "mod")} and {Plural(r.ConfigFiles, "settings file")}.";
            details.AddRange(r.Failed);
            details.AddRange(r.Notes);
            details.Add("Select it in the sidebar and click Activate selected profile to play with it.");
        }

        ResultDetails = details;
        Progress = attempt.Result is { Completed: true } ? 1 : Progress;
        IsRunning = false;
        IsFinished = true;
        OnPropertyChanged(nameof(ResultDetails));
        OnPropertyChanged(nameof(HasDetails));
    }

    /// <summary>Null when <paramref name="name"/> can be used for a new profile.</summary>
    public static string? ValidateName(string? name, IReadOnlyList<string> existing)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0) return "Give the new profile a name.";
        if (trimmed.Length > MaxNameLength) return $"Keep the name under {MaxNameLength} characters.";
        if (trimmed.StartsWith('.')) return "A name can't start with a dot.";
        if (trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "A name can't contain / or other special characters.";
        if (existing.Any(e => string.Equals(e, trimmed, StringComparison.OrdinalIgnoreCase)))
            return "A profile with that name already exists. Choose \"Replace\" to overwrite it, or pick another name.";

        return null;
    }

    /// <summary>The file's own name, or "Name (2)", "Name (3)"… when that's taken.</summary>
    public static string SuggestName(string wanted, IReadOnlyList<string> existing)
    {
        var baseName = new string(wanted.Where(c => Path.GetInvalidFileNameChars().All(i => i != c)).ToArray()).Trim().TrimStart('.');
        if (baseName.Length == 0) baseName = "Imported profile";
        if (baseName.Length > MaxNameLength) baseName = baseName[..MaxNameLength].TrimEnd();

        var candidate = baseName;
        for (var n = 2; existing.Any(e => string.Equals(e, candidate, StringComparison.OrdinalIgnoreCase)); n++)
            candidate = $"{baseName} ({n})";

        return candidate;
    }

    private static string Plural(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";
}
