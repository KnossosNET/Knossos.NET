using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Settings;
using Knossos.NET.Controls;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.Templates.Tasks;
using Knossos.NET.Views.Templates.Tasks;
using Knossos.NET.Views;
using System.Reflection;
using System.Text.Json;
using static Knossos.NET.ViewModels.ModPropertiesViewModel;

static partial class Program
{
    static void CustomTcChecks(string output)
    {
        var root = Path.Combine(output, "custom-tc");
        var install = Path.Combine(root, "installation");
        Directory.CreateDirectory(install);
        var bootstrap = Path.Combine(install, CustomLauncherUpdate.FileName);
        File.WriteAllText(bootstrap, """{"ModID":"test-tc","WindowTitle":"Original"}""");
        var original = CustomLauncherUpdate.ReadBootstrap(bootstrap, null);
        Check(original.ModID == "test-tc" && original.WindowTitle == "Original", "desktop bootstrap provides the TC and the initial launcher");
        Check(CustomLauncherUpdate.ReadBootstrap(bootstrap, "hardcoded-tc").ModID == "hardcoded-tc",
            "a hardcoded TC retains its identity");
        var updates = new CustomLauncherUpdate(bootstrap, Path.Combine(root, "knossos-data"));
        var tc = Make("test-tc", "1.1.0");
        tc.fullPath = Path.Combine(root, "test-tc-1.1.0");
        Directory.CreateDirectory(tc.fullPath);
        Check(updates.TryApply(tc, tc.id) == null && File.ReadAllText(bootstrap).Contains("Original"),
            "a TC without a launcher package leaves its bootstrap intact");

        var source = Path.Combine(tc.fullPath, "data", "launcher");
        Directory.CreateDirectory(Path.Combine(source, "media"));
        var json = Path.Combine(source, CustomLauncherUpdate.FileName);
        var asset = Path.Combine(source, "media", "background.png");
        File.WriteAllText(asset, "first image");
        File.WriteAllText(json, """{"WindowTitle":"Updated","HomeBackgroundImage":"media/background.png","DlcDisplayName":"Community Mods","DeveloperMode":"DlcOnly","UseNebulaDevelopmentServer":false}""");
        var applied = updates.TryApply(tc, tc.id, useDevelopmentServer: true)!;
        Check(applied.ModID == tc.id && applied.WindowTitle == "Updated" &&
            applied.DeveloperMode == "DlcOnly" && applied.DlcDisplayName == "Community Mods",
            "the installed TC activates a validated configuration");
        Check(applied.UseNebulaDevelopmentServer == true &&
            CustomLauncherUpdate.ReadBootstrap(bootstrap, null).UseNebulaDevelopmentServer == true,
            "a game bundle preserves the launcher profile's Dev Nebula selection");
        Check(File.ReadAllText(updates.ResolveAsset(applied.AssetSnapshot, applied.HomeBackgroundImage)!) == "first image",
            "nested launcher resources resolve from the published snapshot");
        Check(File.ReadAllText(bootstrap).Contains("Updated") && updates.TryApply(tc, tc.id, useDevelopmentServer: true) == null,
            "bootstrap replacement persists and an identical bundle is a no-op");

        File.WriteAllText(asset, "second image");
        var changedImage = updates.TryApply(tc, tc.id, useDevelopmentServer: true)!;
        Check(changedImage.AssetSnapshot != applied.AssetSnapshot &&
            File.ReadAllText(updates.ResolveAsset(changedImage.AssetSnapshot, changedImage.HomeBackgroundImage)!) == "second image",
            "asset-only changes activate without an edit to custom_launcher.json");
        var lastGood = File.ReadAllText(bootstrap);
        foreach (var invalid in new[]
        {
            "{", """{"ModID":"different-tc"}""", """{"CustomMenuButtons":[{"Type":"AxamlContent"}]}"""
        })
        {
            File.WriteAllText(json, invalid);
            try { updates.TryApply(tc, tc.id); throw new Exception("Invalid launcher update accepted"); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException) { }
            Check(File.ReadAllText(bootstrap) == lastGood, "an invalid package leaves the last launcher configuration active");
        }

        tc.devMode = true;
        tc.packages = new()
        {
            new ModPackage { folder = "packed", isVp = true },
            new ModPackage { folder = "loose" }
        };
        foreach (var package in tc.packages)
        {
            var packageLauncher = Path.Combine(tc.fullPath, package.folder!, "data", "launcher");
            Directory.CreateDirectory(packageLauncher);
            File.WriteAllText(Path.Combine(packageLauncher, CustomLauncherUpdate.FileName),
                JsonSerializer.Serialize(new { WindowTitle = package.folder }));
        }
        Check(updates.TryApply(tc, tc.id)?.WindowTitle == "loose", "developer installations use an unpacked package's data/launcher");

        var readOnlyBootstrap = Path.Combine(install, "occupied", CustomLauncherUpdate.FileName);
        Directory.CreateDirectory(readOnlyBootstrap); // A directory at the target makes the atomic replacement fail.
        var fallback = new CustomLauncherUpdate(readOnlyBootstrap, Path.Combine(root, "fallback"));
        Check(fallback.TryApply(tc, tc.id)?.WindowTitle == "loose" &&
            fallback.ReadInstalled(original).WindowTitle == "loose",
            "an unwritable bootstrap uses a persistent per-launcher fallback");
        Check(fallback.ReadInstalled(original with { ModID = "other" }).WindowTitle == "Original",
            "a fallback for one TC does not replace a different TC");

        var expected = new Dictionary<string, MenuPageEntry>
        {
            ["details"] = MenuPageEntry.Information, ["settings"] = MenuPageEntry.Options,
            ["update"] = MenuPageEntry.Versions, ["modify"] = MenuPageEntry.Versions,
            ["LocalFiles"] = MenuPageEntry.Files, ["IngameSettings"] = MenuPageEntry.IngameSettings, ["DLC"] = MenuPageEntry.DLC
        };
        foreach (var (entry, page) in expected)
            Check(CustomPropertiesNavigation.Parse(entry) == page, entry + " routes to " + page);
        Check(CustomPropertiesNavigation.Parse("invalid") == null, "unknown Properties pages are rejected");

        var dlc = Make("dlc-project", "1.0.0");
        dlc.type = ModType.dlc;
        dlc.parent = tc.id;
        Check(DeveloperModsViewModel.IsScopedDlc(dlc, tc.id) && !DeveloperModsViewModel.IsScopedDlc(tc, tc.id)
            && !DeveloperModsViewModel.IsScopedDlc(dlc, "different-tc"), "DLC-only Develop filters by type and parent TC");

        var tasks = new TaskViewModel();
        tasks.ShowButtons(false);
        tasks.AddMessageTask("Startup checks complete!");
        tasks.AddMessageTask("An update is available!");
        var home = new CustomHomeViewModel
        {
            WelcomeHtml = null, Installed = true, TaskVM = tasks, IsUpdateReady = true
        };
        home.VersionItems.Add("1.1.1");
        var homeView = new CustomHomeView { DataContext = home };
        homeView.DataTemplates.Add(new Knossos.NET.ViewLocator());
        var window = new Window { Width = 960, Height = 600, Content = homeView };
        window.Show();
        Pump();
        var gameVersion = homeView.FindControl<StackPanel>("VersionActions")!;
        var homeTasks = homeView.FindControl<Border>("HomeTasks")!;
        var launchActions = homeView.FindControl<StackPanel>("LaunchActions")!;
        var play = homeView.FindControl<Button>("ButtonLaunch")!;
        var advancedOptions = homeView.FindControl<Button>("ButtonLaunchAdvanced")!;
        var update = homeView.FindControl<Button>("ButtonUpdate")!;
        var modify = homeView.FindControl<Button>("ButtonModify")!;
        var version = homeView.FindControl<ComboBox>("VersionSelector")!;
        var delete = homeView.FindControl<Button>("DeleteVersionButton")!;
        var about = homeView.FindControl<Button>("ButtonDetails")!;
        var advanced = homeView.FindControl<Button>("ButtonSettings")!;
        Point Position(Control control) => control.TranslatePoint(default, homeView)!.Value;

        Check(homeView.Classes.Contains("Futuristic") && Position(gameVersion).X < Position(homeTasks).X
            && Position(homeTasks).X < Position(launchActions).X && homeTasks.GetVisualDescendants().OfType<TaskView>().Any()
            && homeTasks.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Startup checks complete!"),
            "Desktop Home lays out the version controls, shared task panel, and launch actions from left to right");
        Check(Equals(delete.Content, "✕") && Position(delete).X < Position(version).X &&
            Position(about).Y > Position(version).Y && Position(advanced).Y == Position(about).Y &&
            Equals(about.Content, "About") && Equals(advanced.Content, "Advanced"),
            "the left group places the delete X beside the selector and About and Advanced below it");
        Check(Equals(play.Content, "Play") && advancedOptions.Flyout != null &&
            Position(play).Y < Position(advancedOptions).Y && Position(advancedOptions).Y < Position(update).Y &&
            update.IsEffectivelyVisible && !modify.IsEffectivelyVisible,
            "the right group puts Play above Advanced Options and the available Update action");
        Check(!homeView.FindControl<Button>("ButtonLocalFiles")!.IsEffectivelyVisible,
            "new Home shortcuts are opt-in");
        using (var frame = window.CaptureRenderedFrame())
            frame?.Save(Path.Combine(output, "custom-tc-home.png"), PngBitmapEncoderOptions.Default);

        home.IsUpdateReady = false;
        window.Width = 680;
        Pump();
        Check(Grid.GetColumn(homeTasks) == 1 && homeTasks.Bounds.Width > 0
            && !update.IsEffectivelyVisible && modify.IsEffectivelyVisible
            && Position(advancedOptions).Y < Position(modify).Y,
            "compact Desktop Home keeps the tasks centered and shows Modify below Advanced Options");

        window.Width = 420;
        Pump();
        Check(Grid.GetRow(homeTasks) == 2 && Grid.GetColumnSpan(homeTasks) == 3 &&
            Position(homeTasks).Y > Position(launchActions).Y &&
            Position(launchActions).X + launchActions.Bounds.Width <= homeView.Bounds.Width,
            "narrow Home stacks its controls and keeps the task panel within the view");
        window.Close();

        var model = new ModPropertiesViewModel(tc, menuPageEntry: MenuPageEntry.Information, catalog: new Catalog());
        var embedded = CustomTcPropertiesMenuChecks(home);
        embedded.Properties = model;
        var embeddedView = new CustomPropertiesPageView { DataContext = embedded };
        window = new Window { Width = 720, Height = 540, Content = embeddedView };
        window.Show();
        Pump();
        var panel = embeddedView.GetVisualDescendants().OfType<ModPropertiesPanel>().Single();
        Check(!panel.FindControl<Border>("PropertiesNavigation")!.IsEffectivelyVisible &&
            embeddedView.GetVisualDescendants().OfType<ModInformationView>().Any(),
            "an embedded Properties page shares the panel with the dialog and has no second navigation menu");
        model.ShowMessage("Test", "Overlay");
        Pump();
        Check(panel.FindControl<Grid>("ModalOverlay")!.IsEffectivelyVisible && !embedded.TryLeave(),
            "the shared Properties overlay blocks sidebar navigation while open");
        model.CloseModalCommand.Execute(null);
        Check(embedded.TryLeave(), "embedded Properties can be left after the overlay closes");
        window.Close();
        CustomTcTaskMenuChecks(output);
        CustomTcProfileChecks(tc);
    }

