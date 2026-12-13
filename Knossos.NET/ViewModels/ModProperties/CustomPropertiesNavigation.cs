using Knossos.NET.Classes.Settings;
using static Knossos.NET.ViewModels.ModPropertiesViewModel;

namespace Knossos.NET.ViewModels;

internal static class CustomPropertiesNavigation
{
    internal static MenuPageEntry? Parse(string? page) => page?.Trim().ToLowerInvariant() switch
    {
        "information" or "info" or "details" => MenuPageEntry.Information,
        "versions" or "install" or "update" or "modify" => MenuPageEntry.Versions,
        "options" or "launchoptions" or "settings" => MenuPageEntry.Options,
        "files" or "localfiles" => MenuPageEntry.Files,
        "ingamesettings" => MenuPageEntry.IngameSettings,
        "dlc" => MenuPageEntry.DLC,
        _ => null
    };

    internal static (string Label, string Icon) Describe(MenuPageEntry page) => page switch
    {
        MenuPageEntry.Versions => ("Versions & Packages", "FuturisticPackageIcon"),
        MenuPageEntry.Options => ("Launch Options", "FuturisticPlayIcon"),
        MenuPageEntry.Files => ("Local Files", "FuturisticFolderIcon"),
        MenuPageEntry.IngameSettings => ("Ingame Settings", "FuturisticSettingsIcon"),
        MenuPageEntry.DLC => (CustomLauncher.DlcDisplayName, "FuturisticDlcIcon"),
        _ => ("Information", "FuturisticInfoIcon")
    };
}
