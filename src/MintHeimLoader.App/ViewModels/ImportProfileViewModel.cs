using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using MintHeimLoader.Core.Profiles;

namespace MintHeimLoader.App.ViewModels;

public sealed record ImportChoice(ImportMode Mode, string TargetName);

/// <summary>The "Import profile" dialog: what's in the file, and whether it becomes a new profile or replaces one.</summary>
public partial class ImportProfileViewModel : ViewModelBase
{
    public const int MaxNameLength = 60;

    private readonly IReadOnlyList<string> _existing;

    public ImportProfileViewModel(ProfileArchive archive, IReadOnlyList<string> existingProfiles, string? selectedProfile)
    {
        _existing = existingProfiles;
        ArchiveName = archive.Name;
        ExistingProfiles = existingProfiles;
        _selectedExisting = selectedProfile is not null && existingProfiles.Contains(selectedProfile)
            ? selectedProfile
            : existingProfiles.FirstOrDefault();
        _newName = SuggestName(archive.Name, existingProfiles);

        Summary = $"{Plural(archive.Mods.Count, "mod")}  ·  {Plural(archive.ConfigFiles.Count, "settings file")}" +
                  (archive.ExportedAt == default ? "" : $"  ·  exported {archive.ExportedAt.ToLocalTime():yyyy-MM-dd}");
        Mods = archive.Mods.Select(m => $"{m.FullName} {m.Version}{(m.Enabled ? "" : "  (disabled)")}").ToList();
    }

    public string ArchiveName { get; }
    public string Summary { get; }
    public IReadOnlyList<string> Mods { get; }
    public IReadOnlyList<string> ExistingProfiles { get; }

    [ObservableProperty] private bool _createNew = true;
    [ObservableProperty] private string _newName;
    [ObservableProperty] private string? _selectedExisting;

    public bool ReplaceExisting
    {
        get => !CreateNew;
        set => CreateNew = !value;
    }

    /// <summary>Why the Import button is off, or null when the choice is valid.</summary>
    public string? Error => CreateNew ? ValidateName(NewName, _existing) : SelectedExisting is null ? "Pick the profile to replace." : null;

    public bool CanImport => Error is null;
    public bool HasError => Error is not null;

    public string ReplaceWarning => SelectedExisting is null
        ? ""
        : $"'{SelectedExisting}' will be replaced completely: its mods and settings are removed and can't be brought back.";

    partial void OnCreateNewChanged(bool value) => Changed(nameof(ReplaceExisting));
    partial void OnNewNameChanged(string value) => Changed();
    partial void OnSelectedExistingChanged(string? value) => Changed(nameof(ReplaceWarning));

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
