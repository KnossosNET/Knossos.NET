using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Knossos.NET.Classes.Mods;
using Knossos.NET.ViewModels;

namespace Knossos.NET.Views.Templates.Mods;

public partial class ModBrowserToolbar : UserControl
{
    public static readonly StyledProperty<Control?> ActionsProperty =
        AvaloniaProperty.Register<ModBrowserToolbar, Control?>(nameof(Actions));

    public Control? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }

    public ModBrowserToolbar()
    {
        InitializeComponent();
        FilterScroll.ScrollChanged += FitFilterContent;
        SizeChanged += (_, _) => Classes.Set("narrow", Bounds.Width < 480);
    }

    private void ShowCards(object? sender, RoutedEventArgs e) => (DataContext as ModBrowserViewModel)?.SetLayout(false);
    private void ShowList(object? sender, RoutedEventArgs e) => (DataContext as ModBrowserViewModel)?.SetLayout(true);

    private void ToggleOptions(object? sender, RoutedEventArgs e) => (DataContext as ModBrowserViewModel)?.ToggleOptions();

    private void UpdateFilters(object? sender, EventArgs e)
    {
        var viewport = TopLevel.GetTopLevel(this)?.ClientSize ?? Bounds.Size;
        FilterContent.MaxWidth = Math.Clamp(viewport.Width - 54, 160, KnUtils.IsAndroid ? 420 : 540);
        FilterScroll.MaxHeight = Math.Clamp(viewport.Height - 56, 120, 440);
        if (TagChoices.Children.Count == 0)
        {
            foreach (var tag in ModTags.PresetFilters)
            {
                var button = new Button { Content = ModBrowserViewModel.TagName(tag), Tag = tag };
                button.Classes.Add("filterChip");
                button.Click += (_, _) =>
                {
                    (DataContext as ModBrowserViewModel)?.ToggleFilter(tag);
                    RefreshFilterStyles();
                };
                TagChoices.Children.Add(button);
            }
        }

        RefreshFilterStyles();
    }

    private void FitFilterContent(object? sender, ScrollChangedEventArgs e)
    {
        // The popup host can have a smaller viewport than the launcher window.
        var width = FilterScroll.Viewport.Width;
        if (width >= 100 && width < FilterContent.MaxWidth)
            FilterContent.MaxWidth = Math.Floor(width);
    }

    private void SelectSort(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string sort } && DataContext is ModBrowserViewModel browser)
            browser.ChangeSort(sort);
        RefreshFilterStyles();
    }

    private void RefreshFilterStyles()
    {
        foreach (var button in TagChoices.Children.OfType<Button>())
            button.Classes.Set("selected", button.Tag is string tag &&
                (DataContext as ModBrowserViewModel)?.IsTagSelected(tag) == true);
        var sort = Knossos.globalSettings.sortType.ToString();
        foreach (var button in SortChoices.Children.OfType<Button>())
            button.Classes.Set("selected", Equals(button.Tag, sort));
    }
}
