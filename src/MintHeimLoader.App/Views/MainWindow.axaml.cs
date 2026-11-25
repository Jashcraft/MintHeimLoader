using System.ComponentModel;
using Avalonia.Controls;
using MintHeimLoader.App.ViewModels;

namespace MintHeimLoader.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // The user usually alt-tabs back from the game, so re-read the BepInEx log when they return.
        Activated += (_, _) => (DataContext as MainViewModel)?.RefreshSetup();

        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel vm) return;

            vm.PropertyChanged += OnViewModelChanged;
            UpdateBrowseColumns(vm);
        };
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.HasDetail) && sender is MainViewModel vm)
            UpdateBrowseColumns(vm);
    }

    /// <summary>The list gives up part of its width while the detail panel is open (grid columns can't be styled).</summary>
    private void UpdateBrowseColumns(MainViewModel vm) =>
        BrowseGrid.ColumnDefinitions = new ColumnDefinitions(vm.HasDetail ? "5*,4*" : "*,0");
}
