using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Knossos.NET.Classes.TouchUI;
using System;
using System.Globalization;
using System.Linq;

namespace Knossos.NET.Views.TouchUI;

public sealed class TouchPreview : Control
{
    private static readonly IBrush Background = Brush.Parse("#101A22");
    private static readonly IBrush Button = Brush.Parse("#B21E4257");
    private static readonly IBrush Alternate = Brush.Parse("#B2295369");
    private static readonly IBrush Text = Brush.Parse("#EFFCFF");
    private static readonly Pen Edge = new(Brush.Parse("#8EBED7"), 1);
    private static readonly Pen Selection = new(Brush.Parse("#28ACFF"), 3);
    private const double ViewportWidth = 800;
    private double viewportHeight = 360;
    private Point? dragStart;
    private Point originalPosition;
    private bool dragged;

    internal TouchLayout? LayoutProfile { get; set; }
    internal TouchElement? Selected { get; set; }
    internal int Level { get; set; }
    internal bool CanDrag { get; set; }
    internal event Action<TouchElement?>? ElementPicked;
    internal event Action? PositionChanged;
    private double Scale => Math.Min(Bounds.Width / ViewportWidth, Bounds.Height / viewportHeight);
    private Point Origin => new((Bounds.Width - ViewportWidth * Scale) / 2, (Bounds.Height - viewportHeight * Scale) / 2);

    internal void SetAspect(bool widescreenPhone)
    {
        viewportHeight = widescreenPhone ? 360 : 450;
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = Math.Min(800, availableSize.Width);
        return new Size(width, width / ViewportWidth * viewportHeight);
    }

    public override void Render(DrawingContext context)
    {
        if (Scale <= 0) return;
        var viewport = new Rect(0, 0, ViewportWidth, viewportHeight);
        using var transform = context.PushTransform(Matrix.CreateScale(Scale, Scale) * Matrix.CreateTranslation(Origin.X, Origin.Y));
        using var clip = context.PushClip(viewport);
        context.DrawRectangle(Background, Edge, viewport);
        if (LayoutProfile == null) return;
        foreach (var element in LayoutProfile.Elements.Where(element => element.Modes.Contains(Level)))
        {
            var rect = ToRect(element.GetBounds(ViewportWidth, viewportHeight));
            if (rect.Width < 1 || rect.Height < 1) continue;
            using var elementClip = context.PushClip(rect);
            switch (element.Type)
            {
                case TouchElement.Bar:
                    DrawBar(context, rect, element);
                    break;
                case TouchElement.Button when element.Action is { } action:
                    if (action.Modes == null || action.Modes.Contains(Level)) DrawButton(context, rect, action.Label, action.TextSp);
                    break;
                case TouchElement.Radial:
                    DrawWheel(context, rect, element);
                    break;
                case TouchElement.Joystick:
                    DrawJoystick(context, rect, element);
                    break;
            }
            if (ReferenceEquals(element, Selected)) context.DrawRectangle(null, Selection, rect.Deflate(1.5));
        }
        DrawButton(context, new Rect((ViewportWidth - 38) / 2, 0, 38, 28), "≡", 18);
    }

    private void DrawBar(DrawingContext context, Rect rect, TouchElement element)
    {
        var actions = element.Buttons.Where(action => action.Modes == null || action.Modes.Contains(Level))
            .Select(action => (Action: action, Width: Math.Max(action.MinWidthDp, Format(action.Label, action.TextSp).Width + 12))).ToArray();
        var x = element.Align == "end" ? rect.Right - actions.Sum(item => item.Width + 4) : rect.X;
        foreach (var item in actions)
        {
            DrawButton(context, new Rect(x + 2, rect.Y, item.Width, item.Action.HeightDp), item.Action.Label, item.Action.TextSp);
            x += item.Width + 4;
        }
    }

    private static void DrawButton(DrawingContext context, Rect rect, string? label, double textSize)
    {
        context.DrawRectangle(Button, Edge, rect.Deflate(.5), 4, 4);
        DrawLabel(context, label, rect.Center, textSize, Math.Max(1, rect.Width - 6));
    }

    private static void DrawJoystick(DrawingContext context, Rect rect, TouchElement element)
    {
        var radius = rect.Width / 2;
        context.DrawEllipse(Button, Edge, rect.Center, radius - .5, radius - .5);
        if (element.RingAction != null)
        {
            context.DrawEllipse(Background, Edge, rect.Center, radius * .72, radius * .72);
            DrawLabel(context, element.RingAction.Label, new Point(rect.Center.X, rect.Y + radius * .14), radius * .14, radius);
        }
        context.DrawEllipse(Alternate, Edge, rect.Center, radius * .26, radius * .26);
    }

