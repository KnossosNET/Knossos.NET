using Avalonia.Controls;
using Avalonia.Interactivity;
using Knossos.NET.ViewModels.LibraryTransfer;

namespace Knossos.NET.Views;

public partial class ModListView : UserControl
{
    public ModListView()
    {
        InitializeComponent();
    }

    private async void ImportModsClicked(object? sender, RoutedEventArgs e) => await LibraryTransferWorkflow.ImportAsync();
}
