using Avalonia.Controls;
using Avalonia.Interactivity;

namespace MintHeimLoader.App.Views;

public partial class ExportProfileWindow : Window
{
    public ExportProfileWindow() => InitializeComponent();

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
