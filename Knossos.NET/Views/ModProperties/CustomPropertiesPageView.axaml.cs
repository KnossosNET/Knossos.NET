using Avalonia.Controls;
using Avalonia.VisualTree;
using Knossos.NET.ViewModels;

namespace Knossos.NET.Views;

public partial class CustomPropertiesPageView : UserControl
{
    private ModPropertiesViewModel? attachedModel;

    public CustomPropertiesPageView()
    {
        InitializeComponent();
        PageHost.ShowNavigation = false;
        PageHost.DataContextChanged += (_, _) => AttachModel(this.IsAttachedToVisualTree()
            ? PageHost.DataContext as ModPropertiesViewModel : null);
        AttachedToVisualTree += (_, _) =>
        {
            if (DataContext is CustomPropertiesPageViewModel { Properties: null } page) page.Open();
            AttachModel(PageHost.DataContext as ModPropertiesViewModel);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            var previous = attachedModel;
            AttachModel(null);
            if (DataContext is CustomPropertiesPageViewModel page && ReferenceEquals(page.Properties, previous))
                page.Properties = null;
        };
    }

    private void AttachModel(ModPropertiesViewModel? model)
    {
        if (ReferenceEquals(attachedModel, model)) return;
        attachedModel?.DetachView(PageHost);
        attachedModel = model;
        attachedModel?.AttachView(PageHost);
    }
}
