using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MintHeimLoader.App.Services;
using MintHeimLoader.Core;
using MintHeimLoader.Core.Diagnostics;
using MintHeimLoader.Core.Game;
using MintHeimLoader.Core.Profiles;

namespace MintHeimLoader.App.ViewModels;

public partial class CheckRowViewModel
{
    private static readonly IBrush Pass = Brush.Parse("#3DDC97");
    private static readonly IBrush Fail = Brush.Parse("#F0646E");
    private static readonly IBrush Warn = Brush.Parse("#F5B642");
    private static readonly IBrush Unknown = Brush.Parse("#8793AB");

    private readonly Action? _action;

    public CheckRowViewModel(
        string title, CheckState state, string detail, string? fix = null, string? copyText = null,
        string? actionLabel = null, Action? action = null)
    {
        ActionLabel = actionLabel;
        _action = action;
        Title = title;
        State = state;
        Detail = detail;
        Fix = fix;
        CopyText = copyText;
    }

    public string Title { get; }
    public CheckState State { get; }
    public string Detail { get; }
    public string? Fix { get; }
    public string? CopyText { get; }

    /// <summary>A button that does something about this row, such as disabling a suspect mod.</summary>
    public string? ActionLabel { get; }

    public bool HasAction => _action is not null;
    public bool HasFix => !string.IsNullOrEmpty(Fix);
    public bool CanCopy => CopyText is not null;

    public string Icon => State switch
    {
        CheckState.Pass => "✔",
        CheckState.Fail => "✖",
        CheckState.Warning => "!",
        _ => "?",
    };

    public IBrush IconBrush => State switch
    {
        CheckState.Pass => Pass,
        CheckState.Fail => Fail,
        CheckState.Warning => Warn,
        _ => Unknown,
    };

    [RelayCommand] private void RunAction() => _action?.Invoke();

    [RelayCommand]
    private async System.Threading.Tasks.Task CopyAsync()
    {
        if (CopyText is null) return;

        var window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (window?.Clipboard is { } clipboard) await clipboard.SetTextAsync(CopyText);
    }
}

public sealed class ModLoadRowViewModel(ModLoadStatus status) : CheckRowViewModel(status.Name, status.State, status.Detail);

/// <summary>The "Setup" tab: is everything in place, and did the game really load it?</summary>
public partial class SetupViewModel : ViewModelBase
{
    private readonly Action _recheck;
    private readonly Action<IReadOnlyList<string>>? _disableMods;
    private readonly Action? _captureHang;
    private readonly Action? _chooseGameFolder;
    private readonly Action? _useAutomaticGameFolder;
    private readonly Action? _clearLogs;

    public SetupViewModel(
        Action recheck, Action<IReadOnlyList<string>>? disableMods = null, Action? captureHang = null,
        Action? chooseGameFolder = null, Action? useAutomaticGameFolder = null, Action? clearLogs = null)
    {
        _clearLogs = clearLogs;
        _recheck = recheck;
        _disableMods = disableMods;
        _captureHang = captureHang;
        _chooseGameFolder = chooseGameFolder;
        _useAutomaticGameFolder = useAutomaticGameFolder;
    }

    public ObservableCollection<CheckRowViewModel> Checks { get; } = [];
    public ObservableCollection<ModLoadRowViewModel> Mods { get; } = [];
    public ObservableCollection<string> Plugins { get; } = [];
    public ObservableCollection<string> Problems { get; } = [];
    public ObservableCollection<CheckRowViewModel> History { get; } = [];

    [ObservableProperty] private string _summary = "Checking…";
    [ObservableProperty] private string _logSummary = "";
    [ObservableProperty] private string? _logFolder;
    [ObservableProperty] private bool _hasLog;
    [ObservableProperty] private string? _gameLogFolder;
    [ObservableProperty] private bool _gameRunning;
    [ObservableProperty] private bool _capturing;
    [ObservableProperty] private string? _hangReportPath;
    [ObservableProperty] private string _hangReportSummary = "";
    [ObservableProperty] private int _issueCount;
    [ObservableProperty] private string _downloadsSummary = "";
    [ObservableProperty] private string _logsSummary = "";
    [ObservableProperty] private string _logsMessage = "";
    [ObservableProperty] private bool _hasLogsToClear;
    [ObservableProperty] private bool _confirmingClear;
    [ObservableProperty] private string _gameFolder = "Not found";
    [ObservableProperty] private string _gameFolderSource = "";
    [ObservableProperty] private string _gameFolderMessage = "";
    [ObservableProperty] private bool _hasGameFolder;
    [ObservableProperty] private bool _isGameFolderChosen;
    [ObservableProperty] private string _profilesSummary = "";

    /// <summary>True when the app keeps its data beside itself rather than in the home folder.</summary>
    public bool IsPortable => AppPaths.IsPortable;

