using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Knossos.NET.Views.Templates.Mods;

/// <summary>Draws artwork in the card's fixed thumbnail slot without invalidating layout.</summary>
public sealed class NebulaThumbnail : Control
{
    public static readonly StyledProperty<IImage?> SourceProperty =
        AvaloniaProperty.Register<NebulaThumbnail, IImage?>(nameof(Source));

    static NebulaThumbnail() => AffectsRender<NebulaThumbnail>(SourceProperty);

    public IImage? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Source is not { Size: { Width: > 0, Height: > 0 } size } image) return;

        var scale = Math.Min(Bounds.Width / size.Width, Bounds.Height / size.Height);
        context.DrawImage(image, new Rect(Bounds.Size).CenterRect(new Rect(size * scale)));
    }
}
