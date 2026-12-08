using Avalonia.Controls;
using Avalonia.Interactivity;
using Knossos.NET.ViewModels;

namespace Knossos.NET.Views;

public partial class DevModDetailsView : UserControl
{
    public DevModDetailsView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is DevModDetailsViewModel model)
                await model.LoadPublishedTagsAsync();
        };
    }

    private void OnSuggestedTagClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DevModDetailsViewModel model &&
            sender is Button { DataContext: DevModDetailsViewModel.TagSuggestion suggestion })
            model.AddSuggestedTag(suggestion.Tag);
    }
}
