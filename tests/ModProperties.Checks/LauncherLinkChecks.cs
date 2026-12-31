using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using IniParser;
using Knossos.NET;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Launcher;
using Knossos.NET.Classes.ModProperties;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Settings;
using Knossos.NET.Launcher;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.Fso;
using Knossos.NET.Views;
using Knossos.NET.Views.Fso;

static partial class Program
{
    static void LauncherLinkChecks(string output)
    {
        var settings = JsonSerializer.Deserialize<GlobalSettings>("{}")!;
        Check(settings.singleInstance && settings.openFsoLinks, "older settings enable single instance and FSO links by default");
        settings = JsonSerializer.Deserialize<GlobalSettings>("""{"singleInstance":false,"openFsoLinks":false}""")!;
        Check(!settings.singleInstance && !settings.openFsoLinks, "saved opt-outs override the defaults");
        const string link = "fso://open/Blue_Planet";
        Check(LauncherLink.TryParse(link, out var parsed) && parsed.Id == "Blue_Planet", "Nebula link preserves the case of the mod ID");
        Check(LauncherLink.TryParse("FSO://OPEN/Blue%5FPlanet/", out parsed) && parsed.Id == "Blue_Planet", "link decodes escaped ID characters");
        Check(LauncherLink.TryParse("fso://focus", out parsed) && parsed is { Action: LauncherLinkAction.Focus, Id: null },
            "legacy focus link has no mod ID");

        foreach (var (route, action) in new[]
        {
            ("open", LauncherLinkAction.Information), ("versions", LauncherLinkAction.Versions), ("dlc", LauncherLinkAction.Dlc),
            ("launch-options", LauncherLinkAction.Options), ("local-files", LauncherLinkAction.Files),
            ("ingame-settings", LauncherLinkAction.IngameSettings), ("touch-ui", LauncherLinkAction.TouchUi),
            ("install", LauncherLinkAction.Install), ("play", LauncherLinkAction.Play)
        })
        {
            Check(LauncherLink.TryParse($"fso://{route}/Blue_Planet?version=1.0.0+build", out parsed) &&
                parsed.Action == action && parsed.Version == "1.0.0+build", $"{route} accepts an exact version with build metadata");
        }
        Check(LauncherLink.TryParse("fso://play/Blue_Planet", out parsed) &&
            parsed is { EngineId: null, EngineVersion: null, EngineType: FsoExecType.Release }, "plain play uses the mod's engine and Release executable");
        Check(LauncherLink.TryParse("fso://play/Blue_Planet?version=1.0.0&engine=Test_Engine&engineversion=24.2.0&enginetype=QtFredDebug", out parsed) &&
            parsed is { Id: "Blue_Planet", Version: "1.0.0", EngineId: "Test_Engine", EngineVersion: "24.2.0", EngineType: FsoExecType.QtFredDebug },
            "play preserves independent mod and engine versions and the selected executable type");
        Check(LauncherLink.TryParse("fso://play/Blue_Planet?engineversion=24.2.0", out parsed) && parsed.EngineId == "FSO",
            "an engine version without an ID selects FSO");
        Check(LauncherLink.TryParse("fso://play/Blue_Planet?enginetype=fred2debug", out parsed) &&
            parsed is { EngineId: null, EngineType: FsoExecType.Fred2Debug }, "selecting an executable does not override the mod's engine");
        const string pxo = "fso://config/pxo?login=1234&password=abcdefghijkl";
        Check(LauncherLink.TryParse(pxo, out parsed) && parsed is { Action: LauncherLinkAction.ConfigurePxo, PxoLogin: "1234", PxoPassword: "abcdefghijkl" }
            && !parsed.ToString()!.Contains("abcdefghijkl"), "PXO fields parse without appearing in the request description");

        foreach (var invalid in new[]
        {
            "knossos://open/Blue_Planet", "fso://open/", "fso://open/Blue_Planet?install=true",
            "fso://open/Other/../Blue_Planet", "fso://open/Other%2FBlue_Planet", "fso://open/Blue_Planet#version",
            "fso://open/Blue_Planet\" -playmod Blue_Planet", "fso://open/" + new string('a', LauncherLink.MaxLength),
            "fso://install/Blue_Planet?enginetype=fred2", "fso://play/Blue_Planet?enginetype=flags", "fso://play/Blue_Planet?enginetype=4",
            "fso://play/Blue_Planet?version=1&VERSION=2", "fso://play/Blue_Planet?engine=Other%2fEngine",
            "fso://play/Blue_Planet?engineversion=..", "fso://dlc/Blue_Planet?version=1%2", "fso://focus?version=1.0.0",
            "knossos://config/pxo?login=1234&password=abcdefghijkl", "fso://config/pxo?login=1234",
            "fso://config/pxo?login=1234&password=abc%0Adefghijk", "fso://config/other?login=1234&password=abcdefghijkl",
        })
            Check(!LauncherLink.TryParse(invalid, out _), "invalid FSO link is rejected");

        var profile = "launcher-check-" + Guid.NewGuid().ToString("N");
        using var messages = new BlockingCollection<string?>();
        using (var primary = new DesktopLauncherInstance(profile, messages.Add))
        {
            Check(primary.StartOrForward(null), "first process owns the launcher profile");
            ForwardFromChild(profile, link);
            Check(messages.TryTake(out var received, TimeSpan.FromSeconds(5)) && received == link,
                "second process delivers its URI to the primary");
            ForwardFromChild(profile, pxo);
            Check(messages.TryTake(out received, TimeSpan.FromSeconds(5)) && received == pxo,
                "instance forwarding preserves the PXO request");
            ForwardFromChild(profile, null);
            Check(messages.TryTake(out received, TimeSpan.FromSeconds(5)) && received == null,
                "plain second launch activates the primary");
        }
        using var restarted = new DesktopLauncherInstance(profile, _ => { });
        Check(restarted.StartOrForward(null), "a new process can own the profile after the primary exits");

        CheckLauncherLinkSettingsLayout();
        CheckLinkedPackageVersion();
        CheckLinkedDlcAndEnginePackages();
        CheckPxoSettingsFile(output);
    }

