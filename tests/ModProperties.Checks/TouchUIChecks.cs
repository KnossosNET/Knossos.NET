using Avalonia.Controls;
using Knossos.NET;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Settings;
using Knossos.NET.Classes.TouchUI;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.Templates.ModEditor;
using Knossos.NET.ViewModels.TouchUI;
using Knossos.NET.Views.TouchUI;
using System.Text.Json;
using Knet = Knossos.NET.Knossos;

static partial class Program
{
    static void TouchUIChecks(string output)
    {
        var shared = TouchLayout.CreateDefault();
        Check(shared.InitialHudMode == 1 && TouchLayout.Parse("{\"elements\":[]}").InitialHudMode == 1,
            "the built-in TouchUI and layouts without an initial level start at level 1");
        var legacy = TouchLayout.Parse("""
            {"initialHudMode":0,"codeMap":{"10":[2001]},"buttons":{"btnF1":{"label":"Enter","codes":[1040]}}}
            """);
        Check(shared.Elements.Count == 6 && legacy.InitialHudMode == 0 &&
            legacy.Elements[0].Buttons[0].Codes!.SequenceEqual(new[] { 2001 }) &&
            legacy.Elements[0].Buttons[1].Label == "Enter" && legacy.CodeMap == null,
            "TouchUI resolves legacy remaps against the same built-in layout used by Android");
        Check(TouchLayout.Parse(shared.ToJson()).Elements.First(element => element.Type == TouchElement.Joystick).RingAction?.Label == "TAB",
            "TouchUI round-trips joystick, radial and button actions");
        Check(TouchLayout.Parse("{\"elements\":[]}").Elements.Count == 0, "empty TouchUI layout preserves only the runtime level switch");
        try
        {
            TouchLayout.Parse("{\"initialHudMode\":4}");
            throw new InvalidOperationException("TouchUI accepted an invalid initial level.");
        }
        catch (JsonException) { }

        var mod = Make("touch-ui-test", "1.0.0",
            new ModPackage { folder = "Core", name = "Core", status = "required" },
            new ModPackage { folder = "Alt", name = "Alt", status = "required" },
            new ModPackage { folder = "Vp", name = "VP", status = "required", isVp = true },
            new ModPackage { folder = "Optional", name = "Optional", status = "optional" },
            new ModPackage { folder = "../Outside", name = "Outside", status = "required" });
        mod.fullPath = Path.Combine(output, "touch-ui");
        mod.devMode = true;
        mod.installed = true;
        var targets = TouchProfiles.GetPackages(mod);
        Check(targets.Select(target => target.Name).SequenceEqual(new[] { "Alt", "Core" }), "TouchUI authoring accepts required loose packages within the active mod version");
        var target = targets[1];
        var alias = Path.Combine(Path.GetDirectoryName(target.Path)!, "touch_ui.json");
        Directory.CreateDirectory(Path.GetDirectoryName(alias)!);
        File.WriteAllText(alias, "{\"initialHudMode\":2,\"elements\":[]}");
        Check(TouchLayout.Parse(TouchProfiles.GetLaunchJson(mod)!).InitialHudMode == 2,
            "automatic TouchUI selection uses a mod's underscore filename from its development package");
        TouchProfiles.SaveModLayout(mod, targets[0], alias, legacy);
        Check(File.Exists(targets[0].Path) && !File.Exists(alias), "moving a mod TouchUI layout writes the canonical path in the selected package");
        Check(Knet.globalSettings.TrySetTouchProfile(mod.id, TouchProfiles.BuiltIn) && TouchProfiles.GetLaunchJson(mod) == null,
            "explicit built-in TouchUI selection overrides a provided mod layout");

        var userId = TouchProfiles.SaveUserLayout(null, "Shared test layout", shared);
        var profilePath = Path.Combine(KnUtils.GetKnossosDataFolderPath(), "touch-profiles", userId + ".json");
        try
        {
            var otherMod = Make("another-touch-ui-test", "1.0.0");
            Check(TouchProfiles.GetChoices(otherMod).Any(choice => choice.Id == userId) &&
                Knet.globalSettings.TrySetTouchProfile(mod.id, userId) &&
                Knet.globalSettings.TrySetTouchProfile(otherMod.id, userId) &&
                TouchLayout.Parse(TouchProfiles.GetLaunchJson(otherMod)!).ProfileName == "Shared test layout",
                "TouchUI user profiles can be applied from multiple mods");
            var reloaded = new GlobalSettings();
            reloaded.Load();
            Check(reloaded.GetTouchProfile(mod.id) == userId, "TouchUI selection survives reloading launcher settings");
            File.WriteAllText(profilePath, "invalid");
            Check(TouchLayout.Parse(TouchProfiles.GetLaunchJson(mod)!).InitialHudMode == legacy.InitialHudMode,
                "an invalid user profile falls back to the mod layout");
        }
        finally
        {
            File.Delete(profilePath);
            Knet.globalSettings.TrySetTouchProfile(mod.id, null);
            Knet.globalSettings.TrySetTouchProfile("another-touch-ui-test", null);
        }

        TouchUIDlcChecks(output, mod);

        var editor = new TouchEditorViewModel(mod, developer: true);
        var view = new TouchEditorView { DataContext = editor };
        var window = new Window { Width = 1080, Height = 740, Content = view };
        window.Show();
        try
        {
            editor.AddElement(TouchElement.Button);
            view.DataContext = null;
            view.DataContext = editor;
            Pump();
            var inspector = view.FindControl<Border>("ControlsPanel")!;
            var preview = view.FindControl<TouchPreview>("Preview")!;
            Check(Grid.GetColumn(inspector) == 1 && preview.Bounds.Width > 0 && preview.LayoutProfile == editor.Layout,
                "TouchUI renders a live preview beside the inspector at desktop width");
            window.Width = 360;
            Pump();
            Check(Grid.GetColumn(inspector) == 0 && Grid.GetRow(inspector) == 1 && preview.Bounds.Width <= 360,
                "TouchUI stacks the preview and inspector at phone width");
        }
        finally { window.Close(); }
    }

