using Avalonia.Controls;

namespace Knossos.NET.Views
{
    public partial class PxoView : UserControl
    {
        public PxoView()
        {
            InitializeComponent();
        }

        private void OnMultiplayerLayoutSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            if (sender is not Grid layout)
                return;

            var breakpoint = e.NewSize.Height < 340 ? 620 : 690;
            var stacked = e.NewSize.Width < breakpoint;
            if (stacked == (Grid.GetRow(CredentialsPanel) == 1))
                return;

            Grid.SetRow(CredentialsPanel, stacked ? 1 : 0);
            Grid.SetColumn(CredentialsPanel, stacked ? 0 : 1);
            var credentialsColumn = layout.ColumnDefinitions[1];
            credentialsColumn.MinWidth = stacked ? 0 : 300;
            credentialsColumn.Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            layout.RowDefinitions[1].Height = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            layout.ColumnSpacing = stacked ? 0 : 12;
            layout.RowSpacing = stacked ? 12 : 0;
        }
    }
}
