using Avalonia.Controls;

namespace Knossos.NET.Views.Windows;

public partial class ServerCreatorView : KnossosWindow
{
    public ServerCreatorView()
    {
        InitializeComponent();
    }

    private void OnServerLayoutSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var wide = e.NewSize.Width >= 720;
        if (wide == (Grid.GetColumn(ServerConfiguration) == 1))
            return;

        ServerLayout.ColumnDefinitions[1].Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        ServerLayout.ColumnSpacing = wide ? 12 : 0;
        Grid.SetColumn(ServerConfiguration, wide ? 1 : 0);
        Grid.SetRow(ServerConfiguration, wide ? 0 : 1);
        Grid.SetRow(AdvancedOptions, wide ? 1 : 2);
    }
}
