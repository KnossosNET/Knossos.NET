using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using Knossos.NET;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Settings;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.Fso;
using Knossos.NET.ViewModels.Templates.Fso;
using Knossos.NET.ViewModels.Templates.Mods;
using Knossos.NET.ViewModels.Templates.Tasks;
using Knossos.NET.Views;
using Knossos.NET.Views.Fso;
using Knossos.NET.Views.Templates.Fso;
using Knossos.NET.Views.Templates.Mods;
using Knossos.NET.Views.Windows;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Knet = Knossos.NET.Knossos;

partial class Program
{
    private static void EngineViewChecks(string output)
    {
        var previous = FsoBuildsViewModel.Instance;
        try
        {
            var builds = new FsoBuildsViewModel();
            EngineWineRetryChecks();
            var os = KnUtils.IsWindows ? "windows" : KnUtils.IsMacOS ? "macosx" : "linux";
            var arch = KnUtils.CpuArch switch
            {
                "X64" => "x86_64",
                "Arm64" => "arm64",
                "RiscV64" => "riscv64",
                _ => "x86"
            };
            var foreignOs = KnUtils.IsWindows ? "linux" : "windows";
            Mod Release(string id, params string[] platforms) => new()
            {
                id = id,
                title = id,
                type = ModType.engine,
                stability = "stable",
                version = "25.0.0",
                lastUpdate = "2026-01-01",
                CatalogCompatibility = platforms
            };

            var native = Release("FSO", $"{os} && {arch}", $"{foreignOs} && arm64");
            var foreign = Release("FSO", $"{foreignOs} && arm64");
            foreign.version = "24.0.0";
            var developer = Release("developer-engine", $"{foreignOs} && arm64");
            var unknown = Release("unknown-engine");
            builds.BulkLoadNebulaBuilds(new() { native, foreign, developer, unknown });
            builds.SetDeveloperAccess(new[] { developer.id });
            var custom = builds.CustomItems.Single(row => row.CompareIdAndVersionToMod(developer));
            Check(custom.HasWriteAccess && custom.CanInstall, "a developer can choose developer install mode for a foreign platform");
            Check(builds.VisibleItems.Count == 1 && builds.VisibleItems[0].CompareIdAndVersionToMod(native),
                "Engine shows native releases by default and retains the other catalog releases");
            builds.SelectedChannel = FsoStability.Custom;
            Check(builds.VisibleItems.SequenceEqual(new[] { custom }), "Custom shows accessible developer releases by default");
            builds.ShowIncompatible = true;
            Check(builds.VisibleItems.Count == 2, "the incompatible filter includes releases with incomplete metadata");
            builds.SetDeveloperAccess(null);
            Check(!custom.HasWriteAccess && !custom.CanInstall, "signing out removes developer-only installation");
            builds.ShowIncompatible = false;
            builds.SelectedChannel = FsoStability.Stable;

            var row = new FsoBuildItemView { DataContext = builds.VisibleItems.Single() };
            var view = new FsoBuildsView { DataContext = builds };
            var host = new Window { Width = 1000, Height = 760, Content = view };
            host.Show();
            Pump();
            Check(view.Bounds.Width > 660, "Engine page measures at desktop width");
            var channelTabs = view.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("tabHeader")).ToArray();
            Check(channelTabs.Length == 4 && channelTabs.All(tab => tab.FontSize == 16 && tab.Bounds.Height >= 44),
                "Engine tabs use the shared Futuristic tab size");
            var engineUnderline = channelTabs[0].BorderBrush;

            var toolbar = view.FindControl<WrapPanel>("EngineToolbar")!;
            var filter = toolbar.Children.OfType<CheckBox>().First();
            var indicator = filter.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "NormalRectangle");
            var label = filter.GetVisualDescendants().OfType<ContentPresenter>().Single();
            var indicatorCenter = indicator.TranslatePoint(new Point(0, indicator.Bounds.Height / 2), filter)!.Value.Y;
            var labelCenter = label.TranslatePoint(new Point(0, label.Bounds.Height / 2), filter)!.Value.Y;
            Check(Math.Abs(indicatorCenter - labelCenter) <= 1,
                $"the Engine toolbar checkbox indicator and label align vertically ({indicatorCenter} and {labelCenter})");

