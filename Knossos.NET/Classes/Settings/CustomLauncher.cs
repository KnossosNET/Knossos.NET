using System;
using System.Collections.Generic;
using Knossos.NET.Classes.Mods;

namespace Knossos.NET.Classes.Settings
{
    /// <summary>
    /// Data struct for the custom mode dynamic link button
    /// </summary>
    public struct LinkButton
    {
        public string ToolTip { get; set; }
        public string IconPath { get; set; }
        public string LinkURL { get; set; }
    }

    public struct HomeCustomButtonConfig
    {
        public HomeCustomButtonConfig()
        {
        }

        /// <summary>
        /// ButtonLaunch, ButtonModify, ButtonUpdate, ButtonInstall, ButtonInfo, ButtonDetails, ButtonSettings, ButtonLaunchAdvanced
        /// ButtonPlayVR, ButtonFred2, ButtonQtFred, ButtonDebug, ButtonFred2Debug, ButtonQtFredDebug, ButtonLogFile
        /// </summary>
        public string? ButtonID { get; set; } = null;
        public string? DisplayText { get; set; } = null;
        public string? ToolTip { get; set; } = null;
        public bool? IsVisible { get; set; }
        public int? FontSize { get; set; } = null;
        public int? Width { get; set; } = null; //Use it if the default button width is not enough for the display text
        public int? Height { get; set; } = null; //Use it if the default button height is not enough for the font size
        public string? BackgroundHexColor { get; set; } = null; //#CD3632 hex color value
        public string? ForegroundHexColor { get; set; } = null; //#CD3632 hex color value
        public string? BorderHexColor { get; set; } = null; //#CD3632 hex color value
        public string? MouseOverBackgroundHexColor { get; set; } = null; //#CD3632 hex color value
        public string? MouseOverForegroundHexColor { get; set; } = null; //#CD3632 hex color value
        public string? MouseOverBorderHexColor { get; set; } = null; //#CD3632 hex color value
    }

    public struct CustomMenuButton
    {
        public string Name { get; set; }
        public string ToolTip { get; set; }
        public string IconPath { get; set; }
        public string Type { get; set; } // HtmlContent, AxamlContent, ModProperties
        public string? Page { get; set; }
        public string LinkURL { get; set; }
    }

    /// <summary>
    /// Class to handle the configuration options and optional save file of the SingleTC mode
    /// </summary>
    public static class CustomLauncher
    {
        private static readonly object gate = new();
        private static readonly HashSet<(string Path, string Version)> reportedUpdateFailures = new();
        private static volatile bool loaded;
        private static volatile CustomLauncherData data = new();
        private static CustomLauncherUpdate? updates;
        private static readonly string? bootstrapModId = null; // Set this in a custom build to enable one TC without a bootstrap file.

        /// <summary>
        /// If left empty Knet will try to pick up the "custom_launcher.json" file.
        /// Change it to a mod id to hardcode SingleTC ON using the default settings set here.
        /// </summary>
        public static string? ModID => data.ModID;

        /// <summary>
        /// If enabled, the FSO data folder will changed to use the ModID instead "FreeSpaceOpen"
        /// This gives this TC its own settings and pilot saving location.
        /// </summary>
        public static bool UseCustomFSODataFolder => data.UseCustomFSODataFolder ?? true;

        /// <summary>
        /// This allows Knet to search for launcher updates (or not) at the start.
        /// Disabling it will completely disable launcher updates.
        /// If you are forking this and want to provide your own repo to check for updates
        /// change "GitHubUpdateRepoURL" in Knossos.cs
        /// </summary>
        public static bool AllowLauncherUpdates => data.AllowLauncherUpdates ?? true;

        /// <summary>
        /// Custom title for the launcher window. It is recommended to add the mod name to it
        /// Launcher version is auto-added at the end
        /// </summary>
        public static string WindowTitle => data.WindowTitle ?? "Knet Launcher";

        /// <summary>
        /// Custom text for the message that states when Nebula is downloading the repo_v2.json on the Home Screen.
        /// By default this is "Nebula: repo_v2.json is up to date!"
        /// </summary>
        public static string NebulaTextDownloading => data.NebulaTextDownloading ?? "Downloading repo_v2.json";

        /// <summary>
        /// Custom text for the message that states when Nebula is up-to-date for the repo_v2.json on the Home Screen.
        /// By default this is "Nebula: repo_v2.json is up to date!"
        /// </summary>
        public static string NebulaTextUpToDate => data.NebulaTextUpToDate ?? "Nebula: repo_v2.json is up to date!";

