using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Knossos.NET.Classes.LibraryTransfer;
using Knossos.NET.ViewModels.LibraryTransfer;
using System;
using System.Threading.Tasks;

namespace Knossos.NET.Views.LibraryTransfer;

public partial class LibraryImportSourceView : KnossosWindow
{
    private bool busy;

    internal Func<TopLevel, Uri?, Task<LibraryImportRequest?>>? PrepareImport { get; init; }
    internal Func<TopLevel, Task<LibraryImportRequest?>>? PrepareNetworkImport { get; init; }
    public LibraryImportSourceView()
    {
        InitializeComponent();
        NetworkOption.IsEnabled = !KnUtils.IsBrowser;
    }

    private async void LocalFileClicked(object? sender, RoutedEventArgs e) => await OpenAsync(top => PrepareImport!(top, null));

    private async void NetworkClicked(object? sender, RoutedEventArgs e)
    {
        if (PrepareNetworkImport != null) await OpenAsync(PrepareNetworkImport);
    }

    private void RemoteFileClicked(object? sender, RoutedEventArgs e)
    {
        SourceError.IsVisible = false;
        RemoteOptions.IsVisible = true;
        RemoteUrl.Focus();
    }

    private async void OpenRemoteClicked(object? sender, RoutedEventArgs e) => await OpenRemoteAsync();

    private async void RemoteUrlKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await OpenRemoteAsync();
    }

    private async Task OpenRemoteAsync()
    {
        if (LibraryRemoteArchive.TryParseUrl(RemoteUrl.Text, out var url)) await OpenAsync(top => PrepareImport!(top, url));
        else ShowError("Enter a direct HTTP or HTTPS link to a .kne, .kne.lz4, or .kne.xz archive.");
    }

    private async Task OpenAsync(Func<TopLevel, Task<LibraryImportRequest?>> prepare)
    {
        if (busy || PrepareImport == null || TopLevel.GetTopLevel(this) is not { } top) return;
        busy = true;
        SourceOptions.IsEnabled = false;
        SourceError.IsVisible = false;
        try
        {
            var request = await prepare(top);
            if (request == null) return;
            DialogResult = request;
            Close();
        }
        catch (Exception ex)
        {
            Log.Add(Log.LogSeverity.Error, nameof(LibraryImportSourceView), ex);
            ShowError(ex.Message);
        }
        finally
        {
            busy = false;
            SourceOptions.IsEnabled = true;
        }
    }

    private void ShowError(string error)
    {
        SourceError.Text = error;
        SourceError.IsVisible = true;
    }

    private void CancelClicked(object? sender, RoutedEventArgs e) => Close();

    protected override Task<bool> OnClosingAsync() => Task.FromResult(!busy || DialogResult is LibraryImportRequest);
}
