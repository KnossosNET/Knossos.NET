using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Knossos.NET;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.Classes.Tasks;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.Templates.Fso;
using Knossos.NET.ViewModels.Templates.Tasks;
using Knossos.NET.Views;
using Knossos.NET.Views.Fso;
using Knossos.NET.Views.Windows;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;

static partial class Program
{
    static KeyEventArgs RaiseEscape(Control source)
    {
        var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Escape };
        source.RaiseEvent(args);
        return args;
    }

    static void BuildLibraryChecks(string output, string first, string second)
    {
        BuildCopyDirectoryTimestampCheck(output);
        var engine = Make("engine-library-test", "1.0.0", Pkg("engine", "required"));
        engine.type = ModType.engine;
        var package = engine.packages[0];
        var os = KnUtils.IsWindows ? "windows" : KnUtils.IsLinux ? "linux" : "macosx";
        var architecture = KnUtils.CpuArch == "X64" ? "x86_64" : KnUtils.CpuArch == "Arm64" ? "arm64" : "x86";
        package.environment = $"{os} && {architecture}";
        package.files = Array.Empty<ModFile>();
        package.executables = new() { new() { file = "fixture.exe", properties = FsoBuild.FillProperties(package.environment) } };

        var playModel = new ModListViewModel();
        playModel.RefreshLibraryFilter();
        var play = new ModListView { DataContext = playModel };
        var host = new Window { Width = 850, Height = 450, Content = play };
        host.Show();
        Pump();
        var picker = play.GetVisualDescendants().OfType<ComboBox>().Single();
        var cardsToggle = play.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Cards"));
        Check(picker.IsEffectivelyVisible && picker.ItemCount == 3 && picker.SelectedItem is LibraryFilterOption { Path: null } &&
              picker.TranslatePoint(default, play)?.X > cardsToggle.TranslatePoint(default, play)?.X,
            "the desktop Play toolbar shows All libraries and the two configured libraries on the right");
        picker.SelectedIndex = 2;
        Check(playModel.SelectedLibraryFilter?.Path == second, "the toolbar selector updates the Play filter");

        var settings = Knossos.NET.Knossos.globalSettings;
        var originalMode = settings.singleViewMode;
        var originalLibraries = settings.libraryPaths;
        var originalMainView = MainView.instance;
        try
        {
            var message = string.Join(" ", Enumerable.Repeat(
                "Select the library where the FreeSpace Open engine packages should be downloaded and installed.", 18));
            foreach (var singleWindow in new[] { false, true })
            {
                settings.singleViewMode = singleWindow;
                host.Width = singleWindow ? 330 : 850;
                host.Height = singleWindow ? 240 : 450;
                if (singleWindow)
                    host.Content = new MainView();
                Pump();

                var pending = MessageBox.ShowWithLibrary(host, message, "Install FSO engine build",
                    singleWindow ? MessageBox.MessageBoxButtons.InstallBuildModes : MessageBox.MessageBoxButtons.YesNo);
                Pump();
                var dialog = singleWindow
                    ? host.GetVisualDescendants().OfType<MessageBox>().Single()
                    : (MessageBox)host.OwnedWindows.Single().Content!;
                var body = dialog.FindControl<TextBlock>("BodyText")!;
                var buttons = dialog.FindControl<WrapPanel>("ButtonsHostPanel")!;
                var librarySelector = dialog.FindControl<ComboBox>("LibrarySelector")!;
                Check(body.Bounds.Height > 100 && body.Bounds.Width < 520 &&
                      buttons.Children.OfType<Button>().All(b => b.Bounds.Right <= buttons.Bounds.Width + 1),
                    $"message wraps and all buttons fit in {(singleWindow ? "single-window overlay" : "native window")}");
                Check(buttons.Children.OfType<Button>().All(b => b.HorizontalContentAlignment == HorizontalAlignment.Center),
                    "Futuristic centers the confirmation button labels");
                Check((string?)librarySelector.SelectedItem == first, "engine confirmation defaults to the first library");
                if (singleWindow)
                {
                    librarySelector.IsDropDownOpen = true;
                    var dropdownEscape = RaiseEscape(host);
                    Check(!dropdownEscape.Handled && !pending.IsCompleted,
                        "Escape remains available to the open library picker without closing the dialog");
                    librarySelector.IsDropDownOpen = false;
                }
                librarySelector.SelectedIndex = 1;
                var button = buttons.Children.OfType<Button>().Single(b =>
                    Equals(b.Content, singleWindow ? "Developer mode" : "Yes"));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(pending);
                Check(pending.Result == (singleWindow ? MessageBox.MessageBoxResult.InstallDeveloper : MessageBox.MessageBoxResult.Yes, second),
                    "engine confirmation returns both the action and the selected library");
            }

            settings.singleViewMode = false;
            var native = MessageBox.Show(host, "Continue?", "Native dialog", MessageBox.MessageBoxButtons.YesNo);
            var nativeEscape = RaiseEscape(host.OwnedWindows.Single());
            Check(nativeEscape.Handled, "the native dialog handles Escape at window level");
            Pump(native);
            Check(native.Result == MessageBox.MessageBoxResult.Cancel, "Escape cancels the native Yes/No dialog");

            settings.singleViewMode = true;
            var below = MessageBox.Show(host, "Continue?", "Lower dialog", MessageBox.MessageBoxButtons.YesNo);
            var above = MessageBox.Show(host, "Information", "Upper dialog", MessageBox.MessageBoxButtons.OK);
            // Route the event from the main view, outside the visual tree of both dialogs.
            var overlayEscape = RaiseEscape((MainView)host.Content!);
            Check(overlayEscape.Handled && !below.IsCompleted,
                "Escape from outside the overlays is handled only by the topmost dialog");
            Pump(above);
            Check(above.Result == MessageBox.MessageBoxResult.Cancel, "Escape dismisses an OK dialog as Cancel");
            host.GetVisualDescendants().OfType<MessageBox>().Single().FindControl<WrapPanel>("ButtonsHostPanel")!
                .Children.OfType<Button>().Single(b => b.Content is "No").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(below);
            Check(below.Result == MessageBox.MessageBoxResult.No, "clicking No returns No");

            settings.libraryPaths = new() { first };
            var singleLibrary = MessageBox.ShowWithLibrary(host, "Install this engine?", "Install FSO engine build",
                MessageBox.MessageBoxButtons.YesNo);
            Pump();
            var prompt = host.GetVisualDescendants().OfType<MessageBox>().Single();
            Check(!prompt.FindControl<ComboBox>("LibrarySelector")!.IsEffectivelyVisible,
                "the confirmation hides its library picker when there is only one library");
            prompt.FindControl<WrapPanel>("ButtonsHostPanel")!.Children.OfType<Button>()
                .Single(b => b.Content is "Yes").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(singleLibrary);
            Check(singleLibrary.Result == (MessageBox.MessageBoxResult.Yes, first),
                "the only configured library is returned even when the picker is hidden");
            EngineInstallDialogChecks(host, engine, first, second);

            settings.singleViewMode = false;
            var failedClose = MessageBox.Show(host, "Continue?", "Failed dismissal", MessageBox.MessageBoxButtons.YesNo);
            var failedWindow = host.OwnedWindows.Single();
            failedWindow.Closed += (_, _) => throw new InvalidOperationException("Test dismissal failure");
            ((MessageBox)failedWindow.Content!).FindControl<WrapPanel>("ButtonsHostPanel")!
                .Children.OfType<Button>().Single(b => b.Content is "Yes").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(failedClose);
            Check(failedClose.Result == MessageBox.MessageBoxResult.Cancel,
                "a dismissal failure cancels the confirmation before publishing an affirmative result");
        }
        finally
        {
            settings.singleViewMode = originalMode;
            settings.libraryPaths = originalLibraries;
            MainView.instance = originalMainView;
            host.Close();
        }

        var tasks = new TaskViewModel();
        var alternative = Pkg("alternative", "optional");
        alternative.environment = package.environment;
        alternative.files = Array.Empty<ModFile>();
        alternative.executables = new() { new() { file = "alternative.exe" } };
        engine.packages.Add(alternative);
        var install = tasks.InstallBuild(new FsoBuild(engine), null, engine, libraryPath: second,
            selectedPackages: new HashSet<(string, string?)> { (alternative.name, alternative.folder) });
        Pump(install);
        var installed = install.Result!;
        var buildPath = Path.Combine(second, "bin", engine.id + "-" + engine.version);
        Check(Path.TrimEndingDirectorySeparator(installed.folderPath) == buildPath && File.Exists(Path.Combine(buildPath, "mod.json")),
            "the queued engine install writes the build in the selected library");
        Check(installed.modData!.packages.Single().name == alternative.name && engine.packages.Count == 2,
            "manual engine installation honors the selected platform package and preserves the release manifest for retries");

        var extra = new ModPackage { name = "extra", isSelected = false, filelist = new[] { new ModFilelist { filename = "extra.txt" } } };
        installed.modData!.packages.Add(extra);
        File.WriteAllText(Path.Combine(buildPath, "extra.txt"), "installed package");
        var modify = tasks.InstallBuild(installed, null, installed.modData, modifyPkgs: new() { extra });
        Pump(modify);
        Check(modify.Result != null && !File.Exists(Path.Combine(buildPath, "extra.txt")) &&
              Path.TrimEndingDirectorySeparator(modify.Result.folderPath) == buildPath &&
              !Directory.Exists(Path.Combine(first, "bin", engine.id + "-" + engine.version)),
            "modifying the build uses the installed library and leaves the default library untouched");
        EnginePackageConflictChecks(tasks, modify.Result!, package.environment!);
        EngineDownloadCancellationChecks(tasks, engine);
        ModDownloadCancellationChecks(tasks, first);
        InstalledModUpdateChecks(tasks, second);
        StagedDeveloperVpChecks(tasks, second, output);
        ArchiveHashCancellationChecks();

        var source = Directory.CreateDirectory(Path.Combine(output, "custom-build-source")).FullName;
        File.WriteAllText(Path.Combine(source, "fixture.exe"), "custom engine payload");
        var importer = new AddUserBuildViewModel
        {
            BuildName = "Custom engine", BuildVersion = "1.0.0", Release = "fixture.exe", X64 = true, Stage2 = true
        };
        var importerType = typeof(AddUserBuildViewModel);
        importerType.GetField("folderPath", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(importer, source);
        importerType.GetField("buildId", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(importer, "test-custom-library-engine");
        var importView = new AddUserBuildView { DataContext = importer };
        var importHost = new Window { Content = importView, Width = 540, Height = 650 };
        importHost.Show();
        Pump();
        var importPicker = importView.GetVisualDescendants().OfType<ComboBox>().Single();
        importPicker.SelectedIndex = 1;
        Check(importPicker.IsEffectivelyVisible && importer.BuildNewPath == Path.Combine(second, "bin", "test-custom-library-engine"),
            "custom build import updates its preview when the library changes");
        importView.GetVisualDescendants().OfType<Button>().Single(button => button.Content is "Import build")
            .Command!.Execute(null);
        for (var deadline = DateTime.UtcNow.AddSeconds(4); importer.IsCopying && DateTime.UtcNow < deadline;)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Pump();
        Check(Knossos.NET.Knossos.GetInstalledBuild("test-custom-library-engine", "1.0.0") != null &&
              File.ReadAllText(Path.Combine(importer.BuildNewPath, "fixture.exe")) == "custom engine payload",
            "custom build import copies and registers the executable in the selected library");
        importHost.Close();
    }

    private static void BuildCopyDirectoryTimestampCheck(string output)
    {
        var source = Path.Combine(output, "build-copy-source");
        var staging = Path.Combine(output, "build-copy-staging");
        var packageFolder = Directory.CreateDirectory(Path.Combine(source, "windows", "x64_avx")).FullName;
        File.WriteAllText(Path.Combine(packageFolder, "fixture.exe"), "engine payload");
        var oldTimestamp = Directory.GetLastWriteTimeUtc(packageFolder).AddMinutes(-5);
        var snapshot = ModLibraryMove.CopyTree(source, staging, CancellationToken.None, _ =>
            Directory.SetLastWriteTimeUtc(packageFolder, oldTimestamp))!;
        Check(snapshot.FindChangedPath(CancellationToken.None) == null &&
              File.ReadAllText(Path.Combine(staging, "windows", "x64_avx", "fixture.exe")) == "engine payload",
            "copying engine files tolerates a directory timestamp change");
        var newFolder = Directory.CreateDirectory(Path.Combine(packageFolder, "new-folder")).FullName;
        Check(snapshot.FindChangedPath(CancellationToken.None) == newFolder,
            "validating copied engine files detects an added directory");
    }

    private static void EnginePackageConflictChecks(TaskViewModel tasks, FsoBuild installed, string environment)
    {
        var userFile = Path.Combine(installed.folderPath, "local-settings.txt");
        File.WriteAllText(userFile, "before package download");
        var added = new ModPackage
        {
            name = "downloaded-package", environment = environment, isSelected = true,
            files = new[] { new ModFile { filename = "engine.zip", urls = new[] { "https://example.invalid/engine.zip" } } }
        };
        var download = new PausableBuildDownload(BuildPackageArchive());
        var httpFactory = typeof(KnUtils).GetField("httpClientFactory", BindingFlags.NonPublic | BindingFlags.Static)!;
        var previousFactory = httpFactory.GetValue(null);
        string? error = null;
        try
        {
            httpFactory.SetValue(null, download);
            var pending = tasks.InstallBuild(installed, null, installed.modData, modifyPkgs: new() { added },
                reportError: message => error = message);
            Pump(download.Reading.Task);
            File.AppendAllText(userFile, " and edited while downloading");
            download.Resume.TrySetResult(true);
            Pump(pending);

            var packageFile = Path.Combine(installed.folderPath, "downloaded.txt");
            Check(pending.Result == null && error?.Contains("local-settings.txt", StringComparison.Ordinal) == true &&
                  !File.Exists(packageFile) && Knossos.NET.Knossos.GetInstalledBuild(installed.id, installed.version) == installed &&
                  File.ReadAllText(userFile).EndsWith("edited while downloading", StringComparison.Ordinal),
                "adding a package preserves the installed engine and reports a file changed during the download");

            var retry = tasks.InstallBuild(installed, null, installed.modData, modifyPkgs: new() { added },
                reportError: message => error = message);
            Pump(retry);
            Check(retry.Result?.modData?.packages.Any(package => package.name == added.name) == true &&
                  File.Exists(packageFile) && File.ReadAllText(userFile).EndsWith("edited while downloading", StringComparison.Ordinal),
                "retrying an engine package change preserves the edited file and installs the new package");
        }
        finally
        {
            download.Resume.TrySetResult(true);
            httpFactory.SetValue(null, previousFactory);
        }
    }

    private static void EngineDownloadCancellationChecks(TaskViewModel tasks, Mod engine)
    {
        var release = Copy(engine);
        release.id = "engine-download-cancellation";
        release.packages = new() { release.packages[0] };
        var archive = BuildPackageArchive();
        release.packages[0].files = new[]
        {
            new ModFile
            {
                filename = "engine.zip", urls = new[] { "https://example.invalid/engine.zip" },
                checksum = new[] { "sha256", Convert.ToHexString(SHA256.HashData(archive)) }
            }
        };

        var download = new PausableBuildDownload(archive);
        var httpFactory = typeof(KnUtils).GetField("httpClientFactory", BindingFlags.NonPublic | BindingFlags.Static)!;
        var previousFactory = httpFactory.GetValue(null);
        var bin = Directory.CreateDirectory(Path.Combine(Knossos.NET.Knossos.GetKnossosLibraryPath()!, "bin")).FullName;
        var destination = Path.Combine(bin, release.id + "-" + release.version);
        var priorStaging = Directory.GetDirectories(bin, ModLibraryMove.TemporaryDirectoryPrefix + "*");
        try
        {
            httpFactory.SetValue(null, download);
            using var exceptions = new CancellationExceptionObserver(typeof(TaskItemViewModel), typeof(KnUtils));
            var row = new FsoBuildItemViewModel(new FsoBuild(release));
            var pending = row.DownloadBuildExternalAsync(release);
            Pump(download.Reading.Task);
            var task = row.ActiveTask!;
            row.CancelDownloadCommand.Execute(null);
            download.Resume.TrySetResult(false);
            Pump(pending);

            Check(!pending.Result && task.IsCancelled && !task.CancelButtonVisible && task.Detail.Length == 0 &&
                  !row.IsDownloading && tasks.IsSafeState(), "cancelling an active engine download releases the card and task queue");
            task.CancelTaskCommand();
            Check(exceptions.Observed == null, "an engine download can report cancellation without throwing from the task code");
            Check(!Directory.Exists(destination) && Knossos.NET.Knossos.GetInstalledBuild(release.id, release.version) == null &&
                  Directory.GetDirectories(bin, ModLibraryMove.TemporaryDirectoryPrefix + "*").ToHashSet().SetEquals(priorStaging),
                "cancelling during download leaves no registered build or staged archive");

            var retry = row.DownloadBuildExternalAsync(release);
            Pump(retry);
            Check(retry.Result && row.IsInstalled && File.Exists(Path.Combine(destination, "downloaded.txt")),
                "a cancelled engine download can be retried from the same card");
        }
        finally
        {
            download.Resume.TrySetResult(false);
            httpFactory.SetValue(null, previousFactory);
        }
    }

    private static void ModDownloadCancellationChecks(TaskViewModel tasks, string library)
    {
        var package = Pkg("core", "required");
        package.isSelected = true;
        var archive = BuildPackageArchive();
        package.files = new[]
        {
            new ModFile
            {
                filename = "mod.zip", urls = new[] { "https://example.invalid/mod.zip" },
                checksum = new[] { "sha256", Convert.ToHexString(SHA256.HashData(archive)) }
            }
        };
        var release = Make("mod-download-cancellation", "1.0.0", package);
        Mod Request()
        {
            var request = Copy(release);
            request.packages[0].isSelected = true;
            return request;
        }
        var download = new PausableBuildDownload(archive);
        var httpFactory = typeof(KnUtils).GetField("httpClientFactory", BindingFlags.NonPublic | BindingFlags.Static)!;
        var previousFactory = httpFactory.GetValue(null);
        var destination = Path.Combine(library, release.id, release.id + "-" + release.version);
        try
        {
            httpFactory.SetValue(null, download);
            using var exceptions = new CancellationExceptionObserver(typeof(TaskItemViewModel), typeof(KnUtils));
            TaskItemViewModel? task = null;
            using var operation = new ModInstallOperation(current => task = current);
            var installing = tasks.InstallModAsync(Request(), operation: operation, libraryPath: library,
                reportError: _ => { });
            Pump(Task.WhenAny(download.Reading.Task, installing));
            Check(download.Reading.Task.IsCompletedSuccessfully && task != null,
                "the mod installer reaches an active archive download");
            task!.CancelTaskCommand();
            download.Resume.TrySetResult(false);
            Pump(installing);
            operation.Dispose();

            Check(!installing.Result && task.IsCancelled && tasks.IsSafeState() && !Directory.Exists(destination) &&
                  Knossos.NET.Knossos.GetInstalledMod(release.id, release.version) == null,
                "cancelling a mod download leaves the queue and installation directory clean");
            task.CancelTaskCommand();
            Check(exceptions.Observed == null, "cancelling a mod download does not throw from installation code");

            TaskItemViewModel? extractionParent = null;
            TaskItemViewModel? extractionChild = null;
            bool extractionErrorReported = false;
            using var extractionOperation = new ModInstallOperation(parent =>
            {
                extractionParent = parent;
                parent.TaskList.CollectionChanged += (_, change) =>
                {
                    if (change.NewItems?[0] is not TaskItemViewModel { Name: "Extracting mod.zip" } child) return;
                    extractionChild = child;
                    parent.CancelTaskCommand();
                };
            });
            var cancellingExtraction = tasks.InstallModAsync(Request(), operation: extractionOperation, libraryPath: library,
                reportError: _ => extractionErrorReported = true);
            Pump(cancellingExtraction);
            extractionOperation.Dispose();
            Check(!cancellingExtraction.Result && extractionParent is { IsCancelled: true, IsFailed: false } &&
                  extractionChild is { IsCancelled: true, IsFailed: false } && !extractionErrorReported &&
                  exceptions.Observed == null && tasks.IsSafeState() && !Directory.Exists(destination),
                "cancelling as mod extraction starts cleans up and releases the queue without reporting a failure");

            var retry = tasks.InstallModAsync(Request(), libraryPath: library, reportError: _ => { });
            Pump(retry);
            Check(retry.Result && File.Exists(Path.Combine(destination, "downloaded.txt")),
                "a cancelled mod download can be installed on retry");
        }
        finally
        {
            download.Resume.TrySetResult(false);
            httpFactory.SetValue(null, previousFactory);
        }
    }

    private static void InstalledModUpdateChecks(TaskViewModel tasks, string library)
    {
        var mod = Make("staged-mod-update", "1.0.0", Pkg("core", "required"), Pkg("obsolete", "optional"));
        mod.installed = true;
        var parent = Path.Combine(library, mod.id);
        mod.fullPath = Directory.CreateDirectory(Path.Combine(parent, mod.id + "-" + mod.version)).FullName;
        var manifest = Path.Combine(mod.fullPath, "mod.json");
        var settings = Path.Combine(mod.fullPath, "mod_settings.json");
        var obsolete = Path.Combine(mod.fullPath, "obsolete.tbl");
        var payload = Path.Combine(mod.fullPath, "downloaded.txt");
        var userFile = Path.Combine(mod.fullPath, "user.tbl");
        var localArchive = Path.Combine(mod.fullPath, "mod.zip");
        mod.packages[1].filelist = new[] { new ModFilelist { filename = "obsolete.tbl" } };
        File.WriteAllText(obsolete, "original package");
        File.WriteAllText(payload, "original payload");
        File.WriteAllText(userFile, "user data");
        File.WriteAllText(localArchive, "user's local archive");
        var probe = Path.Combine(parent, "hardlink-probe");
        var supportsHardlinks = HardLink.CreateFileLink(userFile, probe, logFailure: false);
        File.Delete(probe);
        mod.SaveJson();
        mod.modSettings.SetInitialFilePath(mod.fullPath);
        mod.modSettings.customCmdLine = "-nosound";
        mod.modSettings.Save();
        Knossos.NET.Knossos.AddMod(mod);
        var originalManifest = File.ReadAllText(manifest);
        var originalSettings = File.ReadAllText(settings);
        bool StagingIsClean() => !Directory.EnumerateDirectories(parent, ModLibraryMove.TemporaryDirectoryPrefix + "*").Any();
        bool OriginalIsIntact() => File.ReadAllText(manifest) == originalManifest && File.ReadAllText(settings) == originalSettings &&
            File.ReadAllText(obsolete) == "original package" && File.ReadAllText(payload) == "original payload" &&
            mod.packages.Select(p => p.name).SequenceEqual(new[] { "core", "obsolete" }) && File.ReadAllText(localArchive) == "user's local archive";

        var archive = BuildPackageArchive();
        Mod Request()
        {
            var request = Copy(mod);
            request.description = "Updated description";
            request.packages.Single(p => p.name == "core").isSelected = true;
            var addition = Pkg("new", "optional");
            addition.isSelected = true;
            addition.files = new[] { new ModFile { filename = "mod.zip", urls = new[] { "https://example.invalid/mod.zip" } } };
            request.packages.Add(addition);
            return request;
        }

        var download = new PausableBuildDownload(archive);
        var httpFactory = typeof(KnUtils).GetField("httpClientFactory", BindingFlags.NonPublic | BindingFlags.Static)!;
        var previousFactory = httpFactory.GetValue(null);
        try
        {
            httpFactory.SetValue(null, download);
            using var exceptions = new CancellationExceptionObserver(typeof(TaskItemViewModel), typeof(KnUtils));
            string? error = null;
            using var operation = new ModInstallOperation(_ => { });
            var installing = tasks.InstallModAsync(Request(), operation: operation, reportError: message => error = message);
            Pump(Task.WhenAny(download.Reading.Task, installing));
            Check(download.Reading.Task.IsCompletedSuccessfully && OriginalIsIntact(),
                "a package update downloads in staging while the installed mod remains intact");
            operation.Cancel();
            download.Resume.TrySetResult(false);
            Pump(installing);
            operation.Dispose();
            Check(!installing.Result && error == null && exceptions.Observed == null && OriginalIsIntact() && StagingIsClean() && tasks.IsSafeState(),
                "cancelling a staged mod update preserves files, metadata and settings and releases the queue");

            var userData = "user data";
            foreach (var allowHardlinks in new[] { true, false })
            {
                download = new PausableBuildDownload(archive);
                httpFactory.SetValue(null, download);
                error = null;
                var conflicting = tasks.InstallModAsync(Request(), allowHardlinks: allowHardlinks, reportError: message => error = message);
                Pump(Task.WhenAny(download.Reading.Task, conflicting));
                Check(download.Reading.Task.IsCompletedSuccessfully, "the mod update reaches a pending download before the conflict");
                var staged = Directory.EnumerateDirectories(parent, ModLibraryMove.TemporaryDirectoryPrefix + "*").Single();
                var stagedUserFile = Path.Combine(staged, "replacement", "user.tbl");
                var previousData = userData;
                userData += " edited during download";
                File.AppendAllText(userFile, " edited during download");
                var usesHardlinks = allowHardlinks && supportsHardlinks;
                Check(File.ReadAllText(stagedUserFile) == (usesHardlinks ? userData : previousData), usesHardlinks
                    ? "staging reuses existing files as hardlinks when available"
                    : "staging preserves an independent copy when hardlinks are unavailable or disabled");
                download.Resume.TrySetResult(true);
                Pump(conflicting);
                Check(!conflicting.Result && error?.Contains("user.tbl", StringComparison.Ordinal) == true && OriginalIsIntact() && StagingIsClean() && tasks.IsSafeState(),
                    "an external edit aborts the mod update without overwriting linked files or discarding an existing archive");
            }

            var retry = tasks.InstallModAsync(Request(), reportError: message => error = message);
            Pump(retry);
            Check(retry.Result && mod.packages.Select(p => p.name).SequenceEqual(new[] { "core", "new" }) &&
                mod.description == "Updated description" && !File.Exists(obsolete) && File.ReadAllBytes(payload).SequenceEqual(new byte[] { 42 }) &&
                File.ReadAllText(userFile) == userData && File.ReadAllText(settings) == originalSettings && File.ReadAllText(localArchive) == "user's local archive" &&
                ReferenceEquals(mod, Knossos.NET.Knossos.GetInstalledMod(mod.id, mod.version)) && StagingIsClean(),
                "retry publishes the complete mod update, preserves unrelated files and refreshes the registered release");
        }
        finally
        {
            download.Resume.TrySetResult(false);
            httpFactory.SetValue(null, previousFactory);
        }
    }

    private static void StagedDeveloperVpChecks(TaskViewModel tasks, string library, string output)
    {
        var vpSource = Directory.CreateDirectory(Path.Combine(output, "developer-vp-fixture"));
        var vpData = Directory.CreateDirectory(Path.Combine(vpSource.FullName, "data"));
        File.WriteAllText(Path.Combine(vpData.FullName, "ships.tbl"), "new VP content");
        var vpPath = Path.Combine(output, "developer-package.vp");
        var vp = new VP.NET.VPContainer();
        vp.AddFolderToRoot(vpSource.FullName);
        Pump(vp.SaveAsAsync(vpPath));
        using var archiveBytes = new MemoryStream();
        using (var archive = new ZipArchive(archiveBytes, ZipArchiveMode.Create, leaveOpen: true))
            archive.CreateEntryFromFile(vpPath, "developer-package.vp");

        var mod = Make("staged-developer-vp", "1.0.0", Pkg("core", "required"));
        mod.installed = true;
        mod.devMode = true;
        mod.fullPath = Path.Combine(library, mod.id, mod.id + "-" + mod.version);
        mod.packages[0].folder = "content";
        var data = Directory.CreateDirectory(Path.Combine(mod.fullPath, "content", "data"));
        var userFile = Path.Combine(data.FullName, "ships.tbl");
        File.WriteAllText(userFile, "original developer content");
        mod.SaveJson();
        Knossos.NET.Knossos.AddMod(mod);

        var request = Copy(mod);
        var addition = Pkg("vp", "optional");
        addition.folder = "content";
        addition.isVp = true;
        addition.isSelected = true;
        addition.files = new[] { new ModFile { filename = "vp.zip", urls = new[] { "https://example.invalid/vp.zip" } } };
        request.packages.Add(addition);

        var download = new PausableBuildDownload(archiveBytes.ToArray());
        var httpFactory = typeof(KnUtils).GetField("httpClientFactory", BindingFlags.NonPublic | BindingFlags.Static)!;
        var previousFactory = httpFactory.GetValue(null);
        try
        {
            httpFactory.SetValue(null, download);
            string? error = null;
            var updating = tasks.InstallModAsync(request, reportError: message => error = message);
            Pump(Task.WhenAny(download.Reading.Task, updating));
            Check(download.Reading.Task.IsCompletedSuccessfully, "the developer package reaches the VP download");
            var unrelatedFile = Path.Combine(mod.fullPath, "local-notes.txt");
            File.WriteAllText(unrelatedFile, "user edit");
            download.Resume.TrySetResult(true);
            Pump(updating);
            Check(!updating.Result && error?.Contains("local-notes.txt", StringComparison.Ordinal) == true &&
                File.ReadAllText(userFile) == "original developer content" && mod.packages.Count == 1,
                "VP extraction cannot overwrite a linked developer file if the update is aborted");

            var retry = tasks.InstallModAsync(request, reportError: message => error = message);
            Pump(retry);
            Check(retry.Result && File.ReadAllText(userFile) == "new VP content" && File.ReadAllText(unrelatedFile) == "user edit" &&
                mod.packages.Any(p => p.name == "vp") && !File.Exists(Path.Combine(mod.fullPath, "content", "developer-package.vp")),
                "retrying the developer update publishes the extracted VP files and preserves the user edit");
        }
        finally
        {
            download.Resume.TrySetResult(false);
            httpFactory.SetValue(null, previousFactory);
        }
    }

    private static void ArchiveHashCancellationChecks()
    {
        var archive = BuildPackageArchive();
        using var source = new PausedHashStream(archive);
        using var cancellation = new CancellationTokenSource();
        using var exceptions = new CancellationExceptionObserver(typeof(KnUtils));
        var hashing = KnUtils.TryComputeSha256Async(source, cancellation.Token);
        Pump(Task.WhenAny(source.ReadPaused.Task, hashing));
        Check(source.ReadPaused.Task.IsCompletedSuccessfully, "the SHA-256 calculation reaches a pending archive read");
        cancellation.Cancel();
        source.ReadResult.TrySetCanceled(cancellation.Token);
        Pump(hashing);
        Check(hashing.Result == null && exceptions.Observed == null,
            "cancelling SHA-256 verification raises no cancellation exception in the launcher");

        using var retry = new MemoryStream(archive);
        var completed = KnUtils.TryComputeSha256Async(retry, CancellationToken.None);
        Pump(completed);
        Check(completed.Result is { } digest && digest.SequenceEqual(SHA256.HashData(archive)),
            "repeating verification after cancellation computes the full archive digest");
    }

    private sealed class PausedHashStream(byte[] archive) : MemoryStream(archive)
    {
        internal TaskCompletionSource ReadPaused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<int> ReadResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == 0) return base.ReadAsync(buffer[..1], cancellationToken);
            ReadPaused.TrySetResult();
            return new ValueTask<int>(ReadResult.Task);
        }
    }

    private sealed class CancellationExceptionObserver : IDisposable
    {
        private readonly string[] declaringTypes;
        private Exception? observed;
        internal Exception? Observed => Volatile.Read(ref observed);

        internal CancellationExceptionObserver(params Type[] types)
        {
            declaringTypes = types.Select(type => type.FullName!).ToArray();
            AppDomain.CurrentDomain.FirstChanceException += Observe;
        }

        private void Observe(object? sender, FirstChanceExceptionEventArgs args)
        {
            if (args.Exception is not OperationCanceledException) return;
            var origin = args.Exception.TargetSite?.DeclaringType;
            if (origin == typeof(CancellationToken))
            {
                // ThrowIfCancellationRequested starts in the framework. Inspect the code that called it.
                origin = new StackTrace().GetFrames().Select(frame => frame.GetMethod()?.DeclaringType)
                    .SkipWhile(type => type != typeof(CancellationToken))
                    .FirstOrDefault(type => type != typeof(CancellationToken));
            }
            if (origin?.FullName is { } name &&
                declaringTypes.Any(type => name.StartsWith(type, StringComparison.Ordinal)))
                Interlocked.CompareExchange(ref observed, args.Exception, null);
        }

        public void Dispose() => AppDomain.CurrentDomain.FirstChanceException -= Observe;
    }

    private static byte[] BuildPackageArchive()
    {
        using var archiveBytes = new MemoryStream();
        using (var archive = new ZipArchive(archiveBytes, ZipArchiveMode.Create, leaveOpen: true))
        using (var file = archive.CreateEntry("downloaded.txt").Open())
            file.WriteByte(42);
        return archiveBytes.ToArray();
    }

    private sealed class PausableBuildDownload(byte[] archive) : IHttpClientFactory
    {
        internal TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int requests;

        public HttpClient CreateClient(string name) => new(new ArchiveResponse(this));

        private sealed class ArchiveResponse(PausableBuildDownload owner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = Interlocked.Increment(ref owner.requests) == 1
                        ? new StreamContent(new PausedArchive(owner))
                        : new ByteArrayContent(owner.Bytes)
                });
        }

        private byte[] Bytes => archive;

        private sealed class PausedArchive(PausableBuildDownload owner) : MemoryStream(owner.Bytes)
        {
            private bool resumed;

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (Position == 0) return await base.ReadAsync(buffer[..1], cancellationToken);
                if (!resumed)
                {
                    owner.Reading.TrySetResult();
                    resumed = await owner.Resume.Task;
                    if (!resumed) return 0;
                }
                return await base.ReadAsync(buffer, cancellationToken);
            }
        }
    }

    private static void EngineInstallDialogChecks(Window host, Mod engine, string first, string second)
    {
        var privateReleases = typeof(Nebula).GetField("privateMods", BindingFlags.NonPublic | BindingFlags.Static)!;
        var savedReleases = privateReleases.GetValue(null);
        var settings = Knossos.NET.Knossos.globalSettings;
        var savedLibraries = settings.libraryPaths;
        privateReleases.SetValue(null, new[] { engine });
        try
        {
            var row = new FsoBuildItemViewModel(new FsoBuild(engine));
            settings.libraryPaths = new() { first };
            var singleLibrary = row.InstallCommand.ExecuteAsync(null);
            Pump();
            var packages = host.GetVisualDescendants().OfType<BuildPackagesView>().SingleOrDefault();
            Check(packages != null && !host.GetVisualDescendants().OfType<MessageBox>().Any(),
                "engine installation opens package selection directly with one library");
            packages!.Close();
            Pump(singleLibrary);

            row.HasWriteAccess = true;
            var developer = row.InstallCommand.ExecuteAsync(null);
            Pump();
            var mode = host.GetVisualDescendants().OfType<MessageBox>().Single();
            Check(mode.Title == "Engine installation mode" &&
                  !mode.FindControl<ComboBox>("LibrarySelector")!.IsEffectivelyVisible,
                "a single library still allows choosing the engine installation mode");
            RaiseEscape(host);
            Pump(developer);

            row.HasWriteAccess = false;
            settings.libraryPaths = new() { first, second };
            var multipleLibraries = row.InstallCommand.ExecuteAsync(null);
            Pump();
            var destination = host.GetVisualDescendants().OfType<MessageBox>().Single();
            Check(destination.FindControl<ComboBox>("LibrarySelector") is { IsEffectivelyVisible: true, ItemCount: 2 } &&
                  !host.GetVisualDescendants().OfType<BuildPackagesView>().Any(),
                "engine installation asks for a destination before package selection with two libraries");
            RaiseEscape(host);
            Pump(multipleLibraries);
        }
        finally
        {
            settings.libraryPaths = savedLibraries;
            privateReleases.SetValue(null, savedReleases);
        }
    }
}