    static CustomPropertiesPageViewModel CustomTcPropertiesMenuChecks(CustomHomeViewModel home)
    {
        var profile = JsonSerializer.Deserialize<CustomLauncherData>("""
            {
              "CustomMenuButtons": [
                { "Type": "ModProperties", "Page": "Information" },
                { "Type": "ModProperties", "Page": "Versions" },
                { "Type": "ModProperties", "Page": "DLC" },
                { "Type": "ModProperties", "Page": "LaunchOptions" },
                { "Type": "ModProperties", "Page": "IngameSettings" },
                { "Type": "ModProperties", "Page": "LocalFiles" }
              ]
            }
            """)!;
        var menu = profile.CustomMenuButtons!.Select(button => MainViewModel.CreateCustomMenuItem(button, home)).ToArray();
        var pages = menu.Select(item => (item.vm as CustomPropertiesPageViewModel)?.Page);
        Check(pages.SequenceEqual(new MenuPageEntry?[]
            {
                MenuPageEntry.Information, MenuPageEntry.Versions, MenuPageEntry.DLC,
                MenuPageEntry.Options, MenuPageEntry.IngameSettings, MenuPageEntry.Files
            }),
            "all six ModProperties entries in launcher JSON create their embedded menu pages in order");
        Check(menu.Select(item => item.label).SequenceEqual(new[]
            {
                "Information", "Versions & Packages", "DLC", "Launch Options", "Ingame Settings", "Local Files"
            }) && menu.All(item => item.Icon != null && item.tooltip == item.label),
            "ModProperties entries use their page labels and icons when the JSON omits overrides");

        var customPage = MainViewModel.CreateCustomMenuItem(new CustomMenuButton
        {
            Type = "ModProperties", Page = "DLC", Name = "Mission packs", ToolTip = "Manage missions",
            IconPath = "avares://Knossos.NET/Assets/general/menu_home.png"
        }, home);
        Check(customPage.vm is CustomPropertiesPageViewModel { Page: MenuPageEntry.DLC } &&
            customPage.label == "Mission packs" && customPage.tooltip == "Manage missions" &&
            customPage.iconRoute?.EndsWith("menu_home.png", StringComparison.Ordinal) == true && customPage.Icon == null,
            "a Properties menu entry keeps its configured label, tooltip and icon");

        return (CustomPropertiesPageViewModel)menu[0].vm;
    }

