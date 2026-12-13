using CommunityToolkit.Mvvm.ComponentModel;
using static Knossos.NET.ViewModels.ModPropertiesViewModel;

namespace Knossos.NET.ViewModels;

internal sealed partial class CustomPropertiesPageViewModel(CustomHomeViewModel home, MenuPageEntry page) : ViewModelBase
{
    internal MenuPageEntry Page { get; } = page;

    [ObservableProperty] private ModPropertiesViewModel? properties;
    [ObservableProperty] private string? unavailableMessage;

    internal void Open()
    {
        Properties = home.GetProperties(Page);
        UnavailableMessage = Properties == null
            ? "The game is unavailable for this page. Install it first or open Information to check availability."
            : null;
    }

    internal bool TryLeave()
    {
        if (Properties is not { } model) return true;
        if (model.IsSubmitting || model.IsModalOpen || !model.SaveIngameSettings(closing: false)) return false;
        model.SaveOptions();
        Properties = null;
        return true;
    }
}
