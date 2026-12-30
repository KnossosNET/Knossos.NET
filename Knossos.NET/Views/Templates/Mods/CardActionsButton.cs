using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Knossos.NET.Views.Templates.Mods;

/// <summary>Opens card actions at a mouse or touch release and provides a keyboard anchor.</summary>
public sealed class CardActionsButton : Button
{
    private Point? releasePoint;
    private int? pressedPointerId;
    private Rect tapBounds;
    private bool pointerDragged;
    private bool suppressClick;

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is { } root)
        {
            var size = this.GetPlatformSettings()?.GetTapSize(e.Pointer.Type) ?? new Size(12, 12);
            var point = e.GetPosition(root);
            pressedPointerId = e.Pointer.Id;
            tapBounds = new Rect(point - new Vector(size.Width / 2, size.Height / 2), size);
            pointerDragged = false;
        }

        base.OnPointerPressed(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (pressedPointerId == e.Pointer.Id && TopLevel.GetTopLevel(this) is { } root &&
            !tapBounds.Contains(e.GetPosition(root)))
            pointerDragged = true;

        base.OnPointerMoved(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        releasePoint = TopLevel.GetTopLevel(this) is { } root ? e.GetPosition(root) : null;
        suppressClick = pressedPointerId == e.Pointer.Id &&
            (pointerDragged || releasePoint is { } point && !tapBounds.Contains(point));
        try
        {
            base.OnPointerReleased(e);
        }
        finally
        {
            releasePoint = null;
            if (pressedPointerId == e.Pointer.Id) pressedPointerId = null;
            suppressClick = false;
        }
    }

    protected override void OnClick()
    {
        if (suppressClick) return;
        if (Flyout is PopupFlyoutBase menu)
        {
            if (releasePoint is { } point)
            {
                menu.CustomPopupPlacementCallback = placement =>
                {
                    placement.AnchorRectangle = new Rect(point, new Size(1, 1));
                    placement.Anchor = PopupAnchor.TopLeft;
                    placement.Gravity = PopupGravity.BottomRight;
                    placement.ConstraintAdjustment = PopupPositionerConstraintAdjustment.FlipX |
                        PopupPositionerConstraintAdjustment.FlipY | PopupPositionerConstraintAdjustment.SlideX |
                        PopupPositionerConstraintAdjustment.SlideY | PopupPositionerConstraintAdjustment.ResizeX |
                        PopupPositionerConstraintAdjustment.ResizeY;
                };
                menu.Placement = PlacementMode.Custom;
            }
            else
            {
                menu.CustomPopupPlacementCallback = null;
                menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
            }
        }

        base.OnClick();
    }
}