    static void CustomTcProfileChecks(Mod tc)
    {
        _ = CustomLauncher.IsCustomMode;
        var launcherData = typeof(CustomLauncher).GetField("data", BindingFlags.NonPublic | BindingFlags.Static)!;
        var original = launcherData.GetValue(null);
        var profile = JsonSerializer.Deserialize<CustomLauncherData>("""
            {
              "ModID": "test-tc",
              "DlcDisplayName": "  Community Mods  ",
              "WindowWidth": null,
              "MinWindowWidth": null,
              "WindowHeight": null,
              "MinWindowHeight": null
            }
            """)!;
        launcherData.SetValue(null, profile);
        try
        {
            Check(CustomLauncher.WindowWidth == 1024 && CustomLauncher.WindowHeight == 540 &&
                CustomLauncher.MinWindowWidth == 900 && CustomLauncher.MinWindowHeight == 500,
                "explicit null dimensions keep the historical defaults");

            var home = new CustomHomeViewModel();
            var menuEntry = MainViewModel.CreateCustomMenuItem(new CustomMenuButton { Type = "ModProperties", Page = "DLC" }, home);
            using var properties = new ModPropertiesViewModel(tc, menuPageEntry: MenuPageEntry.DLC, catalog: new Catalog());
            Check(home.DlcDisplayName == "Community Mods" && menuEntry.label == "Community Mods" &&
                properties.DlcDisplayName == "Community Mods",
                "the Custom TC name applies to the Home shortcut, main menu and Properties navigation");
            Check(properties.Title == tc.title + " — Community Mods" &&
                properties.Dlc.VersionLabel == "Community Mods for version " + tc.version &&
                properties.Dlc.SearchPlaceholder == "Search Community Mods by name or tag",
                "the custom name appears in the Properties window title, DLC page and search field");
            properties.NavigateCommand.Execute(MenuPageEntry.Information);
            Check(properties.Title == tc.title + " Properties",
                "the window uses the standard Properties title on other pages");

            launcherData.SetValue(null, profile with
            {
                DlcDisplayName = "  ", UseNebulaServices = false, WindowWidth = -1, WindowHeight = 725,
                MinWindowWidth = 0, MinWindowHeight = -1
            });
            Check(CustomLauncher.WindowWidth == 1024 && CustomLauncher.WindowHeight == 725 &&
                CustomLauncher.MinWindowWidth == 0 && CustomLauncher.MinWindowHeight == 500,
                "invalid dimensions fall back while overrides and a zero minimum are honored");

            var offlineHome = new CustomHomeViewModel();
            var versions = new CustomPropertiesPageViewModel(offlineHome, MenuPageEntry.Versions);
            versions.Open();
            Check(versions.Properties == null && versions.UnavailableMessage == "Nebula services are disabled for this launcher.",
                "an offline launcher explains why Versions and Packages is unavailable");

            properties.NavigateCommand.Execute(MenuPageEntry.DLC);
            Check(properties.DlcDisplayName == "DLC" && properties.Title == tc.title + " Properties",
                "a blank custom name restores the standard DLC labels");
        }
        finally
        {
            launcherData.SetValue(null, original);
        }
    }