        /// <summary>
        /// Custom text for the tool tip that shows when hovering over the Nebula status on the Home Screen.
        /// By default this is "The Nebula catalog contains available mods, engine builds and DLCs."
        /// </summary>
        public static string NebulaTextToolTip => data.NebulaTextToolTip ?? "The repo_v2.json file contains info on all the mods available in Nebula, without this you will not be able to install new mods or engine builds";

        /// <summary>
        /// Starting width of the launcher window in logical pixels.
        /// </summary>
        public static int? WindowWidth => WindowDimension(data.WindowWidth, CustomLauncherData.DefaultWindowWidth);

        /// <summary>
        /// Starting height of the launcher window in logical pixels.
        /// </summary>
        public static int? WindowHeight => WindowDimension(data.WindowHeight, CustomLauncherData.DefaultWindowHeight);

        /// <summary>
        /// Minimum width of the launcher window in logical pixels.
        /// </summary>
        public static int? MinWindowWidth => WindowDimension(data.MinWindowWidth, CustomLauncherData.DefaultMinWindowWidth);

        /// <summary>
        /// Minimum height of the launcher window in logical pixels.
        /// </summary>
        public static int? MinWindowHeight => WindowDimension(data.MinWindowHeight, CustomLauncherData.DefaultMinWindowHeight);

        private static int WindowDimension(int? value, int fallback) => value is >= 0 ? value.Value : fallback;

        /// <summary>
        /// Configurable option to show the task buttom at the end of the menu buttom list
        /// instead of at the beginning.
        /// </summary>
        public static bool MenuTaskButtonAtTheEnd => data.MenuTaskButtonAtTheEnd ?? false;

        /// <summary>
        /// The first time the user opens the launcher, the main menu should be expanded or collapsed?
        /// After that it will use the saved state
        /// </summary>
        public static bool MenuOpenFirstTime => data.MenuOpenFirstTime ?? false;

        /// <summary>
        /// Add the Home view to the menu
        /// Disable it if the TC provides its own main tab with CustomMenuButtons, the first menu entry will be selected at start instead
        /// Home is still displayed when the library folder has not been selected yet, as the folder selector is part of the Home view
        /// </summary>
        public static bool MenuDisplayHomeEntry => data.MenuDisplayHomeEntry ?? true;

        /// <summary>
        /// Add the regular Knet Play view (installed mods list) to the menu, placed after Home
        /// It can be displayed together with Home
        /// </summary>
        public static bool MenuDisplayPlayEntry => data.MenuDisplayPlayEntry ?? false;

        /// <summary>
        /// Add the regular FSO engine view to the menu
        /// </summary>
        public static bool MenuDisplayEngineEntry => data.MenuDisplayEngineEntry ?? true;

        /// <summary>
        /// Add the regular Knet debug view to the menu
        /// </summary>
        public static bool MenuDisplayDebugEntry => data.MenuDisplayDebugEntry ?? true;

        /// <summary>
        /// Add the regular Knet Nebula Login view to the menu
        /// This is intended to allow nebula user creation and login
        /// To download private versions of the TC, normally you do not want this
        /// buts its there as an option
        /// </summary>
        public static bool MenuDisplayNebulaLoginEntry => data.MenuDisplayNebulaLoginEntry ?? false;

        /// <summary>
        /// Display the regular Knossos community menu item
        /// </summary>
        public static bool MenuDisplayCommunityEntry => data.MenuDisplayCommunityEntry ?? false;

        /// <summary>
        /// Display the regular Knossos settings menu item
        /// If you do this you may want to add "-no_ingame_options" to the custom cmdline
        /// </summary>
        public static bool MenuDisplayGlobalSettingsEntry => data.MenuDisplayGlobalSettingsEntry ?? false;

        /// <summary>
        /// Display the QuickStart button in the Knossos settings menu
        /// </summary>
        public static bool SettingsDisplayQuickStartButton => data.SettingsDisplayQuickStartButton ?? true;

        /// <summary>
        /// Add custom buttons to the menu
        /// </summary>
        public static CustomMenuButton[]? CustomMenuButtons => data.CustomMenuButtons;

        internal static string? CustomDlcDisplayName =>
            IsCustomMode && data.DlcDisplayName?.Trim() is { Length: > 0 } name ? name : null;
        internal static string DlcDisplayName => CustomDlcDisplayName ?? "DLC";

