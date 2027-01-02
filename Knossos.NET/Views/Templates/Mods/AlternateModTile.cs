using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Knossos.NET.Classes.Mods;

namespace Knossos.NET.Views.Templates.Mods;

public sealed class AlternateModTile : NebulaThumbnail
{
    public static readonly StyledProperty<ModArtwork?> ArtworkProperty =
        AvaloniaProperty.Register<AlternateModTile, ModArtwork?>(nameof(Artwork));

    public ModArtwork? Artwork
    {
        get => GetValue(ArtworkProperty);
        set => SetValue(ArtworkProperty, value);
    }

    private static AlternateModTile? active;
    private UserControl? card;
    private CancellationTokenSource? request;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        card = this.FindAncestorOfType<UserControl>();
        if (card == null) return;

        if (KnUtils.IsAndroid)
            card.Tapped += CardTapped;
        else
        {
            card.PointerEntered += CardEntered;
            card.PointerExited += CardExited;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (card != null)
        {
            card.Tapped -= CardTapped;
            card.PointerEntered -= CardEntered;
            card.PointerExited -= CardExited;
            card = null;
        }
        HidePreview();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ArtworkProperty || active != this) return;

        HidePreview();
        if (!KnUtils.IsAndroid && card?.IsPointerOver == true) ShowPreview();
    }

    private void CardEntered(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Mouse) ShowPreview();
    }

    private void CardExited(object? sender, PointerEventArgs e) => HidePreview();

    private void CardTapped(object? sender, TappedEventArgs e)
    {
        if (Artwork == null || e.Source is Visual visual &&
            visual.FindAncestorOfType<Button>(includeSelf: true) != null) return;

        if (active == this)
            HidePreview();
        else
            ShowPreview();
        e.Handled = true;
    }

    private void ShowPreview()
    {
        if (active == this || Artwork is not { } artwork) return;

        active?.HidePreview();
        active = this;
        _ = LoadPreviewAsync(artwork);
    }

    private void HidePreview()
    {
        if (active == this) active = null;
        request?.Cancel();
        var bitmap = Source as Bitmap;
        Source = null;
        bitmap?.Dispose();
    }

    private async Task LoadPreviewAsync(ModArtwork artwork)
    {
        using var current = new CancellationTokenSource();
        request = current;
        var token = current.Token;
        try
        {
            // Skip cards the mouse is only passing over.
            if (!KnUtils.IsAndroid) await Task.Delay(120, token);
            var bitmap = await Task.Run(() => artwork.DecodeBitmapAsync(150, token), token);
            if (token.IsCancellationRequested)
                bitmap?.Dispose();
            else if (bitmap != null)
                Source = bitmap;
            else
                HidePreview();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Add(Log.LogSeverity.Warning, nameof(AlternateModTile), ex);
            if (request == current && !token.IsCancellationRequested) HidePreview();
        }
        finally
        {
            if (request == current) request = null;
        }
    }
}
