using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MintHeimLoader.Core.Profiles;

namespace MintHeimLoader.App.ViewModels;

public partial class InstalledModViewModel : ViewModelBase
{
    private readonly MainViewModel _owner;
    private bool _suppress;

    public InstalledModViewModel(MainViewModel owner, InstalledMod mod, string? updateTo)
    {
        _owner = owner;
        Mod = mod;
        _suppress = true;
        Enabled = mod.Enabled;
        _suppress = false;
        UpdateTo = updateTo;
    }

    public InstalledMod Mod { get; }

    public string FullName => Mod.FullName;
    public string Version => Mod.Version;

    public string Name => FullName[(FullName.IndexOf('-') + 1)..];
    public string Owner => FullName[..FullName.IndexOf('-')];

    public bool IsDependency => Mod.IsDependency;

    /// <summary>Newest catalog version when it is ahead of the installed one.</summary>
    public string? UpdateTo { get; }
    public bool HasUpdate => UpdateTo is not null;
    public string UpdateText => UpdateTo is null ? "" : $"↑ {UpdateTo}";

    [ObservableProperty]
    private bool _enabled;

    partial void OnEnabledChanged(bool value)
    {
        if (!_suppress) _owner.SetEnabled(this, value);
    }

    [RelayCommand] private void Remove() => _owner.Uninstall(this);
    [RelayCommand] private void MoveUp() => _owner.Move(this, -1);
    [RelayCommand] private void MoveDown() => _owner.Move(this, +1);
    [RelayCommand] private Task Update() => _owner.UpdateAsync(this);
}
