using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.Classes.Settings;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.Templates.Tasks;
using Knossos.NET.Views;
using System.IO.Compression;
using System.Net;
using Knossos.NET;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Knet = Knossos.NET.Knossos;

static partial class Program
{
    static void DlcManagerChecks(string output)
    {
        const BindingFlags staticPrivate = BindingFlags.NonPublic | BindingFlags.Static;
        const BindingFlags instancePrivate = BindingFlags.NonPublic | BindingFlags.Instance;
        var nebulaCatalog = typeof(Nebula).GetField("catalog", staticPrivate)!;
        var nebulaApi = typeof(Nebula).GetField("apiURL", staticPrivate)!;
        var nebulaSettings = typeof(Nebula).GetField("settings", staticPrivate)!;
        var nebulaToken = typeof(Nebula).GetField("apiUserToken", staticPrivate)!;
        var nebulaEditable = typeof(Nebula).GetField("editableIds", staticPrivate)!;
        var previousCatalog = nebulaCatalog.GetValue(null);
        var previousApi = nebulaApi.GetValue(null);
        var previousNebulaSettings = nebulaSettings.GetValue(null);
        var previousToken = nebulaToken.GetValue(null);
        var previousEditable = nebulaEditable.GetValue(null);
        var previousSettings = Knet.globalSettings;
        var previousEditor = DeveloperModsViewModel.Instance;
        var httpFactory = typeof(KnUtils).GetField("httpClientFactory", staticPrivate)!;
        var previousHttp = httpFactory.GetValue(null);
        var library = Path.Combine(output, "dlc-library");
        Directory.CreateDirectory(library);
        Knet.globalSettings = new GlobalSettings { basePath = library };
        var tasks = new TaskViewModel();

        Mod Target(string id, string version, string? parent)
        {
            var mod = Make(id, version, Pkg("core", "required"));
            mod.type = parent == null ? ModType.tc : ModType.mod;
            mod.parent = parent;
            mod.installed = true;
            mod.folderName = id + "-" + version;
            mod.fullPath = Path.Combine(library, parent ?? id, mod.folderName);
            mod.modFlag = new List<string> { id };
            Directory.CreateDirectory(mod.fullPath);
            mod.modSettings.Load(mod.fullPath);
            Knet.AddMod(mod);
            return mod;
        }

        var retail = Target("FS2", "1.20.0", null);
        var oldTarget = Target("ManagerTarget", "4.9.0", "FS2");
        var target = Target("ManagerTarget", "4.10.0", "FS2");
        var differentMod = Target("OtherMod", "4.10.0", "FS2");
        var otherRoot = Target("OtherRoot", "4.10.0", null);
        var catalogPath = Path.Combine(output, "dlc-manager-repo_v2.json");
        File.WriteAllText(catalogPath, @"
            {
              ""mods"": [], ""engines"": [],
              ""dlcs"": [
                {""id"":""ManagerDlc"", ""version"":""1.9.0"",""compatibility"":[""ManagerTarget""]},
                {""id"":""ManagerDlc"", ""version"":""1.10.0"",""compatibility"":[""ManagerTarget && >=4.10.0 && <5.0.0""]},
                {""id"":""ManagerDlc"", ""version"":""2.0.0"",""compatibility"":[""ManagerTarget && >=5.0.0""]},
                {""id"":""RootDlc"", ""version"":""1.0.0"",""compatibility"":[]},
                {""id"":""DifferentRootDlc"", ""version"":""1.0.0"",""compatibility"":[]}
              ],
              ""data"": [
                {""id"":""ManagerDlc"",""type"":""dlc"",""title"":""Voice Pack"",""parent"":""FS2"",""tags"":""voices, Galactic Radio""},
                {""id"":""RootDlc"",""type"":""dlc"",""title"":""Campaign Pack"",""parent"":""FS2"",""tags"":""missions, Music""},
                {""id"":""DifferentRootDlc"",""type"":""dlc"",""title"":""Different TV"",""parent"":""OtherRoot"",""tags"":""textures""}
              ],
              ""mirrors"": [{""type"":""main"",""url"":""https://files.example/storage""}]
            }
            ");
        var read = nebulaCatalog.FieldType.GetMethod("ReadAsync", staticPrivate)!;
        var catalogRead = (Task)read.Invoke(null, new object[] { catalogPath, CancellationToken.None })!;
        Pump(catalogRead);
        nebulaCatalog.SetValue(null, catalogRead.GetType().GetProperty("Result")!.GetValue(catalogRead));

        var requests = new List<string>();
        var editableId = "ManagerTarget";
        const string url = "https://example.invalid/";
        nebulaApi.SetValue(null, url);
        var loggedIn = nebulaSettings.GetValue(null)!;
        nebulaSettings.FieldType.GetProperty("logged")!.SetValue(loggedIn, true);
        nebulaSettings.SetValue(null, loggedIn);
        nebulaToken.SetValue(null, "dlc-test-token");
        nebulaEditable.SetValue(null, null);
        string Mission(string version) => "DLC " + version + new string(' ', 16384);
        byte[] Archive(string version)
        {
            using var content = new MemoryStream();
            using (var archive = new ZipArchive(content, ZipArchiveMode.Create, leaveOpen: true))
            {
                void Write(string path, string text)
                {
                    using var writer = new StreamWriter(archive.CreateEntry(path).Open());
                    writer.Write(text);
                }
                Write("data/missions/extra.fs2", Mission(version));
                Write("data/launcher/touch-ui.json", "{}" + new string(' ', 16384));
                Write("data/launcher/nested/fixture.tbl", Mission(version));
                Write("extras/DATA/Launcher/fixture.tbl", Mission(version));
            }
            return content.ToArray();
        }
        var releases = new[] { "1.9.0", "1.10.0" }.ToDictionary(version => version, Archive);
        Mod Manifest(string version)
        {
            var requirement = new ModDependency { id = target.id, version = version == "1.9.0" ? null : ">=4.10.0 && <5.0.0" };
            var release = Make("ManagerDlc", version, Pkg("core", "required", requirement));
            release.type = ModType.dlc;
            release.parent = "FS2";
            release.title = "Voice Pack";
            release.tags = "voices, Galactic Radio";
            release.description = "Extra mission and voice acting.";
            release.owners = new[] { " PilotOne ", "PilotTwo", "", "PILOTONE" };
            release.packages[0].folder = "core";
            var archive = releases[version];
            release.packages[0].files = new[] { new ModFile { filename = "core.zip", dest = "",
                filesize = archive.LongLength, extractedsize = 4 * 16384, urls = new[] { url + "archive/" + version },
                checksum = new[] { "sha256", Convert.ToHexString(SHA256.HashData(archive)) } } };
            return release;
        }

        httpFactory.SetValue(null, new DlcHttpFactory(path =>
        {
            lock (requests) requests.Add(path);
            if (path == "/mod/editable")
                return JsonSerializer.SerializeToUtf8Bytes(new { result = true, mods = new[] { editableId } });
            var version = path.Split('/')[^1];
            return path.StartsWith("/archive/", StringComparison.Ordinal) ? releases[version]
                : JsonSerializer.SerializeToUtf8Bytes(new { result = true, mod = Manifest(version) });
        }));
        try
        {
            using var properties = new ModPropertiesViewModel(new List<Mod> { oldTarget, target }, 0, null,
                menuPageEntry: ModPropertiesViewModel.MenuPageEntry.DLC);
            var model = properties.Dlc;
            ModDlcItem Voices() => model.VisibleDlcs.Single(row => row.Title == "Voice Pack");
            Check(properties.IsDlcSelected && Voices().Version == "1.9.0" && model.VisibleDlcs.Count == 2,
                "DLC page shows only compatible versions and includes parent-wide releases");

            var window = new Window { Content = new ModPropertiesView { DataContext = properties }, Width = 1280, Height = 720 };
            window.Show(); Pump();
            var page = ((ModPropertiesView)window.Content!).GetVisualDescendants().OfType<ModDlcView>().Single();
            var search = page.FindControl<TextBox>("DlcSearch")!;
            search.Text = "galactic RADIO";
            Pump();
            Check(model.VisibleDlcs.Count == 1 && Voices().Title == "Voice Pack",
                "the search textbox finds custom tags without case sensitivity");
            Check(model.Filters.Select(filter => filter.Tag).SequenceEqual(new[] { "missions", "voices", "music", "textures", "models", "weapons" }),
                "only the six preset DLC categories are offered as filters");
            var musicFilter = model.Filters.Single(filter => filter.Tag == "music");
            musicFilter.Selected = true;
            Check(model.IsEmpty, "preset filters combine with the text search");
            search.Text = "campaign"; Pump();
            Check(model.VisibleDlcs.Single().Title == "Campaign Pack", "title search combines with a case-insensitive preset");
            musicFilter.Selected = false;
            search.Text = string.Empty; Pump();

            Pump(Voices().InfoCommand.ExecuteAsync(null));
            Check(Voices().Description.Contains("Extra mission") && Voices().SizeLabel == "Download size" &&
                Voices().SizeText == KnUtils.FormatBytes(releases["1.9.0"].LongLength),
                "Info loads the full V1 manifest and reports the archive size");
            Check(Voices().HasCreators && Voices().CreatedBy == "Created by PilotOne, PilotTwo" &&
                page.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    text.IsEffectivelyVisible && text.Text == "Created by PilotOne, PilotTwo"),
                "Info displays all distinct owners from the published DLC manifest");
            ToggleSwitch CompressionSwitch() => page.GetVisualDescendants().OfType<ToggleSwitch>()
                .Single(toggle => toggle.DataContext == Voices());
            Check(CompressionSwitch().IsEffectivelyVisible && CompressionSwitch().IsChecked == false,
                "Manual shows an unchecked Compress switch under Download");
            CompressionSwitch().IsChecked = true;
            Pump(Voices().DownloadCommand.ExecuteAsync(null));
            var firstPath = Path.Combine(library, "dlc", "ManagerDlc-1.9.0");
            var firstMission = Path.Combine(firstPath, "data", "missions", "extra.fs2");
            Check(File.Exists(firstMission + ".lz41") && !File.Exists(firstMission)
                && Voices().IsInstalled && !Voices().IsEnabled && Voices().CanDelete
                && Knet.GetInstalledModList("ManagerDlc").Count == 0,
                "the Manual switch compresses a non-editable DLC without creating a developer project");
            Check(File.Exists(Path.Combine(firstPath, "data", "launcher", "touch-ui.json")) &&
                File.Exists(Path.Combine(firstPath, "data", "launcher", "nested", "fixture.tbl")),
                "install compression keeps the entire root data/launcher directory loose");
            lock (requests)
                Check(requests.Contains("/mod/editable") && requests.Contains("/mod/json/ManagerDlc/1.9.0")
                    && requests.Contains("/archive/1.9.0"),
                    "the download checks editable IDs and uses the V1 manifest and its archive URL");

            Pump(Voices().InfoCommand.ExecuteAsync(null));
            string DiskSize(string path) => KnUtils.FormatBytes(Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Sum(file => new FileInfo(file).Length));
            var compressedSize = DiskSize(firstPath);
            Check(Voices().SizeText == compressedSize &&
                page.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    text.DataContext == Voices() && text.IsEffectivelyVisible && text.Text == "Size on disk"),
                "installed DLC Info displays the size of the compressed files on disk");
            var convert = page.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Command == Voices().ChangeCompressionCommand);
            Check(convert.IsEffectivelyVisible && Voices().CompressionLabel == "Decompress",
                "Info offers only decompression for a compressed DLC");
            var blocker = new TaskItemViewModel();
            tasks.EnqueueTask(blocker);
            var conversion = Voices().ChangeCompressionCommand.ExecuteAsync(null);
            Pump();
            Check(model.ActiveTask?.IsQueued == true, "DLC conversion waits for the shared queue");
            model.CancelOperationCommand.Execute(null);
            tasks.CompleteQueuedTask(blocker);
            Pump(conversion);
            Check(File.Exists(firstMission + ".lz41") && model.Notice == "Conversion cancelled." && tasks.IsSafeState(),
                "cancelling queued DLC decompression preserves its files and releases the operation");
            var packedMission = File.ReadAllBytes(firstMission + ".lz41");
            File.WriteAllBytes(firstMission + ".lz41", packedMission[..4]);
            Pump(Voices().ChangeCompressionCommand.ExecuteAsync(null));
            Check(model.Notice.Length > 0 && !File.Exists(firstMission) && File.Exists(firstMission + ".lz41") &&
                Voices().CompressionLabel == "Decompress" && tasks.IsSafeState(),
                "an invalid compressed DLC file leaves a failure message and can be retried after repair");
            File.WriteAllBytes(firstMission + ".lz41", packedMission);
            Pump(Voices().ChangeCompressionCommand.ExecuteAsync(null));
            Check(File.ReadAllText(firstMission) == Mission("1.9.0") && !File.Exists(firstMission + ".lz41") &&
                Voices().CompressionLabel == "Compress" && convert.IsEffectivelyVisible,
                "successful decompression restores the original bytes and updates the open Info panel");
            Check(Voices().SizeText == DiskSize(firstPath) && Voices().SizeText != compressedSize,
                "the open Info panel recalculates disk size after decompression");

            Voices().ToggleCommand.Execute(null); Pump();
            var saved = new ModSettings();
            saved.Load(oldTarget.fullPath);
            Check(Voices().IsEnabled && saved.EnabledDlcs?["ManagerDlc"] == "1.9.0"
                && !Directory.EnumerateFiles(oldTarget.fullPath, "mod_settings.json.*.tmp").Any(),
                "enable writes an exact version atomically into the active mod version's settings");
            Knet.globalSettings.modCompression = CompressionSettings.ModSupport;
            properties.SelectedVersionIndex = 1; Pump();
            Check(!Voices().IsEnabled && Voices().HasUpdate && Voices().Version == "1.10.0",
                "switching the active version reloads SemVer-compatible DLC and independent activation");
            Pump(Voices().InfoCommand.ExecuteAsync(null));
            Check(Voices().SizeLabel == "Size on disk" && Voices().SizeText == DiskSize(firstPath),
                "an available update leaves the installed DLC's disk size visible in Info");
            Pump(Voices().InfoCommand.ExecuteAsync(null));
            Check(CompressionSwitch().IsEffectivelyVisible && CompressionSwitch().IsChecked == true,
                "Auto shows a checked Compress switch even without an engine dependency");
            window.Width = 320; Pump();
            var compressionSwitch = CompressionSwitch();
            var switchPosition = compressionSwitch.TranslatePoint(default, page);
            Check(compressionSwitch.IsEffectivelyVisible && switchPosition is { X: >= 0 } position &&
                position.X + compressionSwitch.Bounds.Width <= page.Bounds.Width,
                "the Compress switch fits on a phone-width DLC card");
            window.Width = 1280; Pump();
            Voices().ToggleCommand.Execute(null); Pump();
            Pump(Voices().DownloadCommand.ExecuteAsync(null));
            Check(Voices().IsEnabled && !Voices().HasUpdate && target.modSettings.EnabledDlcs?["ManagerDlc"] == "1.10.0"
                && oldTarget.modSettings.EnabledDlcs?["ManagerDlc"] == "1.9.0"
                && File.Exists(Path.Combine(firstPath, "mod.json")),
                "updating an enabled DLC changes only this target version and preserves the shared older download");
            using (var frame = window.CaptureRenderedFrame()) frame?.Save(Path.Combine(output, "dlc-manager.png"), PngBitmapEncoderOptions.Default);

            var helper = typeof(Knet).Assembly.GetType("Knossos.NET.Classes.ModEditor.DeveloperDlc")!;
            var getEnabled = helper.GetMethod("GetEnabledForLaunch", staticPrivate)!;
            Mod[] EnabledFor(Mod mod) => (Mod[])getEnabled.Invoke(null, new object[] { mod })!;
            var mount = EnabledFor(target).Single();
            Check(mount.modSettings.isCompressed && File.Exists(Path.Combine(mount.fullPath, "data", "missions", "extra.fs2.lz41")),
                "Auto compresses the downloaded update by default");
            Check(mount.version == "1.10.0" && EnabledFor(oldTarget).Single().version == "1.9.0"
                && EnabledFor(differentMod).Length == 0, "launch resolution reads the compatible pin from each exact target version");
            var launchType = typeof(Knet).Assembly.GetType("Knossos.NET.Classes.Fso.FsoModLaunch")!;
            var launch = launchType.GetMethod("Create")!.Invoke(null, new object[] { target, new List<Mod>(), false })!;
            launch = launchType.GetMethod("WithDlcs", instancePrivate)!.Invoke(launch, new object[] { target, new[] { mount } })!;
            var bootstrap = typeof(Knet).Assembly.GetType("Knossos.NET.Classes.Fso.FsoBootstrap")!;
            var write = (Task<(string Path, string ArgumentPath)>)bootstrap.GetMethod("WriteManifestAsync", staticPrivate)!
                .Invoke(null, new object?[] { 1, Path.Combine(output, "prefs"), false, null, target, launch })!;
            Pump(write);
            using (var json = JsonDocument.Parse(File.ReadAllText(write.Result.Path)))
                Check(json.RootElement.GetProperty("mod_id").GetString() == target.id
                    && Path.TrimEndingDirectorySeparator(Path.GetFullPath(json.RootElement.GetProperty("roots")[0].GetProperty("path").GetString()!)) ==
                        Path.TrimEndingDirectorySeparator(Path.GetFullPath(mount.fullPath)),
                    "the bootstrap keeps the primary mod ID while mounting the downloaded DLC first");
            var legacy = (string)launchType.GetMethod("GetDlcLegacyFlag", instancePrivate)!.Invoke(launch, new[] { target })!;
            var workingFolder = (string)launchType.GetProperty("WorkingFolder")!.GetValue(launch)!;
            Check(legacy.Split(',').SequenceEqual(new[] { target.folderName,
                    Path.TrimEndingDirectorySeparator(Path.GetRelativePath(workingFolder, mount.fullPath)) }),
                "limited mode puts the primary mod ahead of the downloaded DLC");
            Voices().ToggleCommand.Execute(null); Pump();
            Check(EnabledFor(target).Length == 0 && File.Exists(Path.Combine(mount.fullPath, "mod.json")),
                "disabling removes the DLC from launch while keeping its download");
            var deletion = Voices().DeleteCommand.ExecuteAsync(null);
            Pump();
            var dialog = window.OwnedWindows.Single();
            var confirmation = (MessageBox)dialog.Content!;
            Check(!properties.IsConfirmationModal && confirmation.Title == "Delete download?" &&
                confirmation.Text == "Delete the shared download of Voice Pack 1.10.0 from the library?" &&
                dialog.Bounds.Width <= 520 && dialog.Bounds.Height < window.Bounds.Height,
                "deleting a shared download opens a compact owned MessageBox with the original question");
            void ChooseDeleteAction(MessageBox prompt, string label) => prompt.FindControl<WrapPanel>("ButtonsHostPanel")!
                .Children.OfType<Button>().Single(button => Equals(button.Content, label))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ChooseDeleteAction(confirmation, "Cancel");
            Pump(deletion);
            Check(File.Exists(Path.Combine(mount.fullPath, "mod.json")), "cancelling deletion keeps the DLC download");

            var previousMainView = MainView.instance;
            var phone = new Window { Width = 320, Height = 540, Content = new MainView() };
            try
            {
                phone.Show();
                Knet.globalSettings.singleViewMode = true;
                deletion = Voices().DeleteCommand.ExecuteAsync(null);
                Pump();
                var overlay = phone.GetVisualDescendants().OfType<MessageBox>().Single();
                var card = overlay.FindControl<Border>("CardBorder")!;
                Check(overlay.Title == "Delete download?" && !phone.OwnedWindows.Any() &&
                    card.Bounds.Width <= phone.Bounds.Width && card.Bounds.Height < phone.Bounds.Height,
                    "DLC deletion uses the compact shared overlay in single-view mode at phone width");
                RaiseEscape(phone);
                Pump(deletion);
                Check(File.Exists(Path.Combine(mount.fullPath, "mod.json")),
                    "dismissing the single-view confirmation keeps the DLC download");
            }
            finally
            {
                Knet.globalSettings.singleViewMode = false;
                phone.Close();
                MainView.instance = previousMainView;
            }

            deletion = Voices().DeleteCommand.ExecuteAsync(null);
            Pump();
            ChooseDeleteAction((MessageBox)window.OwnedWindows.Single().Content!, "Delete");
            Pump(deletion);
            Check(!Directory.Exists(mount.fullPath) && File.Exists(Path.Combine(firstPath, "mod.json"))
                && EnabledFor(oldTarget).Single().version == "1.9.0",
                "deleting the chosen DLC version keeps the version enabled by another mod release");

            var editor = new DeveloperModsViewModel();
            editableId = "ManagerDlc";
            nebulaEditable.SetValue(null, null);
            Knet.globalSettings.modCompression = CompressionSettings.Always;
            using (var forcedProperties = new ModPropertiesViewModel(target, menuPageEntry: ModPropertiesViewModel.MenuPageEntry.DLC))
                Check(!forcedProperties.Dlc.VisibleDlcs.Single(row => row.Title == "Voice Pack").ShowDownloadCompression,
                    "Forced On hides the download switch");
            Pump(Voices().DownloadCommand.ExecuteAsync(null));
            var project = editor.VisibleMods.Single(mod => mod.id == "ManagerDlc");
            var projectCore = Path.Combine(project.fullPath, "core");
            var projectMission = Path.Combine(projectCore, "data", "missions", "extra.fs2");
            Check(!properties.IsModalOpen && project.version == "1.10.0" && project.devMode
                && new Mod(project.fullPath, project.folderName) is { devMode: true, modSettings.isCompressed: true }
                && File.Exists(projectMission + ".lz41") && !File.Exists(projectMission),
                "Forced On compresses loose files in the automatically installed developer core");
            Check(File.Exists(Path.Combine(projectCore, "data", "launcher", "nested", "fixture.tbl")) &&
                File.Exists(Path.Combine(projectCore, "extras", "DATA", "Launcher", "fixture.tbl")),
                "developer compression skips multiple data/launcher subtrees case-insensitively");
            Knet.globalSettings.modCompression = CompressionSettings.Disabled;
            var disabledRelease = Manifest("1.10.0");
            disabledRelease.id = "CompressionDisabledDlc";
            disabledRelease.title = "Uncompressed Test DLC";
            disabledRelease.packages[0].isSelected = true;
            var disabledInstall = tasks.InstallModAsync(disabledRelease, manualCompress: true);
            Pump(disabledInstall);
            Check(disabledInstall.Result && !disabledRelease.modSettings.isCompressed &&
                File.ReadAllText(Path.Combine(disabledRelease.fullPath, "data", "missions", "extra.fs2")) == Mission("1.10.0"),
                "Disabled takes precedence over a request to compress a DLC download");
            var projectRow = Voices();
            Check(projectRow.IsInstalled && projectRow.Version == project.version && projectRow.CanToggle &&
                !projectRow.CanDownload && !projectRow.CanDelete && !projectRow.DeleteCommand.CanExecute(null),
                "a published DLC already present as a developer project can be activated and cannot be downloaded or deleted");
            project.owners = null;
            Pump(projectRow.InfoCommand.ExecuteAsync(null));
            Check(projectRow.CreatedBy == "Created by PilotOne, PilotTwo" && project.owners == null,
                "Info resolves the exact published version's owners for a legacy local project");
            Pump(projectRow.ChangeCompressionCommand.ExecuteAsync(null));
            Check(File.ReadAllText(projectMission) == Mission("1.10.0") && projectRow.CompressionLabel == "Compress",
                "the installed DLC action can decompress in Disabled mode");
            Pump(projectRow.ChangeCompressionCommand.ExecuteAsync(null));
            Check(File.Exists(projectMission + ".lz41") && projectRow.CompressionLabel == "Decompress",
                "the installed DLC action can compress in Disabled mode");
            var unpublished = Make("local-dlc-without-owners", "1.0.0");
            var localRow = new ModDlcItem(model, target, null, unpublished, false, CancellationToken.None);
            Pump(localRow.InfoCommand.ExecuteAsync(null));
            Check(!localRow.HasCreators && localRow.CreatedBy.Length == 0,
                "Info omits creator credits for unpublished DLC without owner metadata");
            var requestsBeforeActivation = requests.Count;
            projectRow.ToggleCommand.Execute(null); Pump();
            saved.Load(target.fullPath);
            Check(Voices().IsEnabled && saved.EnabledDlcs?[project.id] == project.version &&
                EnabledFor(target).Single() == project && requests.Count == requestsBeforeActivation,
                "enabling a local developer DLC saves its version and resolves it for launch without downloading");
            var projectLaunch = launchType.GetMethod("Create")!.Invoke(null, new object[] { target, new List<Mod>(), false })!;
            projectLaunch = launchType.GetMethod("WithDlcs", instancePrivate)!
                .Invoke(projectLaunch, new object[] { target, EnabledFor(target) })!;
            var projectLegacy = (string)launchType.GetMethod("GetDlcLegacyFlag", instancePrivate)!
                .Invoke(projectLaunch, new[] { target })!;
            Check(projectLegacy.Split(',').Last() == Path.GetRelativePath(workingFolder, projectCore),
                "FSO mounts the core folder of the developer DLC from the manager");
            Pump(Voices().DeleteCommand.ExecuteAsync(null));
            Check(!properties.IsModalOpen && File.Exists(Path.Combine(project.fullPath, "mod.json")),
                "a direct delete command cannot remove the developer project");
            Voices().ToggleCommand.Execute(null); Pump();
            Check(!Voices().IsEnabled && EnabledFor(target).Length == 0 && Directory.Exists(projectCore),
                "disabling a developer DLC stops loading it and leaves the project intact");

            var blockedSettingsPath = Path.Combine(output, "blocked-dlc-settings");
            Directory.CreateDirectory(Path.Combine(blockedSettingsPath, "mod_settings.json"));
            var blockedSettings = new ModSettings
            {
                EnabledDlcs = new Dictionary<string, string> { [project.id] = "1.9.0" }
            };
            blockedSettings.SetInitialFilePath(blockedSettingsPath);
            var saveDlc = typeof(ModSettings).GetMethod("TrySetEnabledDlc", instancePrivate)!;
            Check(!(bool)saveDlc.Invoke(blockedSettings, new object[] { project.id, "1.10.0" })!
                && blockedSettings.EnabledDlcs[project.id] == "1.9.0"
                && !Directory.EnumerateFiles(blockedSettingsPath, "*.tmp").Any(),
                "a failed atomic replace rolls back DLC activation and removes the temporary file");

            using var retailProperties = new ModPropertiesViewModel(retail, menuPageEntry: ModPropertiesViewModel.MenuPageEntry.DLC);
            using var otherProperties = new ModPropertiesViewModel(otherRoot, menuPageEntry: ModPropertiesViewModel.MenuPageEntry.DLC);
            Check(retailProperties.Dlc.VisibleDlcs.Single().Title == "Campaign Pack"
                && otherProperties.Dlc.VisibleDlcs.Single().Title == "Different TV",
                "retail and other TC roots show their own unrestricted DLC");
            window.Width = 540; Pump();
            Check(page.FindControl<StackPanel>("PageLayout")!.Bounds.Width <= page.Bounds.Width,
                "the narrow DLC view fits without horizontal scrolling");
            window.Close();
            DlcSettingsInheritanceChecks(library, target, Target(target.id, "4.11.0", target.parent), project, EnabledFor);
        }
        finally
        {
            httpFactory.SetValue(null, previousHttp);
            nebulaCatalog.SetValue(null, previousCatalog);
            nebulaApi.SetValue(null, previousApi);
            nebulaSettings.SetValue(null, previousNebulaSettings);
            nebulaToken.SetValue(null, previousToken);
            nebulaEditable.SetValue(null, previousEditable);
            DeveloperModsViewModel.Instance = previousEditor;
            Knet.globalSettings = previousSettings;
        }
    }

