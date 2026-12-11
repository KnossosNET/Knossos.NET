using Avalonia;
using Avalonia.Controls;
using Knossos.NET.ViewModels;

namespace Knossos.NET.Views
{
    public partial class ModDlcView : UserControl
    {
        public ModDlcView()
        {
            InitializeComponent();
            SizeChanged += (_, _) =>
            {
                var compact = Bounds.Width < 700;
                Classes.Set("compact", compact);
                Classes.Set("narrow", Bounds.Width < 340);
                PageLayout.Margin = new Thickness(compact ? 10 : 24, 16);
            };
        }

        private async void LoadTile(object? sender, VisualTreeAttachmentEventArgs e)
        {
            if (sender is Control { DataContext: ModDlcItem item }) await item.LoadTileAsync();
        }
    }
}
