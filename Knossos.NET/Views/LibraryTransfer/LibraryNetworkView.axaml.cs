using Avalonia.Interactivity;
using Knossos.NET.ViewModels.LibraryTransfer;

namespace Knossos.NET.Views.LibraryTransfer;

public partial class LibraryNetworkView : KnossosWindow
{
    public LibraryNetworkView()
    {
        InitializeComponent();
        Opened += (_, _) => (DataContext as LibraryNetworkViewModel)?.FindHostsCommand.Execute(null);
    }

    private void CancelClicked(object? sender, RoutedEventArgs e) => Close();

    private void ContinueClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LibraryNetworkViewModel { Transfer: { } transfer }) return;
        DialogResult = transfer;
        Close();
    }
}
