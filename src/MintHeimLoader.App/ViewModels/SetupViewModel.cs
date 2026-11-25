using System;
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
using MintHeimLoader.Core.Diagnostics;

namespace MintHeimLoader.App.ViewModels;

public partial class CheckRowViewModel
{
    private static readonly IBrush Pass = Brush.Parse("#3DDC97");
    private static readonly IBrush Fail = Brush.Parse("#F0646E");
    private static readonly IBrush Warn = Brush.Parse("#F5B642");
    private static readonly IBrush Unknown = Brush.Parse("#8793AB");

    public CheckRowViewModel(string title, CheckState state, string detail, string? fix = null, string? copyText = null)
    {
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

    public SetupViewModel(Action recheck) => _recheck = recheck;

    public ObservableCollection<CheckRowViewModel> Checks { get; } = [];
    public ObservableCollection<ModLoadRowViewModel> Mods { get; } = [];
    public ObservableCollection<string> Plugins { get; } = [];
    public ObservableCollection<string> Problems { get; } = [];

    [ObservableProperty] private string _summary = "Checking…";
    [ObservableProperty] private string _logSummary = "";
    [ObservableProperty] private string? _logFolder;
    [ObservableProperty] private bool _hasLog;
    [ObservableProperty] private int _issueCount;

    public bool HasProblems => Problems.Count > 0;
    public bool HasPlugins => Plugins.Count > 0;
    public bool HasMods => Mods.Count > 0;
    public bool NoLog => !HasLog;

    public string TabHeader => IssueCount > 0 ? $"Setup ({IssueCount})" : "Setup";

    partial void OnIssueCountChanged(int value) => OnPropertyChanged(nameof(TabHeader));
    partial void OnHasLogChanged(bool value) => OnPropertyChanged(nameof(NoLog));

    public void Apply(SetupReport report)
    {
        Checks.Clear();
        Mods.Clear();
        Plugins.Clear();
        Problems.Clear();

        for (var i = 0; i < report.Checks.Count; i++)
        {
            var c = report.Checks[i];
            // The launch option is the one thing the user has to do by hand, so make it copyable.
            var copy = i == 3 && c.State != CheckState.Pass ? SetupChecker.RecommendedLaunchOption : null;
            Checks.Add(new CheckRowViewModel(c.Title, c.State, c.Detail, c.Fix, copy));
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

        IssueCount = report.IssueCount;
        Summary = report.IssueCount > 0
            ? $"{report.IssueCount} thing{(report.IssueCount == 1 ? "" : "s")} to fix before mods will load."
            : report.AllSetUp ? "Setup looks good." : "Setup looks good. Launch Valheim to confirm.";

        OnPropertyChanged(nameof(HasProblems));
        OnPropertyChanged(nameof(HasPlugins));
        OnPropertyChanged(nameof(HasMods));
        OnPropertyChanged(nameof(TabHeader));
    }

    [RelayCommand] private void Recheck() => _recheck();

    [RelayCommand]
    private void OpenLogFolder()
    {
        if (LogFolder is not null) LinkOpener.OpenPath(LogFolder);
    }
}
