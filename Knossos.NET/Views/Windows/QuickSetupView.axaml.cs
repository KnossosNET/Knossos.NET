using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace Knossos.NET.Views
{
    public partial class QuickSetupView : KnossosWindow
    {
        public QuickSetupView()
        {
            AvaloniaXamlLoader.Load(this);
        }

        private void ResetScroll(object? sender, RoutedEventArgs e) =>
            this.FindControl<ScrollViewer>("GuideScroll")?.ScrollToHome();
    }
}
