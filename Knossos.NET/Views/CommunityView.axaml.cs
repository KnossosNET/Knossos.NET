using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Knossos.NET.Views
{
    public partial class CommunityView : UserControl
    {
        public CommunityView()
        {
            InitializeComponent();
        }

        private void OnLinksSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            if (sender is UniformGrid links)
                links.Columns = e.NewSize.Width >= 760 ? 2 : 1;
        }
    }
}
