using Avalonia.Controls;

namespace Knossos.NET.Views;

public partial class MainView : UserControl
{
    public static MainView? instance;

    public MainView()
    {
        instance = this;
        InitializeComponent();
    }
}