    public string DownloadsFolder => AppPaths.DownloadsDirectory;
    public string ProfilesFolder => ProfileStore.ProfilesFolder(AppPaths.DataRoot);

    public bool HasProblems => Problems.Count > 0;
    public bool HasPlugins => Plugins.Count > 0;
    public bool HasMods => Mods.Count > 0;
    public bool HasHistory => History.Count > 0;
    public bool HasGameLog => GameLogFolder is not null;
    public bool HasHangReport => HangReportPath is not null;
    public bool CanCaptureHang => GameRunning && !Capturing;

    /// <summary>Hang reports sample the game's threads through <c>/proc</c>, so they exist on Linux only.</summary>
    public bool ShowHangSection => !OperatingSystem.IsWindows() && (GameRunning || HasHangReport);
    public bool NoLog => !HasLog;

    public string TabHeader => IssueCount > 0 ? $"Setup ({IssueCount})" : "Setup";

    partial void OnIssueCountChanged(int value) => OnPropertyChanged(nameof(TabHeader));
    partial void OnHasLogChanged(bool value) => OnPropertyChanged(nameof(NoLog));
    partial void OnGameLogFolderChanged(string? value) => OnPropertyChanged(nameof(HasGameLog));

    partial void OnGameRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanCaptureHang));
        OnPropertyChanged(nameof(ShowHangSection));
    }

    partial void OnCapturingChanged(bool value) => OnPropertyChanged(nameof(CanCaptureHang));

    partial void OnHangReportPathChanged(string? value)
    {
        OnPropertyChanged(nameof(HasHangReport));
        OnPropertyChanged(nameof(ShowHangSection));
    }

    public bool HasGameFolderMessage => GameFolderMessage.Length > 0;
    public bool HasLogsMessage => LogsMessage.Length > 0;
    public string ClearLogsLabel => ConfirmingClear ? "Click again to clear" : "Clear…";

    partial void OnLogsMessageChanged(string value) => OnPropertyChanged(nameof(HasLogsMessage));
    partial void OnConfirmingClearChanged(bool value) => OnPropertyChanged(nameof(ClearLogsLabel));

    /// <summary>Says how much launch history, BepInEx logs and hang reports are stored.</summary>
    public void ShowLogs(int launches, int logs, int hangReports)
    {
        List<string> parts = [];
        if (launches > 0) parts.Add($"{launches} launch{(launches == 1 ? "" : "es")} remembered");
        if (logs > 0) parts.Add($"{logs} BepInEx log{(logs == 1 ? "" : "s")}");
        if (hangReports > 0) parts.Add($"{hangReports} hang report{(hangReports == 1 ? "" : "s")}");

        HasLogsToClear = parts.Count > 0;
        LogsSummary = parts.Count > 0 ? string.Join(", ", parts) : "nothing stored";
        if (!HasLogsToClear) ConfirmingClear = false;
    }

    partial void OnGameFolderMessageChanged(string value) => OnPropertyChanged(nameof(HasGameFolderMessage));

    /// <summary>Shows which Valheim folder is in use and whether it was found or chosen by the user.</summary>
    public void ShowGameFolder(GameLocator.Location? location)
    {
        HasGameFolder = location is not null;
        IsGameFolderChosen = location?.Source == GameLocator.Source.ChosenByUser;
        GameFolder = location?.Path ?? "Not found";
        GameFolderSource = location?.Source switch
        {
            GameLocator.Source.ChosenByUser => "chosen by you",
            GameLocator.Source.Automatic => "found automatically",
            _ => "not found",
        };
    }

    public void ShowHangReport(HangReportInfo? report)
    {
        HangReportPath = report?.Path;
        HangReportSummary = report is null
            ? ""
            : $"Latest report, {BepInExLog.FormatTime(report.Taken)}. {report.Verdict}";
    }

    /// <summary>"13 files, 315 MB", "empty", or "not created yet" for a folder, to show next to its Open button.</summary>
    public static string DescribeFolder(string path, SearchOption search = SearchOption.AllDirectories)
    {
        try
        {
            if (!Directory.Exists(path)) return "not created yet";

            var files = Directory.EnumerateFiles(path, "*", search).Select(f => new FileInfo(f).Length).ToList();
            if (files.Count == 0) return "empty";

            var megabytes = files.Sum() / 1_048_576.0;
            var size = megabytes >= 10 ? $"{megabytes:0} MB" : megabytes >= 0.1 ? $"{megabytes:0.#} MB" : "under 1 MB";
            return $"{files.Count} file{(files.Count == 1 ? "" : "s")}, {size}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "unreadable";
        }
    }

    public void Apply(SetupReport report)
    {
        DownloadsSummary = DescribeFolder(DownloadsFolder, SearchOption.TopDirectoryOnly);
        ProfilesSummary = DescribeFolder(ProfilesFolder);

        Checks.Clear();
        Mods.Clear();
        Plugins.Clear();
        Problems.Clear();
        History.Clear();

        for (var i = 0; i < report.Checks.Count; i++)
        {
            var c = report.Checks[i];
            // The launch option is the one thing the user has to do by hand, so only offer to copy it while it's wrong.
            var mods = c.DisableMods;
            var canDisable = _disableMods is not null && mods is { Count: > 0 };
            var canChoose = c.OffersGameFolder && _chooseGameFolder is not null;
            Checks.Add(new CheckRowViewModel(c.Title, c.State, c.Detail, c.Fix, c.State == CheckState.Pass ? null : c.Copy,
                canDisable ? DisableLabel(mods!) : canChoose ? "Choose folder…" : null,
                canDisable ? () => _disableMods!(mods!) : canChoose ? _chooseGameFolder : null));
        }

        foreach (var mod in report.Mods) Mods.Add(new ModLoadRowViewModel(mod));

        var log = report.Log;
        HasLog = log is not null;
        LogFolder = log is null ? null : Path.GetDirectoryName(log.Path);

        if (log is not null)
        {
            LogSummary = $"From {BepInExLog.FormatTime(log.Modified)}" +
                         (log.BepInExVersion is null ? "" : $"  ·  BepInEx {log.BepInExVersion}");
            foreach (var p in log.Plugins) Plugins.Add($"{p.Name} {p.Version}");
            foreach (var p in log.Problems) Problems.Add(p);
        }

        foreach (var launch in (report.History ?? []).Take(10)) History.Add(HistoryRow(launch));

        IssueCount = report.IssueCount;
        Summary = report.IssueCount > 0
            ? $"{report.IssueCount} thing{(report.IssueCount == 1 ? "" : "s")} to fix before mods will load."
            : report.AllSetUp ? "Setup looks good." : "Setup looks good. Launch Valheim to confirm.";

        OnPropertyChanged(nameof(HasProblems));
        OnPropertyChanged(nameof(HasPlugins));
        OnPropertyChanged(nameof(HasMods));
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(TabHeader));
    }

    private static string DisableLabel(IReadOnlyList<string> fullNames) => fullNames.Count == 1
        ? $"Disable {fullNames[0][(fullNames[0].IndexOf('-') + 1)..]}"
        : $"Disable {fullNames.Count} mods";

    private static CheckRowViewModel HistoryRow(LaunchRecord launch)
    {
        var (state, outcome) = launch.Outcome switch
        {
            LaunchOutcome.ReachedMenu => (CheckState.Pass, "Reached the main menu"),
            LaunchOutcome.Stalled => (CheckState.Warning, "Never reached the main menu"),
            LaunchOutcome.Failed => (CheckState.Fail, "BepInEx failed to start"),
            _ => (CheckState.Unknown, "Still loading"),
        };

        var shown = launch.Plugins.Take(8).ToList();
        var mods = launch.Plugins.Count == 0
            ? "no mods"
            : string.Join(", ", shown) + (launch.Plugins.Count > shown.Count ? $" +{launch.Plugins.Count - shown.Count} more" : "");

        return new CheckRowViewModel(
            $"{BepInExLog.FormatTime(launch.Started)}  ·  {launch.Profile}", state, $"{outcome}  ·  {mods}");
    }

    [RelayCommand] private void Recheck() => _recheck();

    [RelayCommand] private void CaptureHang() => _captureHang?.Invoke();

    [RelayCommand]
    private void OpenHangReport()
    {
        if (HangReportPath is not null) LinkOpener.OpenPath(HangReportPath);
    }

    /// <summary>Deleting needs a second click, so a stray click can't wipe the history.</summary>
    [RelayCommand]
    private void ClearLogs()
    {
        if (!HasLogsToClear) return;

        if (!ConfirmingClear) { ConfirmingClear = true; return; }

        ConfirmingClear = false;
        _clearLogs?.Invoke();
    }

    [RelayCommand] private void ChooseGameFolder() => _chooseGameFolder?.Invoke();

    [RelayCommand] private void UseAutomaticGameFolder() => _useAutomaticGameFolder?.Invoke();

    [RelayCommand]
    private void OpenGameFolder()
    {
        if (HasGameFolder) LinkOpener.OpenPath(GameFolder);
    }

    [RelayCommand] private void OpenDownloadsFolder() => OpenFolder(DownloadsFolder);

    [RelayCommand] private void OpenProfilesFolder() => OpenFolder(ProfilesFolder);

    /// <summary>A folder that hasn't been needed yet is created so the button always has somewhere to go.</summary>
    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            LinkOpener.OpenPath(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing sensible to show; the button simply does nothing.
        }
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        if (LogFolder is not null) LinkOpener.OpenPath(LogFolder);
    }

    [RelayCommand]
    private void OpenGameLogFolder()
    {
        if (GameLogFolder is not null) LinkOpener.OpenPath(GameLogFolder);
    }
}
