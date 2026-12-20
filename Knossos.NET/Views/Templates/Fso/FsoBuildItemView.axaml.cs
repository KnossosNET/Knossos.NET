using Avalonia.Controls;

namespace Knossos.NET.Views.Templates.Fso
{
    public partial class FsoBuildItemView : UserControl
    {
        public FsoBuildItemView()
        {
            InitializeComponent();
        }

        private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            var compact = e.NewSize.Width < 660;
            Grid.SetRow(Actions, compact ? 1 : 0);
            Grid.SetColumn(Actions, compact ? 0 : 1);
            Grid.SetColumnSpan(Actions, compact ? 2 : 1);
        }
    }
}
