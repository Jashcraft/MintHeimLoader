using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using MintHeimLoader.App.ViewModels;
using MintHeimLoader.App.Views;
using MintHeimLoader.Core.Profiles;

namespace MintHeimLoader.App.Services;

/// <summary>The windows the profile export/import flow needs, behind an interface so the flow can be tested.</summary>
public interface IFileDialogs
{
    /// <summary>Asks where to save an export, or returns null if cancelled.</summary>
    Task<string?> PickSavePathAsync(string suggestedFileName);

    /// <summary>Shows the export dialog and returns once it is closed; the model says what, if anything, was exported.</summary>
    Task ShowExportAsync(ExportProfileViewModel model);

    /// <summary>Asks the user to pick a folder, or returns null if cancelled.</summary>
    Task<string?> PickFolderAsync(string title);

    /// <summary>Asks which profile file to import, or returns null if cancelled.</summary>
    Task<string?> PickOpenPathAsync();

    /// <summary>
    /// Shows the import dialog, which asks what to do, runs the import and reports how it went. Returns once the
    /// dialog is closed; the model says what happened.
    /// </summary>
    Task ShowImportAsync(ImportProfileViewModel model);
}

public sealed class AvaloniaFileDialogs : IFileDialogs
{
    private static readonly FilePickerFileType ProfileFiles = new("MintHeimLoader profile")
    {
        Patterns = [$"*{ProfileArchiveFile.Extension}"],
    };

    private static Window? Owner => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    public async Task<string?> PickSavePathAsync(string suggestedFileName)
    {
        if (Owner?.StorageProvider is not { } storage) return null;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export profile",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = ProfileArchiveFile.Extension.TrimStart('.'),
            FileTypeChoices = [ProfileFiles],
            ShowOverwritePrompt = true,
        });

        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        if (Owner?.StorageProvider is not { } storage) return null;

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    public async Task<string?> PickOpenPathAsync()
    {
        if (Owner?.StorageProvider is not { } storage) return null;

        IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import profile",
            AllowMultiple = false,
            FileTypeFilter = [ProfileFiles],
        });

        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    public async Task ShowExportAsync(ExportProfileViewModel model)
    {
        if (Owner is not { } owner) return;

        await new ExportProfileWindow { DataContext = model }.ShowDialog(owner);
    }

    public async Task ShowImportAsync(ImportProfileViewModel model)
    {
        if (Owner is not { } owner) return;

        await new ImportProfileWindow { DataContext = model }.ShowDialog(owner);
    }
}
