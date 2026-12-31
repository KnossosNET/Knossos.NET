using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.LibraryTransfer;

namespace Knossos.NET.Views
{
    public partial class GlobalSettingsView : UserControl
    {
        public GlobalSettingsView()
        {
            InitializeComponent();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            Knossos.LibraryPathsChanged += RefreshLibraryPaths;
            RefreshLibraryPaths();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            Knossos.LibraryPathsChanged -= RefreshLibraryPaths;
            base.OnDetachedFromVisualTree(e);
        }

        private void RefreshLibraryPaths()
        {
            if (DataContext is GlobalSettingsViewModel settings)
                settings.RefreshLibraryPaths();
        }

        private void OnSettingsLayoutSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            if (sender is not Grid layout)
                return;

            var wide = e.NewSize.Width >= 1060;
            if (wide == (Grid.GetColumn(AdditionalSettings) == 1))
                return;

            layout.ColumnDefinitions[1].Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            layout.ColumnSpacing = wide ? 12 : 0;
            layout.RowSpacing = wide ? 0 : 12;
            Grid.SetColumn(AdditionalSettings, wide ? 1 : 0);
            Grid.SetRow(AdditionalSettings, wide ? 0 : 1);
        }

        private async void ImportModsClicked(object? sender, RoutedEventArgs e) => await LibraryTransferWorkflow.ImportAsync();

        private async void ExportModsClicked(object? sender, RoutedEventArgs e) => await LibraryTransferWorkflow.ExportLibraryAsync();

        private async void RemoveLibraryClicked(object? sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: string path } && DataContext is GlobalSettingsViewModel settings)
                await settings.RemoveLibraryAsync(path);
        }
    }
}
