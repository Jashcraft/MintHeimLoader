using Avalonia.Controls;
using Avalonia.Interactivity;
using MintHeimLoader.App.ViewModels;

namespace MintHeimLoader.App.Views;

public partial class ImportProfileWindow : Window
{
    public ImportProfileWindow() => InitializeComponent();

    private void OnImport(object? sender, RoutedEventArgs e) =>
        Close((DataContext as ImportProfileViewModel)?.TryBuildChoice());

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