    static void CheckLinkedDlcAndEnginePackages()
    {
        var dlc = Make("link-dlc", "1.0.0", Pkg("core", "required"));
        dlc.type = ModType.dlc;
        dlc.parent = "link-target";
        var prepare = DlcInstallation.PrepareAsync(dlc, new Catalog { CanDevelop = false }, CancellationToken.None);
        Pump(prepare);
        Check(prepare.Result is { devMode: false } install && install.packages.Single().isSelected &&
            !ReferenceEquals(install.packages[0], dlc.packages[0]), "a standalone DLC link prepares its own Core package selection");

        var rejected = DlcInstallation.PrepareAsync(dlc, new Catalog(), CancellationToken.None, Make("other-target", "1.0.0"));
        Pump(rejected);
        Check(rejected.Result == null, "a target-specific DLC download still checks target compatibility");

        var environment = (KnUtils.IsWindows ? "windows" : KnUtils.IsLinux ? "linux" : "macosx") + " && " +
            (KnUtils.CpuArch == "X64" ? "X86_64" : KnUtils.CpuArch == "Arm64" ? "ARM64" : "X86");
        var game = Pkg("Game", "required");
        game.environment = environment;
        game.executables = [new() { file = "game.exe", label = "release" }];
        var editor = Pkg("Editor", "optional");
        editor.environment = environment;
        editor.executables = [new() { file = "editor.exe", label = "qtfreddebug" }];
        var engine = Make("link-engine", "1.0.0", game, editor);
        engine.type = ModType.engine;
        var picker = new BuildPackagesViewModel(new BuildPackagesView(), engine.title, engine, null, FsoExecType.QtFredDebug);
        Check(picker.GetSelectedPackages().SetEquals([(editor.name, editor.folder)]),
            "the engine picker selects a compatible package for the requested executable type");
    }