    static void TouchUIDlcChecks(string output, Mod mod)
    {
        var dlc = DeveloperDlc.Create(output, "touch-ui-dlc", "Flight controls", "1.0.0", mod.id);
        Knet.AddMod(dlc);
        try
        {
            using var developer = new DevModEditorViewModel(dlc) { TabIndex = 5 };
            var author = developer.TouchEditor!;
            Check(developer.CanEditTouchUI && author.Package?.Name == DeveloperDlc.Core,
                "the DLC developer editor exposes TouchUI with the required loose core package");
            author.Layout.InitialHudMode = 2;
            author.SaveModLayout(null);
            var layoutPath = Path.Combine(DeveloperDlc.GetContentPath(dlc), "data", "launcher", TouchProfiles.FileName);
            Check(Directory.EnumerateFiles(DeveloperDlc.GetContentPath(dlc), "*", SearchOption.AllDirectories).Single() == layoutPath
                && DeveloperDlc.ValidateForUpload(dlc) == null, "a publishable DLC can contain just a TouchUI file");

            using var properties = new ModPropertiesViewModel(mod, menuPageEntry: ModPropertiesViewModel.MenuPageEntry.DLC);
            void ToggleDlc() => properties.Dlc.VisibleDlcs.Single(row => row.Id == dlc.id).ToggleCommand.Execute(null);
            var profiles = new TouchEditorViewModel(mod, developer: false);
            var view = new TouchEditorView { DataContext = profiles };
            Check(!profiles.Choices.Any(choice => TouchProfiles.IsDlcChoice(choice.Id)), "disabled DLC layouts are excluded");
            ToggleDlc();
            var window = new Window { Width = 420, Height = 720, Content = view };
            window.Show();
            try { Pump(); }
            finally { window.Close(); }
            var choice = profiles.Choices.Single(choice => TouchProfiles.IsDlcChoice(choice.Id));
            Check(choice.Name == "DLC · Flight controls" && TouchLayout.Parse(TouchProfiles.GetLaunchJson(mod)!).InitialHudMode == 0,
                "opening TouchUI lists a newly enabled DLC while the mod layout stays active");
            profiles.SelectProfile(choice);
            Check(profiles.Layout.InitialHudMode == 2 && profiles.UseChoice() &&
                TouchLayout.Parse(TouchProfiles.GetLaunchJson(mod, [mod, dlc])!).InitialHudMode == 2 &&
                TouchProfiles.GetLaunchJson(mod, [mod]) == null,
                "an explicitly selected DLC profile applies when its DLC is included in the launch");

            var json = File.ReadAllText(layoutPath);
            File.Delete(layoutPath);
            profiles.RefreshProfiles();
            Check(profiles.Choice?.Id == TouchProfiles.BuiltIn && profiles.Layout.InitialHudMode == 1 &&
                TouchProfiles.GetLaunchJson(mod) == null && !TouchProfiles.TryUseChoice(mod, choice),
                "a missing DLC layout falls back to the built-in profile even when the mod supplies a layout");
            File.WriteAllText(layoutPath, json);
            ToggleDlc();
            profiles.RefreshProfiles();
            Check(Knet.globalSettings.GetTouchProfile(mod.id) == TouchProfiles.BuiltIn &&
                !profiles.Choices.Any(choice => TouchProfiles.IsDlcChoice(choice.Id)) && TouchProfiles.GetLaunchJson(mod) == null,
                "disabling the selected DLC removes its layout and saves the built-in choice");
            ToggleDlc();
            profiles.RefreshProfiles();
            Check(profiles.Choices.Any(option => option.Id == choice.Id) && TouchProfiles.GetLaunchJson(mod) == null,
                "re-enabling the DLC restores its profile to the list for explicit selection");
        }
        finally
        {
            Knet.globalSettings.TrySetTouchProfile(mod.id, null);
            Knet.RemoveMod(dlc);
        }
    }
}