            foreach (var channel in new[] { FsoStability.Custom, FsoStability.Nightly })
            {
                builds.SelectedChannel = channel;
                Pump();
                host.UpdateLayout();
                var actions = toolbar.Children.OfType<Button>()
                    .Where(button => button.IsVisible && button is not CheckBox).ToArray();
                Check(filter.IsVisible && actions.Length == 2 &&
                      actions.All(button => button.Bounds.Top < filter.Bounds.Bottom && button.Bounds.Bottom > filter.Bounds.Top),
                    $"the Engine toolbar fits the filter and {channel} actions on one desktop row");
            }

            host.Width = 320;
            Pump();
            host.UpdateLayout();
            Check(view.Bounds.Width <= 320, "Engine page fits a phone viewport");
            var phoneControls = toolbar.Children.Where(control => control.IsVisible).ToArray();
            Check(phoneControls.All(control => control.Bounds.Right <= toolbar.Bounds.Width + 1) &&
                  phoneControls[^1].Bounds.Top >= filter.Bounds.Bottom,
                "the Engine toolbar wraps the Nightly actions within a phone viewport");

            builds.SelectedChannel = FsoStability.Stable;
            var current = builds.VisibleItems.Single();
            using var info = new BuildInfoViewModel(current) { Owners = "Example owner" };
            var details = new BuildInfoView { DataContext = info };
            var packages = new BuildPackagesView();
            native.packages.Add(new ModPackage { name = "Native package", environment = native.CatalogCompatibility![0] });
            var packageSelection = new BuildPackagesViewModel(packages, current.Title, native, null);
            packages.DataContext = packageSelection;
            var importer = new AddUserBuildView { DataContext = new AddUserBuildViewModel { Stage2 = true } };
            foreach (var dialog in new KnossosWindow[] { details, packages, importer })
            {
                host.Content = dialog;
                Pump();
                Check(dialog.Bounds.Width <= 320, $"{dialog.Title} fits a phone viewport");
                host.Width = 1000;
                Pump();
                Check(dialog.Bounds.Width > 660, $"{dialog.Title} measures at desktop width");
                host.Width = 320;
            }

            var community = new CommunityView { DataContext = new CommunityViewModel() };
            host.Content = community;
            Pump();
            host.UpdateLayout();
            var communityTabs = (TabControl)community.Content!;
            var communityHeaders = communityTabs.Items.OfType<TabItem>().ToArray();
            Check(communityHeaders.Length == 3 && communityHeaders.All(tab => tab.FontSize == 16 && tab.Bounds.Height >= 44 &&
                  tab.Bounds.Right <= communityTabs.Bounds.Width), "Futuristic Community tabs fit the phone viewport");
            communityTabs.SelectedIndex = 2;
            Pump();
            var activeHeader = communityHeaders[2].GetVisualDescendants().OfType<ContentPresenter>()
                .Single(presenter => presenter.Name == "TabHeaderPresenter");
            Check(activeHeader.BorderThickness == new Thickness(0, 0, 0, 2) &&
                  Equals(activeHeader.BorderBrush, engineUnderline), "the selected Community tab uses the Engine underline");
            host.Close();
            GlobalDefaultEngineChecks(output, $"{os} && {arch}");

