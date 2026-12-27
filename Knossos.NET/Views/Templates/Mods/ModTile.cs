using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Knossos.NET.Classes.Mods;
using Knossos.NET.ViewModels;

namespace Knossos.NET.Views.Templates.Mods;

public sealed class ModTile : Image
{
    public static readonly StyledProperty<ModArtwork?> ArtworkProperty =
        AvaloniaProperty.Register<ModTile, ModArtwork?>(nameof(Artwork));

    public static readonly StyledProperty<int> DecodeWidthProperty =
        AvaloniaProperty.Register<ModTile, int>(nameof(DecodeWidth), 180);

    public ModArtwork? Artwork
    {
        get => GetValue(ArtworkProperty);
        set => SetValue(ArtworkProperty, value);
    }

    public int DecodeWidth
    {
        get => GetValue(DecodeWidthProperty);
        set => SetValue(DecodeWidthProperty, value);
    }

    private static readonly SemaphoreSlim loadSlots = new(2);
    private CancellationTokenSource? request;
    private Bitmap? bitmap;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Reload();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Release();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if ((change.Property == ArtworkProperty || change.Property == DecodeWidthProperty) && this.IsAttachedToVisualTree())
            Reload();
    }

    private void Reload()
    {
        Release(MainViewModel.Instance?.placeholderTileImage);
        if (Artwork is { File.Length: > 0 } artwork)
            _ = LoadAsync(artwork, DecodeWidth, this.FindAncestorOfType<ModBrowserResults>());
    }

    private void Release(IImage? replacement = null)
    {
        request?.Cancel();
        Source = replacement;
        bitmap?.Dispose();
        bitmap = null;
    }

    private async Task LoadAsync(ModArtwork artwork, int width, ModBrowserResults? browser)
    {
        using var current = new CancellationTokenSource();
        request = current;
        var token = current.Token;

        try
        {
            // Let short-lived rows go before they can open files or enqueue downloads.
            await Task.Delay(80, token);
            var result = await Task.Run(async () =>
            {
                if (browser != null) await browser.WaitForScrollIdleAsync(token).ConfigureAwait(false);
                await loadSlots.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (browser != null) await browser.WaitForScrollIdleAsync(token).ConfigureAwait(false);
                    return await artwork.DecodeBitmapAsync(width, token).ConfigureAwait(false);
                }
                finally
                {
                    loadSlots.Release();
                }
            }, token);

            if (result == null) return;
            try
            {
                // A decode that was already in flight can finish during a drag.
                // Defer the layout and texture upload until the viewport stops moving.
                if (browser != null) await browser.WaitForScrollIdleAsync(token);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested) return;
                    bitmap = result;
                    Source = result;
                    result = null;
                }, DispatcherPriority.Background, token);
            }
            finally
            {
                result?.Dispose();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Add(Log.LogSeverity.Warning, nameof(ModTile), ex);
        }
        finally
        {
            if (request == current) request = null;
        }
    }
}