    private static void DlcSettingsInheritanceChecks(string library, Mod source, Mod otherVersion, Mod restrictedDlc,
        Func<Mod, Mod[]> enabledForLaunch)
    {
        Mod Release(string version)
        {
            var mod = Make(source.id, version, Pkg("core", "required"));
            mod.type = source.type;
            mod.parent = source.parent;
            mod.packages[0].files = Array.Empty<ModFile>();
            return mod;
        }

        var compatibleDlc = Make("RootDlc", "1.0.0", Pkg("core", "required"));
        compatibleDlc.type = ModType.dlc;
        compatibleDlc.parent = source.parent;
        compatibleDlc.title = "Campaign Pack";
        compatibleDlc.fullPath = Path.Combine(library, "dlc", "RootDlc-1.0.0");
        compatibleDlc.installed = true;
        Directory.CreateDirectory(compatibleDlc.fullPath);
        Knet.AddMod(compatibleDlc);

        otherVersion.SaveJson();
        source.SaveJson();
        source.modSettings.customCmdLine = "-window";
        source.modSettings.customDependencies = new List<ModDependency> { Dep("FS2", "core") };
        source.modSettings.customModFlags = new List<string> { "FS2" };
        source.modSettings.ignoreGlobalCmd = true;
        source.modSettings.noIngameOptions = true;
        source.modSettings.EnabledDlcs = new Dictionary<string, string>
        {
            [restrictedDlc.id] = restrictedDlc.version,
            [compatibleDlc.id] = compatibleDlc.version
        };
        source.modSettings.Save();
        otherVersion.modSettings.customCmdLine = "-debug_window";
        otherVersion.modSettings.Save();

        var upgrade = Release("5.0.0");
        var withoutCopy = Release("5.1.0");
        var catalog = new Catalog { UseActualInstalled = true, CanDevelop = false };
        catalog.Available.AddRange(new[] { otherVersion, source, upgrade, withoutCopy });
        Knet.globalSettings.modCompression = CompressionSettings.Always;
        using var properties = new ModPropertiesViewModel(new List<Mod> { otherVersion, source }, 1, null,
            menuPageEntry: ModPropertiesViewModel.MenuPageEntry.Versions, catalog: catalog);
        var versions = properties.Versions;
        Pump(versions.CurrentLoad);
        var window = new Window { Content = new ModPropertiesView { DataContext = properties }, Width = 1280, Height = 720 };
        window.Show(); Pump();
        var versionsPage = ((ModPropertiesView)window.Content).GetVisualDescendants().OfType<ModVersionsView>().Single();
        var copy = versionsPage.FindControl<CheckBox>("CopySettingsOption")!;
        Check(!copy.IsEffectivelyVisible, "the settings checkbox is hidden for an installed version");
        versions.SelectedVersion = versions.Versions.Single(choice => choice.Mod.version == upgrade.version);
        Pump(versions.CurrentLoad);
        Check(copy.IsEffectivelyVisible && copy.IsChecked == true && versions.CopySettingsLabel.EndsWith(source.version),
            "a new version defaults to copying settings from the active installed version");
        window.Width = 340; Pump();
        Check(copy.TranslatePoint(default, versionsPage) is { X: >= 0 } position &&
            position.X + copy.Bounds.Width <= versionsPage.Bounds.Width, "the settings checkbox fits at phone width");

        versions.RemoveOldVersions = false;
        var blocker = new TaskItemViewModel();
        var tasks = TaskViewModel.Instance!;
        tasks.EnqueueTask(blocker);
        var cancelled = versions.ApplyCommand.ExecuteAsync(null);
        Pump();
        versions.CancelOperationCommand.Execute(null);
        tasks.CompleteQueuedTask(blocker);
        Pump(cancelled);
        Check(Knet.GetInstalledMod(upgrade.id, upgrade.version) == null && tasks.IsSafeState(),
            "cancelling the new version leaves its settings unpublished and releases the queue");

        Pump(versions.ApplyCommand.ExecuteAsync(null));
        var installed = Knet.GetInstalledMod(upgrade.id, upgrade.version)!;
        var settings = new ModSettings();
        settings.Load(installed.fullPath);
        Check(settings.customCmdLine == "-window" && settings.customDependencies?.Single().packages?.Single() == "core" &&
            settings.customModFlags?.Single() == "FS2" && settings.ignoreGlobalCmd && settings.noIngameOptions &&
            settings.isCompressed && !source.modSettings.isCompressed,
            "the installed settings retain user overrides and record the new version's compression");
        Check(settings.EnabledDlcs?.Count == 2 && enabledForLaunch(installed).SequenceEqual(new[] { compatibleDlc }),
            "inherited DLC selections persist, while launch only mounts the compatible DLC");

        properties.NavigateCommand.Execute(ModPropertiesViewModel.MenuPageEntry.DLC); Pump();
        var rows = properties.Dlc.VisibleDlcs;
        var incompatible = rows.Single(row => row.IsIncompatible);
        var dlcPage = ((ModPropertiesView)window.Content).GetVisualDescendants().OfType<ModDlcView>().Single();
        var disable = dlcPage.GetVisualDescendants().OfType<Button>().Single(button => button.Command == incompatible.ToggleCommand);
        Check(incompatible.Version == restrictedDlc.version && !incompatible.IsEnabled && Equals(disable.Content, "Disable") &&
            disable.IsEffectivelyVisible && rows.Any(row => row.Title == restrictedDlc.title && !row.IsIncompatible),
            "the incompatible DLC offers Disable at phone width alongside a compatible alternative");
        disable.Command!.Execute(disable.CommandParameter); Pump();
        settings.Load(installed.fullPath);
        Check(properties.Dlc.VisibleDlcs.All(row => !row.IsIncompatible) && settings.EnabledDlcs?.Count == 1 &&
            source.modSettings.EnabledDlcs?.Count == 2 && enabledForLaunch(source).Contains(restrictedDlc),
            "disabling an incompatible DLC removes its row and changes only the new version");

        properties.NavigateCommand.Execute(ModPropertiesViewModel.MenuPageEntry.Versions); Pump();
        versions.SelectedVersion = versions.Versions.Single(choice => choice.Mod.version == withoutCopy.version);
        Pump(versions.CurrentLoad);
        versionsPage = ((ModPropertiesView)window.Content).GetVisualDescendants().OfType<ModVersionsView>().Single();
        versionsPage.FindControl<CheckBox>("CopySettingsOption")!.IsChecked = false;
        Pump(versions.ApplyCommand.ExecuteAsync(null));
        var fresh = Knet.GetInstalledMod(withoutCopy.id, withoutCopy.version)!;
        Check(fresh.modSettings.IsDefaultConfig() && fresh.modSettings.EnabledDlcs == null && fresh.modSettings.isCompressed,
            "unchecking the option installs with default settings and the requested compression");
        window.Close();
    }

    private sealed class DlcHttpFactory : IHttpClientFactory
    {
        private readonly Func<string, byte[]> response;
        internal DlcHttpFactory(Func<string, byte[]> response) => this.response = response;
        public HttpClient CreateClient(string name) => new(new DlcHttpHandler(response));
    }

    private sealed class DlcHttpHandler : HttpMessageHandler
    {
        private readonly Func<string, byte[]> response;
        internal DlcHttpHandler(Func<string, byte[]> response) => this.response = response;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(response(request.RequestUri!.AbsolutePath))
            });
    }
}