            foreach (var width in new[] { 900, 320 })
            {
                var size = new Size(width, 200);
                row.Measure(size);
                row.Arrange(new Rect(size));
                Pump();
                var actions = row.FindControl<WrapPanel>("Actions")!;
                Check(Grid.GetRow(actions) == (width < 660 ? 1 : 0), "engine card actions reflow with available width");
            }
        }
        finally
        {
            FsoBuildsViewModel.Instance = previous;
        }
    }

    private static void GlobalDefaultEngineChecks(string output, string environment)
    {
        var originalSettings = Knet.globalSettings;
        var originalMode = Knet.inPortableMode;
        var portableMode = typeof(Knet).GetProperty(nameof(Knet.inPortableMode))!;
        var settingsPath = Path.Combine(KnUtils.KnetFolderPath!, "kn_portable", "KnossosNET", "settings.json");
        var originalSettingsFile = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        var externalPath = Path.Combine(output, "fs2_open");
        File.WriteAllText(externalPath, "External engine fixture");
        var manifest = Make("FSO", "81.0.0", Pkg("engine", "required"));
        manifest.type = ModType.engine;
        manifest.stability = "stable";
        manifest.fullPath = output + Path.DirectorySeparatorChar;
        manifest.packages[0].environment = environment;
        manifest.packages[0].executables = [new ModExecutable { file = Path.GetFileName(externalPath), properties = FsoBuild.FillProperties(environment) }];
        var installed = new FsoBuild(manifest);
        var dependency = new ModDependency { id = installed.id, version = installed.version };
        var mod = Make("global-default-fixture", "1.0.0", Pkg("core", "required", dependency));
        mod.installed = true;
        var host = new Window { Width = 320, Height = 600 };
        portableMode.SetValue(null, true);
        Knet.globalSettings = new GlobalSettings { ExternalEngineExecutables = [externalPath] };
        Knet.AddBuild(installed);
        try
        {
            var engines = new FsoBuildsViewModel();
            engines.AddBuildToUi(installed);
            var managed = engines.StableItems.Single();
            var external = engines.CustomItems.Single();
            var card = new ModCardViewModel(mod);
            Check(mod.ResolveInstalledBuild() == installed && !card.UsesGlobalDefaultEngine,
                "mods resolve their declared build when there is no global default");

            var row = new FsoBuildItemView { DataContext = managed };
            host.Content = row;
            host.Show();
            Pump();
            var button = row.FindControl<Button>("DefaultAction")!;
            Check(button.IsEffectivelyVisible && button.Bounds.Height >= 44 &&
                button.TranslatePoint(new Point(button.Bounds.Width, 0), row)!.Value.X <= row.Bounds.Width,
                "the default action fits the installed build row at phone width");
            button.Command!.Execute(null);
            Pump();
            Check(button.Classes.Contains("accent") && Equals(button.Content, "Clear default") && managed.IsGlobalDefault,
                "setting the global default highlights the installed build action");

            external.ToggleGlobalDefaultCommand.Execute(null);
            Check(!managed.IsGlobalDefault && external.IsGlobalDefault && mod.ResolveInstalledBuild()?.directExec == externalPath,
                "choosing a different default replaces the previous one and resolves the executable in place");
            Check(InstalledDependencyGraph.Resolve(mod, false, useGlobalBuild: true) is { Count: 0 },
                "the global engine satisfies the mod's engine requirement during launch resolution");
            var restored = new GlobalSettings();
            restored.Load();
            Check(restored.DefaultEngine?.Matches(external.Build) == true && restored.ExternalEngineExecutables?.Single() == externalPath,
                "the selected default and external executable survive a settings reload");

            var modView = new ModCardView { DataContext = card };
            host.Content = modView;
            card.RefreshSpecialIcons();
            var badge = modView.FindControl<Border>("GlobalEngineBadge")!;
            foreach (var listMode in new[] { false, true })
            {
                modView.ListMode = listMode;
                Pump();
                Check(badge.IsEffectivelyVisible && ToolTip.GetTip(badge)?.ToString()?.Contains(externalPath) == true,
                    $"Play shows the global engine indicator in {(listMode ? "list" : "card")} mode");
            }

            mod.modSettings.customBuildId = installed.id;
            mod.modSettings.customBuildVersion = installed.version;
            card.RefreshSpecialIcons();
            Check(mod.ResolveInstalledBuild() == installed && !card.UsesGlobalDefaultEngine,
                "a mod's explicit engine takes precedence and suppresses the global indicator");
            mod.modSettings.customBuildId = mod.modSettings.customBuildVersion = null;
            external.ToggleGlobalDefaultCommand.Execute(null);
            Check(Knet.globalSettings.DefaultEngine == null && mod.ResolveInstalledBuild() == installed,
                "clearing the active default restores dependency-based selection");
            external.ToggleGlobalDefaultCommand.Execute(null);
            engines.RemoveExternalBuild(external);
            Check(Knet.globalSettings.DefaultEngine == null && engines.CustomItems.Count == 0 && File.Exists(externalPath),
                "removing an external default clears its registration and leaves the executable in place");
        }
        finally
        {
            host.Close();
            Knet.RemoveBuild(installed);
            Knet.globalSettings = originalSettings;
            portableMode.SetValue(null, originalMode);
            if (originalSettingsFile == null) File.Delete(settingsPath);
            else File.WriteAllBytes(settingsPath, originalSettingsFile);
        }
    }

    private static void EngineWineRetryChecks()
    {
        var release = Make("wine-retry-fixture", "1.0.0", Pkg("FRED", "optional"));
        release.type = ModType.engine;
        var package = release.packages.Single();
        package.environment = "windows && x86_64";
        package.executables = new() { new() { label = "fred2", file = "fred2.exe" } };
        var summary = Copy(release);
        summary.packages.Clear();
        summary.CatalogCompatibility = new[] { package.environment };
        var factoryField = typeof(KnUtils).GetField("httpClientFactory", BindingFlags.NonPublic | BindingFlags.Static)!;
        var previousFactory = factoryField.GetValue(null);
        try
        {
            foreach (var useNetworkFailure in new[] { false, true })
            {
                var requests = 0;
                factoryField.SetValue(null, new CatalogHttpFactory(_ =>
                {
                    if (++requests == 1)
                    {
                        if (useNetworkFailure) throw new HttpRequestException("Temporary connection failure");
                        return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { result = true, mod = release }) };
                }));
                var row = new FsoBuildItemViewModel(new FsoBuild(summary));
                var verified = row.VerifyWineAsync(CancellationToken.None);
                Pump(verified);
                Check(verified.Result && requests == 2 && !row.IsWineCandidate && row.IsWineCompatible == BuildPlatform.IsWinePackage(package),
                    "Wine verification retries a transient manifest read and applies the recovered release");
            }

            var missingRequests = 0;
            factoryField.SetValue(null, new CatalogHttpFactory(_ =>
            {
                missingRequests++;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { result = false, reason = "not_found" }) };
            }));
            var missing = new FsoBuildItemViewModel(new FsoBuild(summary)).VerifyWineAsync(CancellationToken.None);
            Pump(missing);
            Check(!missing.Result && missingRequests == 1, "Wine verification does not retry a missing release");

            using var cancellation = new CancellationTokenSource();
            var cancelledRequests = 0;
            factoryField.SetValue(null, new CatalogHttpFactory(_ =>
            {
                cancelledRequests++;
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }));
            var cancelled = new FsoBuildItemViewModel(new FsoBuild(summary)).VerifyWineAsync(cancellation.Token);
            cancellation.Cancel();
            Pump(cancelled);
            Check(cancelled.IsCompletedSuccessfully && cancelledRequests == 1, "a cancelled Wine verification stops before its retry");
        }
        finally
        {
            factoryField.SetValue(null, previousFactory);
        }
    }

    private static void DeveloperEngineShortcutChecks(TaskViewModel tasks, string environment)
    {
        var release = Make("FSO", "102.0.1", Pkg("shortcut-fixture", "required"));
        release.type = ModType.engine;
        release.stability = "stable";
        release.packages.Single().environment = environment;
        release.packages.Single().files = Array.Empty<ModFile>();
        var factoryField = typeof(KnUtils).GetField("httpClientFactory", BindingFlags.NonPublic | BindingFlags.Static)!;
        var previousFactory = factoryField.GetValue(null);
        var previousDeveloper = DeveloperModsViewModel.Instance;
        try
        {
            factoryField.SetValue(null, new CatalogHttpFactory(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { result = true, mod = release })
            }));
            var developer = new DeveloperModsViewModel();
            developer.UpdateBuildNames(release.version, "");
            var blocker = new TaskItemViewModel();
            tasks.EnqueueTask(blocker);
            var installing = developer.InstallLatestStableCommand.ExecuteAsync(null);
            Pump();
            Check(!installing.IsCompleted && !developer.StableInstalled && !developer.InstallLatestStableCommand.CanExecute(null),
                "the developer engine shortcut awaits the queued install and rejects a duplicate click");
            tasks.CompleteQueuedTask(tasks.QueuedTasks[0]);
            Pump(installing);
            Check(developer.StableInstalled && Knossos.NET.Knossos.GetInstalledBuild(release.id, release.version) != null && tasks.IsSafeState(),
                "the developer engine shortcut refreshes the button after the installer succeeds without an Engines tab");
        }
        finally
        {
            DeveloperModsViewModel.Instance = previousDeveloper;
            factoryField.SetValue(null, previousFactory);
        }
    }
}
