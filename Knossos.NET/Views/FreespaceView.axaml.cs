using System;
using Avalonia;
using Avalonia.Controls;

namespace Knossos.NET.Views;

public partial class FreespaceView : UserControl
{
    private const double ColumnGap = 12;
    private const double MinColumnWidth = 400;
    private const double MaxColumnWidth = 680;
    private const double SideMarginsAndScrollBar = 38;

    public const double MaxGridWidth = 2 * MaxColumnWidth + ColumnGap;

    public static readonly DirectProperty<FreespaceView, double> CardWidthProperty =
        AvaloniaProperty.RegisterDirect<FreespaceView, double>(nameof(CardWidth), view => view.CardWidth);

    private double cardWidth = 360;

    public double CardWidth => cardWidth;

    public FreespaceView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var available = Math.Max(1, e.NewSize.Width - SideMarginsAndScrollBar);
            var columns = available >= 2 * MinColumnWidth + ColumnGap ? 2 : 1;
            var width = Math.Floor((available - (columns - 1) * ColumnGap) / columns);
            SetAndRaise(CardWidthProperty, ref cardWidth, Math.Min(width, MaxColumnWidth));
        };
    }
}
