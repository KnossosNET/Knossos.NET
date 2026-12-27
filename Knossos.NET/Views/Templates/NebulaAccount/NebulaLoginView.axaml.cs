using Avalonia.Controls;

namespace Knossos.NET.Views.Templates.NebulaAccount;

public partial class NebulaLoginView : UserControl
{
    public NebulaLoginView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => AccountLists.Classes.Set("compact", e.NewSize.Width < 640);
    }
}