    static void CheckPxoSettingsFile(string output)
    {
        var folder = Directory.CreateDirectory(Path.Combine(output, "pxo-link-preferences")).FullName;
        var ini = Path.Combine(folder, "fs2_open.ini");
        File.WriteAllText(ini, "[Default]\nLanguage=English\n[PXO]\nLogin=9000\nPassword=oldpasswordx\n");
        Check(GlobalSettings.TryWritePxoCredentials(ini, "1234", "abcdefghijkl"),
            "PXO link persistence writes the FSO settings file");
        var saved = new FileIniDataParser().ReadFile(ini);
        Check(saved["PXO"]["Login"] == "1234" && saved["PXO"]["Password"] == "abcdefghijkl"
            && saved["Default"]["Language"] == "English", "PXO persistence keeps unrelated FSO settings");
        Check(!GlobalSettings.TryWritePxoCredentials(folder, "1234", "abcdefghijkl")
            && Directory.GetFiles(output, "pxo-link-preferences.*.tmp").Length == 0,
            "a failed PXO save cleans up its temporary settings file");
    }

    static void CheckLinkedPackageVersion()
    {
        var older = Make("link-mod", "1.0.0", Pkg("Core", "required"));
        var newer = Make("link-mod", "2.0.0", Pkg("Core", "required"));
        var catalog = new Catalog { PendingVersions = new TaskCompletionSource<List<Mod>>(TaskCreationOptions.RunContinuationsAsynchronously) };
        catalog.Available.AddRange([older, newer]);
        var model = new ModPropertiesViewModel(older, menuPageEntry: ModPropertiesViewModel.MenuPageEntry.Versions, catalog: catalog);
        try
        {
            model.Versions.SelectLinkedVersion(older.version);
            catalog.PendingVersions.SetResult([older, newer]);
            Pump(model.Versions.CurrentLoad);
            Check(model.Versions.Root?.Mod.version == older.version,
                "a link selects the requested older published version when the catalog finishes loading");
        }
        finally
        {
            model.TryClose();
        }
    }

    static void CheckLauncherLinkSettingsLayout()
    {
        var settings = new GlobalSettingsViewModel { ExpandKnossosSettings = true };
        var view = new GlobalSettingsView { DataContext = settings };
        var window = new Window { Width = 1120, Height = 720, Content = view };
        window.Show();
        try
        {
            Pump();
            var toggles = view.GetVisualDescendants().OfType<ToggleSwitch>().ToList();
            var singleInstance = toggles.Single(toggle => AutomationProperties.GetName(toggle) == "Use a single launcher instance");
            var fsoLinks = toggles.Single(toggle => AutomationProperties.GetName(toggle) == "Open fso:// links");
            Check(singleInstance.IsChecked == true && fsoLinks.IsChecked == true && fsoLinks.IsEnabled,
                "both settings are enabled in the standard launcher");

            foreach (var width in new[] { 1120, 360 })
            {
                window.Width = width;
                Pump();
                foreach (var toggle in new[] { singleInstance, fsoLinks })
                    Check(toggle.TranslatePoint(new Point(toggle.Bounds.Width, 0), view)?.X <= width,
                        $"launcher settings fit at {width}px");
            }

            singleInstance.IsChecked = false;
            Pump();
            Check(!fsoLinks.IsEnabled, "FSO link setting becomes unavailable when single instance is turned off");
        }
        finally
        {
            window.Close();
        }
    }

    static void ForwardFromChild(string profile, string? link)
    {
        var executable = Environment.ProcessPath!;
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--forward-launcher-check");
        start.ArgumentList.Add(profile);
        if (link != null) start.ArgumentList.Add(link);

        using var child = Process.Start(start)!;
        if (!child.WaitForExit(10000))
        {
            child.Kill();
            throw new TimeoutException("The launcher check process did not exit.");
        }
        Check(child.ExitCode == 0, "second process exits after forwarding");
    }

    static bool ForwardLauncherCheck(string[] args)
    {
        if (args.Length < 2 || args[0] != "--forward-launcher-check") return false;
        using var instance = new DesktopLauncherInstance(args[1], _ => { });
        Environment.ExitCode = instance.StartOrForward(args.ElementAtOrDefault(2)) ? 1 : 0;
        return true;
    }
}