    private static void DrawWheel(DrawingContext context, Rect rect, TouchElement element)
    {
        var radius = rect.Width / 2;
        var inner = radius * element.InnerRadiusRatio;
        var center = rect.Center;
        context.DrawEllipse(Button, Edge, center, radius - .5, radius - .5);
        var outerTotal = element.Outer.Sum(action => action.Weight);
        if (outerTotal > 0)
        {
            var start = element.FirstOuterActionAngle - 180 * element.Outer[0].Weight / outerTotal;
            for (var index = 0; index < element.Outer.Count; index++)
            {
                var action = element.Outer[index];
                var sweep = 360 * action.Weight / outerTotal;
                if (element.Outer.Count > 1)
                {
                    if (index % 2 != 0) context.DrawGeometry(Alternate, null, Sector(center, radius, start, sweep));
                    context.DrawLine(Edge, At(center, inner, start), At(center, radius, start));
                }
                DrawLabel(context, action.Label, At(center, (radius + inner) / 2, start + sweep / 2),
                    Math.Clamp(radius * .16 * element.LabelScale, 5, 15), Math.Max(3, Math.Min(radius * .85, radius * sweep * Math.PI / 180 * .55)));
                start += sweep;
            }
        }
        context.DrawEllipse(Background, Edge, center, inner, inner);
        var centerTotal = element.Center.Sum(action => action.Weight);
        var y = center.Y - inner;
        foreach (var action in element.Center)
        {
            var height = 2 * inner * action.Weight / centerTotal;
            if (y > center.Y - inner)
            {
                var halfWidth = Math.Sqrt(Math.Max(0, inner * inner - (y - center.Y) * (y - center.Y)));
                context.DrawLine(Edge, new Point(center.X - halfWidth, y), new Point(center.X + halfWidth, y));
            }
            DrawLabel(context, action.Label, new Point(center.X, y + height / 2),
                Math.Clamp(Math.Min(radius * .16, height * .65) * element.LabelScale, 4, 15), inner * 1.65);
            y += height;
        }
    }

    private static StreamGeometry Sector(Point center, double radius, double start, double sweep)
    {
        var geometry = new StreamGeometry();
        using var path = geometry.Open();
        path.BeginFigure(center, true);
        path.LineTo(At(center, radius, start));
        path.ArcTo(At(center, radius, start + sweep), new Size(radius, radius), 0, sweep > 180, SweepDirection.Clockwise);
        path.EndFigure(true);
        return geometry;
    }

    private static Point At(Point center, double radius, double degrees)
    {
        var radians = degrees * Math.PI / 180;
        return new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
    }

    private static FormattedText Format(string? label, double size) => new(label ?? "", CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight, Typeface.Default, size, Text);

    private static void DrawLabel(DrawingContext context, string? label, Point center, double size, double maxWidth)
    {
        var text = Format(label, size);
        if (text.Width > maxWidth) text = Format(label, Math.Max(1, size * maxWidth / text.Width));
        context.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Scale <= 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var point = ToViewport(e.GetPosition(this));
        if (new Rect((ViewportWidth - 38) / 2, 0, 38, 28).Contains(point)) return;
        var hit = LayoutProfile?.Elements.LastOrDefault(element => element.Modes.Contains(Level) &&
            ToRect(element.GetBounds(ViewportWidth, viewportHeight)).Contains(point));
        ElementPicked?.Invoke(hit);
        if (!CanDrag || hit == null) return;
        dragStart = point;
        originalPosition = new Point(hit.Position.X, hit.Position.Y);
        dragged = false;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (dragStart is not { } start || Selected is not { } element || Scale <= 0) return;
        var delta = ToViewport(e.GetPosition(this)) - start;
        if (!dragged && Math.Abs(delta.X) < 3 && Math.Abs(delta.Y) < 3) return;
        var bounds = element.GetBounds(ViewportWidth, viewportHeight);
        var movableWidth = ViewportWidth - element.Position.LeftDp - element.Position.RightDp - bounds.Width;
        var movableHeight = viewportHeight - element.Position.TopDp - element.Position.BottomDp - bounds.Height;
        if (movableWidth > 0) element.Position.X = Math.Clamp(originalPosition.X + delta.X / movableWidth, 0, 1);
        if (movableHeight > 0) element.Position.Y = Math.Clamp(originalPosition.Y + delta.Y / movableHeight, 0, 1);
        dragged = true;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (dragStart != null) e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        dragStart = null;
        if (dragged) PositionChanged?.Invoke();
        dragged = false;
    }

    private static Rect ToRect(TouchBounds bounds) => new(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    private Point ToViewport(Point position) => new((position.X - Origin.X) / Scale, (position.Y - Origin.Y) / Scale);
}