        /// <summary>
        /// Yet another cmdline option, pass it as a string array. 
        /// It has the lowest priority, same options can be overriden by mod cmdline.
        /// </summary>
        public static string[]? CustomCmdlineArray => data.CustomCmdlineArray;

        /// <summary>
        /// Disabling this disconnects the launcher from Nebula completely. Meaning.
        /// It can not install, update or modify installations. And it cant do api calls and will not get repo_v2.json
        /// It is only good to provide static game files not meant to be changed or be updated by a 3rd party app or service
        /// </summary>
        public static bool UseNebulaServices => data.UseNebulaServices ?? true;

        /// <summary>
        /// Whatever to write or not the Knossos.log file to the datafolder, disabling it will prevent this file from be written.
        /// But the output to the debug console will still be there if you use it.
        /// </summary>
        public static bool WriteLogFile => data.WriteLogFile ?? true;

        /// <summary>
        /// Path to the background image for the home view
        /// It is recommended this image to be about 200px less in width than the starting WindowWidth
        /// Supports local image in the Knet data folder, a local full path, harcoded image or remote https:// URL
        /// Supports APNGs, GIF, PNG and JPG
        /// Examples:
        /// Harcoded Image:
        /// "avares://Knossos.NET/Assets/fs2_res/kn_screen_0.jpg"
        /// Data Folder image (same path to were the repo_v2.json is downloaded for the current running mode):
        /// "GgqNPDqW0AAMR80.png"
        /// Remote Image (will be cached locally):
        /// "https://video-meta.humix.com/poster/h2YKfXkqITvJ/pKvBUijWRO2_IChwVu.jpg"
        /// </summary>
        public static string? HomeBackgroundImage => data.HomeBackgroundImage ?? "avares://Knossos.NET/Assets/general/custom_home_background.jpg";

        /// <summary>
        /// Change background scretch mode
        /// Possible Values:
        /// None, Fill, Uniform, UniformToFill
        /// </summary>
        public static string HomeBackgroundStretchMode => data.HomeBackgroundStretchMode ?? "Fill";

        /// <summary>
        /// Set a path to the welcome HTML message on home screen
        /// Uses the same path rules as HomeBackgroundImage
        /// null to disable or put a path to a empty file if you want to display it at some point
        /// </summary>
        public static string? HomeWelcomeHtml => data.HomeWelcomeHtml;

        /// <summary>
        /// Thickness string to use as margin for the WelcomeHTML display
        /// left, up, right, down
        /// </summary>
        public static string? HomeWelcomeMargin => data.HomeWelcomeMargin ?? "50,50,50,0";

        /// <summary>
        /// Optional Link buttons that are displayed in the home screen that
        /// if clicked opens a external web link in user browser
        /// Icon path follows the same rules as HomeBackgroundImage, so URL, embedded and local images are supported.
        /// </summary>
        public static LinkButton[]? HomeLinkButtons => data.HomeLinkButtons;

        /// <summary>
        /// Customisable data for home screen buttons
        /// Allows to change home buttons display text, color and tooltips
        /// </summary>
        public static HomeCustomButtonConfig[]? HomeButtonConfigs => data.HomeButtonConfigs;

        public static string DeveloperMode => data.DeveloperMode?.ToLowerInvariant() switch
        {
            "full" => "Full",
            "dlconly" => "DlcOnly",
            _ => "Disabled"
        };
        internal static bool? UseNebulaDevelopmentServer => data.UseNebulaDevelopmentServer;
        internal static bool DeveloperEnabled => DeveloperMode != "Disabled";
        internal static bool IsDlcDeveloperMode => DeveloperMode == "DlcOnly";
        internal static bool CanUseNebula => !IsCustomMode || UseNebulaServices;
        internal static bool CanUsePrivateCatalog => !IsCustomMode ||
            (UseNebulaServices && (MenuDisplayNebulaLoginEntry || DeveloperEnabled));

        public static bool IsCustomMode
        {
            get
            {
                if (KnUtils.IsAndroid) return false;
                // Initialize Knossos (including portable mode) before resolving any paths.
                _ = Knossos.inPortableMode;
                if (!loaded)
                {
                    lock (gate)
                    {
                        if (!loaded) LoadBootstrap();
                    }
                }
                return ModID != null;
            }
        }

