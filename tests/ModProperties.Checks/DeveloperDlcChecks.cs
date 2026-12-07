using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Knossos.NET;
using Knossos.NET.Classes;
using Knossos.NET.Models;
using Knossos.NET.ViewModels;
using Knossos.NET.Views;
using System.Reflection;
using System.Text.Json;
using Knet = Knossos.NET.Knossos;

static partial class Program
{
    static void DeveloperDlcChecks(string output)
    {
        const BindingFlags internals = BindingFlags.Static | BindingFlags.NonPublic;
        var settings = Knet.globalSettings;
        var libraries = settings.libraryPaths;
        settings.libraryPaths = new() { output };
        var helper = typeof(Mod).Assembly.GetType("Knossos.NET.Classes.DeveloperDlc")!;
        var dlc = (Mod)helper.GetMethod("Create", internals)!.Invoke(null,
            new object[] { output, "test-voices", "Test Voices", "1.0.0", "test-tc" })!;
        Check(dlc.type == ModType.dlc && dlc.devMode && dlc.isPrivate &&
              dlc.packages.Single() is { name: "core", status: "required", folder: "core" } &&
              Directory.Exists(Path.Combine(output, "dlc", "test-voices-1.0.0", "core", "data")),
            "creating a DLC creates one private core workspace under the library dlc folder");
        Pump((Task)typeof(Knet).GetMethod("FolderSearchRecursive", internals)!
            .Invoke(null, new object[] { output, true, 0 })!);
        var local = (List<Mod>)typeof(Knet).GetMethod("GetInstalledDlcs", internals)!
            .Invoke(null, new object[] { dlc.id })!;
        Check(local.Count == 1 && !Knet.GetInstalledModList(null).Any(mod => mod.id == dlc.id),
            "the library scan reloads local DLC without exposing it as a normal installed mod");
        dlc = local.Single();

        Mod Register(string id, string version, ModType type, string? parent)
        {
            var folder = id + "-" + version;
            var mod = new Mod
            {
                id = id, title = id, version = version, type = type, parent = parent, installed = true,
                fullPath = Directory.CreateDirectory(Path.Combine(output, folder)).FullName + Path.DirectorySeparatorChar,
                folderName = folder, modFlag = new() { id }
            };
            Knet.AddMod(mod);
            return mod;
        }

        var root = Register("test-tc", "1.0.0", ModType.tc, "test-tc");
        var targetOld = Register("test-missions", "1.0.0", ModType.mod, root.id);
        var target = Register(targetOld.id, "2.0.0", ModType.mod, root.id);
        var otherRoot = Register("other-tc", "1.0.0", ModType.tc, null);
        target.modSettings.customBuildId = "DirectExec";
        target.modSettings.customBuildVersion = "99.0.0";
        target.modSettings.customBuildExec = Environment.ProcessPath!;
        var dev = new DeveloperModsViewModel();
        dev.AddMod(dlc);
        var view = new DeveloperModsView { DataContext = dev, Margin = new Thickness(150, 46, 0, 0) };
        var host = new Window { Width = 1280, Height = 720, Content = view };
        host.DataTemplates.Add(new ViewLocator());
        host.Show();
        Pump();
        try
        {
            var editor = view.GetVisualDescendants().OfType<DevModEditorView>().Single();
            var filter = view.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetName(box) == "Filter project type");
            filter.SelectedIndex = 4;
            Pump();
            Check(dev.VisibleMods.SequenceEqual(new[] { dlc }), "the DLC filter lists the local DLC project");
            Check(editor.GetVisualDescendants().OfType<Button>()
                      .Any(button => Equals(button.Content, "Upload to Dev Nebula") && button.IsEffectivelyVisible)
                && !editor.GetVisualDescendants().OfType<Button>()
                      .Any(button => Equals(button.Content, "Install locally") && button.IsEffectivelyVisible),
                "DLC Versions offers dev upload and omits remote install");
            editor.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 2;
            Pump();
            var packages = editor.GetVisualDescendants().OfType<DevDlcPackagesView>().Single();
            ComboBox Picker(string name) => packages.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetName(box) == name);
            var compatible = Picker("Compatible target");
            var testTarget = Picker("Local test target");
            IEnumerable<DevDlcPackagesViewModel.TargetChoice> Choices(ComboBox box) =>
                box.Items.OfType<DevDlcPackagesViewModel.TargetChoice>();
            Check(Choices(testTarget).Select(option => option.Mod).ToHashSet().SetEquals(new[] { root, targetOld, target })
                && !Choices(testTarget).Any(option => option.Mod == otherRoot),
                "without selectors the target picker includes the parent and its installed mods only");
            compatible.SelectedItem = Choices(compatible).Single(option => option.Mod == target);
            packages.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Add target"))
                .Command!.Execute(null);
            Pump(Task.Delay(450));
            Check(Choices(testTarget).Select(option => option.Mod).ToHashSet().SetEquals(new[] { targetOld, target }) &&
                new Mod(dlc.fullPath, dlc.folderName).packages.Single().dependencies!.Single().id == target.id,
                "adding a compatible ID saves it in core and offers all installed versions of that ID for testing");
            testTarget.SelectedItem = Choices(testTarget).Single(option => option.Mod == target);
            Pump();
            var reopened = new Mod(dlc.fullPath, dlc.folderName);
            Check(reopened.modSettings.DlcTestTarget == target.id && reopened.modSettings.DlcTestTargetVersion == target.version
                && editor.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, "Play") && button.IsEffectivelyVisible),
                "the exact local test version is saved and Play uses its FSO build");
            var tile = editor.FindControl<Border>("ProjectTile")!;
            var pickerBottom = testTarget.TranslatePoint(new Point(0, testTarget.Bounds.Height), editor);
            Check(tile.Bounds.Width > tile.Bounds.Height && pickerBottom is { } bottom && bottom.Y < editor.Bounds.Height - 8,
                "the DLC tile stays landscape and the test selector fits at 1280x720");
            host.InvalidateVisual();
            Pump();
            using var preview = host.CaptureRenderedFrame();
            preview?.Save(Path.Combine(output, "developer-dlc-packages.png"));

            editor.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 1;
            Pump();
            var details = editor.GetVisualDescendants().OfType<DevModDetailsView>().Single();
            var detailsTile = details.FindControl<Image>("TilePreview")!;
            Check(detailsTile.Bounds.Width == 168 && detailsTile.Bounds.Height == 112
                && detailsTile.Stretch == Avalonia.Media.Stretch.UniformToFill
                && detailsTile.Source is { } fallback && fallback.Size.Width < fallback.Size.Height,
                "DLC Details crops the existing portrait fallback into a 3:2 preview");
            details.GetVisualDescendants().OfType<ScrollViewer>().First().Offset = new Vector(0, 200);
            host.InvalidateVisual();
            Pump();
            using var detailsPreview = host.CaptureRenderedFrame();
            detailsPreview?.Save(Path.Combine(output, "developer-dlc-details.png"));

            var resolveBuild = helper.GetMethod("ResolveTestBuild", internals)!;
            Check(((FsoBuild)resolveBuild.Invoke(null, new[] { dlc, target })!).directExec == target.modSettings.customBuildExec,
                "Mod Default inherits the target's executable");
            dlc.modSettings.customBuildId = "DirectExec";
            dlc.modSettings.customBuildVersion = "99.0.0";
            dlc.modSettings.customBuildExec = Path.Combine(output, "local-override.exe");
            Check(((FsoBuild)resolveBuild.Invoke(null, new[] { dlc, target })!).directExec == dlc.modSettings.customBuildExec,
                "a DLC editor build override takes precedence for its test launch");

            var serialize = typeof(Nebula).GetMethod("SerializeUploadMetadata", internals)!;
            dlc.tags = "voices, missions";
            dlc.tile = "uploaded-image-checksum";
            using var payload = JsonDocument.Parse((string)serialize.Invoke(null, new object[] { dlc, true })!);
            var doc = payload.RootElement;
            var selector = doc.GetProperty("packages")[0].GetProperty("dependencies")[0];
            Check(doc.GetProperty("type").GetString() == "dlc" && doc.GetProperty("tags").GetString() == dlc.tags
                && selector.GetProperty("id").GetString() == target.id && selector.EnumerateObject().Count() == 1
                && !doc.TryGetProperty("mod_flag", out _) && !doc.TryGetProperty("cmdline", out _)
                && !doc.TryGetProperty("banner", out _) && !doc.TryGetProperty("dlc_test_target", out _)
                && !doc.TryGetProperty("custom_build", out _),
                "the API V1 payload uses ID-only selectors and omits local launch settings");
            using var preflight = JsonDocument.Parse((string)serialize.Invoke(null, new object[] { dlc, false })!);
            Check(!preflight.RootElement.TryGetProperty("tile", out _) && doc.GetProperty("tile").GetString() == dlc.tile,
                "preflight omits the local tile and the release sends its uploaded checksum");
            CheckDlcBootstrap(output, dlc, target);
        }
        finally
        {
            host.Close();
            settings.libraryPaths = libraries;
        }
    }

    static void CheckDlcBootstrap(string output, Mod dlc, Mod target)
    {
        var assembly = typeof(Mod).Assembly;
        var launchType = assembly.GetType("Knossos.NET.Classes.FsoModLaunch")!;
        var launch = launchType.GetMethod("Create")!.Invoke(null, new object[] { target, new List<Mod>(), false })!;
        launch = launchType.GetMethod("WithDeveloperDlc", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(launch, new[] { target, dlc })!;
        var run = assembly.GetType("Knossos.NET.Classes.FsoBootstrap")!
            .GetMethod("RunDeveloperDlcAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        var workingFolder = (string)launchType.GetProperty("WorkingFolder")!.GetValue(launch)!;
        var report = Path.Combine(workingFolder, CapturedArgumentsFile);
        var flags = Path.Combine(workingFolder, FlagsResponseFile);
        var settings = Knet.globalSettings;
        var oldPrefix = settings.prefixCMD;
        try
        {
            settings.prefixCMD = $"dotnet \"{typeof(Program).Assembly.Location}\" {CaptureBootstrapLaunchOption}";
            var build = new FsoBuild(Environment.ProcessPath!);
            var confirmations = 0;
            Task<FsoResult> Start(bool allowLimited) => (Task<FsoResult>)run.Invoke(null, new object[]
            {
                build, FsoExecType.Release, "-window", target, launch,
                (Func<Task<bool>>)(() => { confirmations++; return Task.FromResult(allowLimited); })
            })!;

            File.WriteAllText(flags, JsonSerializer.Serialize(new { bootstrap_version = 1, pref_path = Path.Combine(output, "prefs") }));
            var result = Start(false);
            Pump(result);
            Pump(WaitForCapturedArgumentsAsync(report));
            var args = JsonSerializer.Deserialize<string[]>(File.ReadAllText(report))!;
            using var manifest = JsonDocument.Parse(File.ReadAllText(args[^1]));
            var roots = manifest.RootElement.GetProperty("roots");
            Check(result.Result.IsSuccess && confirmations == 0 && args[1] == "-bootstrap"
                && manifest.RootElement.GetProperty("mod_id").GetString() == target.id
                && roots[0].GetProperty("metadata").GetProperty("id").GetString() == dlc.id
                && roots[1].GetProperty("metadata").GetProperty("id").GetString() == target.id,
                "bootstrap launches with the target's primary ID and mounts the DLC first");

            File.Delete(report);
            File.WriteAllText(flags, "{}");
            Pump(Start(false));
            Check(confirmations == 1 && !File.Exists(report), "declining the limited mode does not start FSO");
            result = Start(true);
            Pump(result);
            Pump(WaitForCapturedArgumentsAsync(report));
            args = JsonSerializer.Deserialize<string[]>(File.ReadAllText(report))!;
            Check(result.Result.IsSuccess && confirmations == 2 && args[1] == "-mod"
                && args[2].Split(',').SequenceEqual(new[] { target.folderName, Path.GetRelativePath(workingFolder, Path.Combine(dlc.fullPath, "core")) }),
                "limited mode launches after confirmation with the target before the DLC");
        }
        finally
        {
            settings.prefixCMD = oldPrefix;
        }
    }
}
