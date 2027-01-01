using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Knossos.NET.Classes.LibraryTransfer;
using Knossos.NET.ViewModels.LibraryTransfer;
using System;
using System.Threading.Tasks;

namespace Knossos.NET.Views.LibraryTransfer;

public partial class LibraryExportView : KnossosWindow
{
    public LibraryExportView() => InitializeComponent();

    private void CancelClicked(object? sender, RoutedEventArgs e) => Close();

    private async void ExportClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LibraryExportViewModel { CanExport: true, Plan: { } plan } vm) return;
        vm.IsPicking = true;
        vm.Error = null;
        try
        {
            var compression = vm.Compression;
            var extension = LibraryTransferArchive.GetExtension(compression);
            var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save library export",
                SuggestedFileName = vm.SuggestedFileName + extension,
                DefaultExtension = extension.TrimStart('.'),
                ShowOverwritePrompt = true,
                FileTypeChoices = [new("Knossos library export") { Patterns = ["*" + extension] }]
            });
            if (file == null) return;
            if (!file.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                file.Dispose();
                vm.Error = "Choose a filename that ends in " + extension + ".";
                return;
            }
            DialogResult = new LibraryExportRequest(file, plan, compression, vm.XzThreads);
            Close();
        }
        catch (Exception ex)
        {
            Log.Add(Log.LogSeverity.Error, nameof(LibraryExportView), ex);
            vm.Error = ex.Message;
        }
        finally { vm.IsPicking = false; }
    }

    protected override Task<bool> OnClosingAsync() => Task.FromResult(DialogResult != null || DataContext is not LibraryExportViewModel { IsPicking: true });
}
