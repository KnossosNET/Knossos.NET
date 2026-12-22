using Avalonia.Controls;

namespace Knossos.NET.Views;

public partial class DebugView : UserControl
{
    public DebugView()
    {
        InitializeComponent();
    }

    private void OnViewSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var besideLog = e.NewSize.Width >= 620 && e.NewSize.Height < 460;
        ActionsScroll.MaxHeight = besideLog
            ? double.PositiveInfinity
            : e.NewSize.Height * (e.NewSize.Height < 460 ? 0.3 : 0.45);

        DebugLayout.ColumnDefinitions[0].Width = new GridLength(besideLog ? 2 : 1, GridUnitType.Star);
        DebugLayout.ColumnDefinitions[1].Width = besideLog ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
        DebugLayout.RowDefinitions[0].Height = besideLog ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        DebugLayout.RowDefinitions[1].Height = besideLog ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        DebugLayout.ColumnSpacing = besideLog ? 12 : 0;
        DebugLayout.RowSpacing = besideLog ? 0 : 12;
        Grid.SetColumn(LogPanel, besideLog ? 1 : 0);
        Grid.SetRow(LogPanel, besideLog ? 0 : 1);
    }

    private void OnActionsSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is not Grid layout)
            return;

        var wide = e.NewSize.Width >= 976;
        if (wide == (Grid.GetColumn(LauncherActions) == 1))
            return;

        layout.ColumnDefinitions[1].Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        layout.ColumnSpacing = wide ? 12 : 0;
        layout.RowSpacing = wide ? 0 : 8;
        Grid.SetColumn(LauncherActions, wide ? 1 : 0);
        Grid.SetRow(LauncherActions, wide ? 0 : 1);
    }
}