        private static void LoadBootstrap()
        {
            Exception? error = null;
            try
            {
                var installDirectory = KnUtils.KnetFolderPath;
                if (installDirectory == null) return;
                var bootstrap = Knossos.inPortableMode
                    ? System.IO.Path.Combine(installDirectory, "kn_portable", "KnossosNET", CustomLauncherUpdate.FileName)
                    : System.IO.Path.Combine(installDirectory, CustomLauncherUpdate.FileName);
                data = CustomLauncherUpdate.ReadBootstrap(bootstrap, bootstrapModId);
                if (data.ModID != null)
                {
                    updates = new CustomLauncherUpdate(bootstrap, KnUtils.GetCustomLauncherDataPath(data.ModID));
                    data = updates.ReadInstalled(data);
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                loaded = true;
            }
            // The logger can resolve the launcher data folder and re-enter IsCustomMode.
            if (error != null) Log.Add(Log.LogSeverity.Error, nameof(CustomLauncher), error);
        }

        internal static bool ApplyInstalledUpdate(Mod? mod)
        {
            if (!IsCustomMode || updates == null || mod == null) return false;
            lock (gate)
            {
                try
                {
                    var updated = updates.TryApply(mod, ModID!, UseNebulaDevelopmentServer);
                    if (updated == null) return false;
                    data = updated;
                    return true;
                }
                catch (Exception ex)
                {
                    // Keep retrying so a repaired installation can apply without restarting.
                    if (reportedUpdateFailures.Add((mod.fullPath, mod.version)))
                        Log.Add(Log.LogSeverity.Warning, "CustomLauncher.ApplyInstalledUpdate",
                            $"Could not apply launcher configuration from {mod.id} {mod.version} at '{mod.fullPath}'. {ex.Message}");
                    return false;
                }
            }
        }

        internal static string? ResolveAsset(string? path) => updates?.ResolveAsset(data.AssetSnapshot, path) ?? path;
        internal static bool IsPackaged => data.AssetSnapshot != null;
    }

    internal sealed record CustomLauncherData
    {
        internal const int DefaultWindowWidth = 1024;
        internal const int DefaultWindowHeight = 540;
        internal const int DefaultMinWindowWidth = 900;
        internal const int DefaultMinWindowHeight = 500;

        public string? ModID { get; init; }
        public bool? UseCustomFSODataFolder { get; init; }
        public bool? AllowLauncherUpdates { get; init; }
        public string? WindowTitle { get; init; }
        public string? NebulaTextDownloading { get; init; }
        public string? NebulaTextUpToDate { get; init; }
        public string? NebulaTextToolTip { get; init; }
        public int? WindowWidth { get; init; } = DefaultWindowWidth;
        public int? WindowHeight { get; init; } = DefaultWindowHeight;
        public int? MinWindowWidth { get; init; } = DefaultMinWindowWidth;
        public int? MinWindowHeight { get; init; } = DefaultMinWindowHeight;
        public bool? MenuTaskButtonAtTheEnd { get; init; }
        public bool? MenuOpenFirstTime { get; init; }
        public bool? MenuDisplayHomeEntry { get; init; }
        public bool? MenuDisplayPlayEntry { get; init; }
        public bool? MenuDisplayEngineEntry { get; init; }
        public bool? MenuDisplayDebugEntry { get; init; }
        public bool? MenuDisplayNebulaLoginEntry { get; init; }
        public bool? MenuDisplayCommunityEntry { get; init; }
        public bool? MenuDisplayGlobalSettingsEntry { get; init; }
        public bool? SettingsDisplayQuickStartButton { get; init; }
        public CustomMenuButton[]? CustomMenuButtons { get; init; }
        public string? DlcDisplayName { get; init; }
        public string[]? CustomCmdlineArray { get; init; }
        public bool? UseNebulaServices { get; init; }
        public bool? WriteLogFile { get; init; }
        public string? HomeBackgroundImage { get; init; }
        public string? HomeBackgroundStretchMode { get; init; }
        public string? HomeWelcomeHtml { get; init; }
        public string? HomeWelcomeMargin { get; init; }
        public LinkButton[]? HomeLinkButtons { get; init; }
        public HomeCustomButtonConfig[]? HomeButtonConfigs { get; init; }
        public string? DeveloperMode { get; init; }
        public bool? UseNebulaDevelopmentServer { get; init; }
        [System.Text.Json.Serialization.JsonPropertyName("_LauncherAssets")]
        public string? AssetSnapshot { get; init; }

    }
}
