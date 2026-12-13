using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Settings;
using Knossos.NET.ViewModels;
using Knossos.NET.Views;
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
        File.WriteAllText(json, """{"WindowTitle":"Updated","HomeBackgroundImage":"media/background.png","DeveloperMode":"DlcOnly","UseNebulaDevelopmentServer":false}""");
        var applied = updates.TryApply(tc, tc.id, useDevelopmentServer: true)!;
        Check(applied.ModID == tc.id && applied.WindowTitle == "Updated" && applied.DeveloperMode == "DlcOnly",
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

        var home = new CustomHomeViewModel { WelcomeHtml = null, Installed = true };
        var homeView = new CustomHomeView { DataContext = home };
        var window = new Window { Width = 680, Height = 540, Content = homeView };
        window.Show();
        Pump();
        Check(homeView.Classes.Contains("Futuristic") && homeView.FindControl<Button>("ButtonDetails")!.IsEffectivelyVisible,
            "the Futuristic home shows its installed Properties actions");
        Check(!homeView.FindControl<Button>("ButtonLocalFiles")!.IsEffectivelyVisible,
            "new Home shortcuts are opt-in");
        Check(homeView.FindControl<Button>("ButtonLaunch")!.Bounds.Width > 0, "Home actions fit a compact Desktop window");
        using (var frame = window.CaptureRenderedFrame())
            frame?.Save(Path.Combine(output, "custom-tc-home.png"), PngBitmapEncoderOptions.Default);
        window.Close();

        var model = new ModPropertiesViewModel(tc, menuPageEntry: MenuPageEntry.Information, catalog: new Catalog());
        var embedded = new CustomPropertiesPageViewModel(home, MenuPageEntry.Information) { Properties = model };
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
    }
}
