using Avalonia.Controls;
using Avalonia.Interactivity;
using MintHeimLoader.App.ViewModels;

namespace MintHeimLoader.App.Views;

public partial class ImportProfileWindow : Window
{
    public ImportProfileWindow()
    {
        InitializeComponent();

        // Closing the window mid-import cancels it first; the dialog then says so and can be closed normally.
        Closing += (_, e) =>
        {
            if (DataContext is ImportProfileViewModel { IsRunning: true } vm)
            {
                e.Cancel = true;
                vm.CancelImport();
            }
        };
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