    static void CustomTcTaskMenuChecks(string output)
    {
        var originalView = MainView.instance;
        var tasks = new TaskViewModel();
        tasks.AddMessageTask("Task one");
        tasks.AddMessageTask("Task two");
        var indicator = new TaskInfoButtonViewModel(tasks);
        var taskEntry = new MainViewMenuItem(tasks, null, "Tasks", "Running tasks", TaskIndicator: indicator);
        var homeEntry = new MainViewMenuItem(new CustomHomeViewModel(), "avares://Knossos.NET/Assets/general/menu_home.png", "Home", "Home");
        var view = new MainView();
        var menu = view.FindControl<ListBox>("ButtomList")!;
        var menuToggle = view.FindControl<Button>("MenuToggle")!;
        var host = new Window { Width = 680, Height = 480, Content = view };

        try
        {
            view.Classes.Add("CustomTc");
            host.Show();
            foreach (var taskAtEnd in new[] { false, true })
            {
                menu.SelectedItem = null;
                menu.ItemsSource = taskAtEnd ? new[] { homeEntry, taskEntry } : new[] { taskEntry, homeEntry };
                Pump();
                var row = (ListBoxItem)menu.ContainerFromItem(taskEntry)!;
                var badge = row.GetVisualDescendants().OfType<TaskInfoButtonView>().Single();
                var badgeImage = badge.GetVisualDescendants().OfType<AnimatedImage>().Single();
                var count = badge.GetVisualDescendants().OfType<TextBlock>().Single();
                var pointer = badge.TranslatePoint(new Point(badge.Bounds.Width / 2, badge.Bounds.Height / 2), host)!.Value;

                host.MouseMove(pointer);
                Pump();
                Check(row.IsPointerOver && badgeImage.IsEffectivelyVisible && badgeImage.Source != null && badgeImage.Bounds.Width >= 40 && count.Text == "2",
                    "the task icon and count stay visible over the sidebar hover highlight");

                host.MouseDown(pointer, MouseButton.Left);
                host.MouseUp(pointer, MouseButton.Left);
                host.MouseMove(new Point(80, 16));
                Pump();
                Check(ReferenceEquals(menu.SelectedItem, taskEntry) && row.IsSelected &&
                    badgeImage.IsEffectivelyVisible && badgeImage.Source != null && count.Text == "2",
                    "the task icon and count stay visible when their row is selected");
            }

            Check(menuToggle.TranslatePoint(default, host)?.Y >= 0, "the menu toggle is pinned above the navigation list");
            using var frame = host.CaptureRenderedFrame();
            frame?.Save(Path.Combine(output, "custom-tc-task-menu.png"), PngBitmapEncoderOptions.Default);
        }
        finally
        {
            host.Close();
            MainView.instance = originalView;
        }
    }
}
