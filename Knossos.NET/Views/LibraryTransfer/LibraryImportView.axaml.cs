using Avalonia.Interactivity;
using Knossos.NET.ViewModels.LibraryTransfer;

namespace Knossos.NET.Views.LibraryTransfer;

public partial class LibraryImportView : KnossosWindow
{
    public LibraryImportView() => InitializeComponent();

    private void CancelClicked(object? sender, RoutedEventArgs e) => Close();

    private void ImportClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LibraryImportViewModel { CanImport: true }) return;
        DialogResult = true;
        Close();
    }
}
