using Avalonia.Controls;
using Knossos.NET.ViewModels;

namespace Knossos.NET.Views;

public partial class MainView : UserControl
{
    public static MainView? instance;

    public MainView()
    {
        instance = this;
        InitializeComponent();
        SizeChanged += (_, _) => Classes.Set("narrowMenu", Bounds.Width < 650);
    }

    private void OnNavigationChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Classes.Contains("narrowMenu") && e.AddedItems.Count > 0 && DataContext is MainViewModel viewModel)
            viewModel.IsMenuOpen = false;
    }
}
