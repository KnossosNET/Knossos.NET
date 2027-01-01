using Avalonia.Controls;
using Avalonia.VisualTree;
using IonKiwi.lz4;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.LibraryTransfer;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Settings;
using Knossos.NET.Classes.Tasks;
using Knossos.NET.ViewModels.LibraryTransfer;
using Knossos.NET.Views.LibraryTransfer;
using System.Buffers.Binary;
using System.Formats.Tar;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using VP.NET;

static partial class Program
{
    static void LibraryTransferChecks(string output)
    {
        var previous = Knossos.NET.Knossos.globalSettings;
        var library = Directory.CreateDirectory(Path.Combine(output, "transfer-library")).FullName;
        var secondary = Directory.CreateDirectory(Path.Combine(output, "transfer-secondary")).FullName;
        var sourceFolder = Directory.CreateDirectory(Path.Combine(output, "transfer-source")).FullName;
        const int defaultThreads = 6;
        Knossos.NET.Knossos.globalSettings = new GlobalSettings { basePath = library, libraryPaths = [library, secondary],
            compressionMaxParallelism = defaultThreads };
        try { Pump(CheckTransfers()); }
        finally { Knossos.NET.Knossos.globalSettings = previous; }

        async Task CheckTransfers()
        {
            const string firstId = "transfer-check-first";
            var mod = CreateSource(firstId, "1.0.0");
            var nextVersion = CreateSource(firstId, "2.0.0");
            nextVersion.devMode = true;
            var dlc = CreateSource("transfer-check-dlc", "1.0.0");
            dlc.type = ModType.dlc;
            dlc.parent = mod.id;
            dlc.packages = [Pkg("core", "required", new ModDependency { id = mod.id, version = "1.0.0" })];
            var other = CreateSource("transfer-check-other", "1.0.0");
            var build = CreateSource("transfer-check-fso", "1.0.0");
            var nativePlatform = OperatingSystem.IsWindows() ? FsoExecEnvironment.Windows :
                OperatingSystem.IsMacOS() ? FsoExecEnvironment.MacOSX : FsoExecEnvironment.Linux;
            var architecture = RuntimeInformation.OSArchitecture switch
            {
                Architecture.X86 => FsoExecArch.x86,
                Architecture.Arm => FsoExecArch.arm32,
                Architecture.Arm64 => FsoExecArch.arm64,
                _ => FsoExecArch.x64
            };
            var environment = FsoBuild.GetEnviromentString(architecture, nativePlatform);
            build.type = ModType.engine;
            build.packages = [new() { name = "core", environment = environment,
                executables = [new() { file = "fixture.txt", properties = FsoBuild.FillProperties(environment) }] }];
            mod.modSettings.customCmdLine = "-fixture";
            mod.modSettings.EnabledDlcs = new Dictionary<string, string> { [dlc.id] = dlc.version, ["omitted"] = "1.0.0" };
            mod.modSettings.isCompressed = true;
            mod.description = "Persisted metadata";
            mod.SaveJson();
            mod.description = null;

            var data = Directory.CreateDirectory(Path.Combine(mod.fullPath, "data")).FullName;
            var compressedFile = Path.Combine(data, "fixture.tbl.lz41");
            var looseData = Enumerable.Repeat((byte)84, 32768).ToArray();
            using (var input = new MemoryStream(looseData))
            using (var compressed = File.Create(compressedFile)) VPCompression.CompressStream(input, compressed);
            const int largeFileSize = 18 * 1024 * 1024;
            using (var largeFile = File.Create(Path.Combine(data, "large-fixture.bin"))) largeFile.SetLength(largeFileSize);

            var export = new LibraryExportViewModel(mod, [nextVersion, mod]);
            Check(export.Compression == LibraryArchiveCompression.Lz4 && export.XzThreads == defaultThreads,
                "individual export defaults to LZ4 and uses the mod compression thread count when XZ is chosen");
            export.XzThreads = 2;
            using (var nextExport = new LibraryExportViewModel(mod, [mod]))
                Check(nextExport.XzThreads == defaultThreads && Knossos.NET.Knossos.globalSettings.compressionMaxParallelism == defaultThreads,
                    "changing the XZ thread count is local to the current export");
            Check(export.Plan!.Items.Select(item => item.Mod).SequenceEqual([mod]), "export initially selects only the active version");
            export.SelectAllVersionsCommand.Execute(null);
            Check(export.Plan.Items.Count == 2, "export can select all versions");

            var plan = new LibraryExportPlan([new(mod, true, true), new(dlc, true, false), new(nextVersion, true, false), new(other, false, false), new(build, false, false)],
                [new(0, 1, TransferRelationshipKind.EnabledDlc), new(0, 3, TransferRelationshipKind.Dependency), new(0, 4, TransferRelationshipKind.Dependency)], []);
            var plain = Path.Combine(output, "fixture.kne");
            var lz4 = Path.Combine(output, "fixture.kne.lz4");
            var xz = Path.Combine(output, "fixture.kne.xz");
            foreach (var (path, compression) in new[] { (plain, LibraryArchiveCompression.None), (lz4, LibraryArchiveCompression.Lz4),
                (xz, LibraryArchiveCompression.Xz) })
            {
                var updates = new List<LibraryTransferProgress>();
                await using var stream = File.Create(path);
                await LibraryTransferArchive.WriteAsync(stream, plan, compression, updates.Add, CancellationToken.None, export.XzThreads);
                var positions = updates.Where(update => update.TotalBytes.HasValue).Select(update => update.BytesProcessed).ToArray();
                Check(positions.Any(bytes => bytes > largeFileSize / 4 && bytes < largeFileSize) &&
                    positions.SequenceEqual(positions.Order()) && updates[^1].BytesProcessed == updates[^1].TotalBytes,
                    $"{Path.GetFileName(path)} reports byte progress within a large file and reaches its exact payload size");
                if (path == xz)
                    Check(updates.Any(update => update.Activity.StartsWith("Staging", StringComparison.Ordinal) && update.BytesProcessed >= looseData.Length),
                        "XZ export reports bytes unpacked during staging");
            }
            var raw = await Open(plain);
            await using (var frame = File.OpenRead(lz4))
            {
                var firstBlock = new byte[256 * 1024];
                await using (var decoder = LibraryLz4Stream.OpenDecoder(frame, CancellationToken.None))
                    await decoder.ReadExactlyAsync(firstBlock);
                frame.Position = 7; // Magic, descriptor and descriptor checksum.
                var blockHeader = new byte[sizeof(int)];
                await frame.ReadExactlyAsync(blockHeader);
                var expected = new byte[firstBlock.Length + 2048];
                var size = LZ4RawUtility.CompressHC(firstBlock, 0, firstBlock.Length, expected, 0, 3);
                var encodedSize = BinaryPrimitives.ReadInt32LittleEndian(blockHeader);
                Check(encodedSize == size, "the first transfer block has the size of the HC level 3 reference");
                var encoded = new byte[encodedSize];
                await frame.ReadExactlyAsync(encoded);
                Check(encoded.AsSpan().SequenceEqual(expected.AsSpan(0, size)), "the transfer encoder writes an HC level 3 block");
            }
            var fast = await LibraryImportSource.ReadAsync(Path.GetFileName(lz4),
                () => Task.FromResult<Stream>(new FragmentedLz4Input(File.ReadAllBytes(lz4))), CancellationToken.None);
            var packed = await Open(xz);
            Check(fast.ExpectedCompression == LibraryArchiveCompression.Lz4 && fast.Metadata.SequenceEqual(raw.Metadata) &&
                new FileInfo(lz4).Length < new FileInfo(plain).Length,
                "standard LZ4 compresses the outer TAR and preserves its manifest across short reads");
            Check(raw.Manifest.Items[0].Compressed && raw.Manifest.Items[0].Files.Any(file => file.Path == "data/fixture.tbl.lz41"),
                "TAR exports retain LZ41 files and record compression separately");
            Check(!packed.Manifest.Items[0].Compressed && packed.Manifest.Items[0].Files.Any(file => file.Path == "data/fixture.tbl" && file.Size == looseData.Length) &&
                File.Exists(compressedFile) && !File.Exists(Path.Combine(data, "fixture.tbl")),
                "XZ exports stage and decompress LZ41 without changing the installed copy");
            Check(packed.Manifest.Items[1].MatchesDlcTarget(mod) && !packed.Manifest.Items[1].MatchesDlcTarget(nextVersion),
                "DLC import preview filters by mod identity and target version");
            var manifestBuild = packed.Manifest.Items[4];
            var foreignBuild = manifestBuild with { Executables = [new(FsoExecType.Release, architecture,
                OperatingSystem.IsWindows() ? FsoExecEnvironment.Linux : FsoExecEnvironment.Windows)] };
            Check(manifestBuild.IsCompatible && !foreignBuild.IsCompatible, "build metadata distinguishes a compatible executable from a foreign platform");

            var import = new LibraryImportViewModel([library, secondary], library);
            import.Load([packed], [], null);
            var row = import.Groups[0].Items[0];
            import.ImportAll = false;
            Check(!import.CanImport, "deselecting all prevents import");
            import.ImportAll = true;
            import.AllLibraries = secondary;
            row.Library = library;
            Check(import.CanImport && row.Library == library && import.Groups[0].Items[1].Library == secondary && !row.ImportSettings,
                "import supports a global library, item overrides, and opt-in mod settings");

            foreach (var width in new[] { 320, 750 })
            {
                var host = new Window { Width = width, Height = 580 };
                host.Content = new LibraryExportView { DataContext = export };
                host.Show();
                Pump();
                Check(host.Content is Control exportView && exportView.Bounds.Width <= width, $"export dialog lays out at {width}px");
                host.Content = new LibraryImportView { DataContext = import };
                Pump();
                Check(host.Content is Control importView && importView.Bounds.Width <= width, $"import dialog lays out at {width}px");
                host.Close();
            }

            var installed = new Dictionary<string, Mod>();
            var errors = new List<string>();
            var importUpdates = new List<LibraryTransferProgress>();
            await Import(packed, [new(0, library, true), new(1, secondary, false), new(2, library, false), new(4, library, false)]);
            var installedMod = installed[mod.id + mod.version];
            Check(errors.Count == 0 && installed.Count == 4 && File.ReadAllBytes(Path.Combine(installedMod.fullPath, "data", "fixture.tbl")).SequenceEqual(looseData),
                "selective XZ import restores files across libraries");
            Check(installedMod.description == "Persisted metadata" && new FsoBuild(installed[build.id + build.version]).IsValidBuild(),
                "archive preserves the saved mod manifest and restores runnable build metadata");
            Check(installedMod.modSettings.customCmdLine == "-fixture" && !installedMod.modSettings.isCompressed &&
                installedMod.modSettings.EnabledDlcs?.Single().Key == dlc.id && installed[nextVersion.id + nextVersion.version].devMode,
                "optional settings, declared DLC activation and developer mode round-trip independently");
            var extracted = importUpdates.Where(update => update.Activity.StartsWith("Extracting " + mod, StringComparison.Ordinal)).ToArray();
            Check(extracted.Any(update => update.BytesProcessed > largeFileSize / 4 && update.BytesProcessed < largeFileSize) &&
                extracted[^1].BytesProcessed == packed.Manifest.Items[0].InstalledSize,
                "import reports bytes written while extracting a large file");

            var edited = Path.Combine(output, "fixture-edited.kne");
            await using (var input = File.OpenRead(plain))
            await using (var reader = new TarReader(input))
            await using (var destination = File.Create(edited))
            await using (var writer = new TarWriter(destination))
            {
                while (await reader.GetNextEntryAsync() is { } entry)
                {
                    if (entry.Name == raw.Manifest.Items[0].ArchivePath(0) + "/data/fixture.tbl.lz41") continue;
                    await writer.WriteEntryAsync(entry);
                    if (entry.Name == raw.Manifest.Items[3].ArchivePath(3) + "/mod.json")
                    {
                        using var bytes = new MemoryStream([1]);
                        await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile,
                            raw.Manifest.Items[3].ArchivePath(3) + "/unlisted.txt") { DataStream = bytes });
                    }
                }
            }
            await Import(await Open(edited), [new(0, secondary, false), new(3, secondary, false)]);
            Check(errors.Count == 1 && errors[0].Contains("fixture.tbl.lz41") &&
                installed.TryGetValue(other.id + other.version, out var good) && !File.Exists(Path.Combine(good.fullPath, "unlisted.txt")) &&
                !Directory.Exists(Path.Combine(secondary, mod.id, mod.id + "-" + mod.version)),
                "a removed file fails its item, unlisted additions are ignored, and a later item installs");

            using var cancel = new CancellationTokenSource();
            try
            {
                await LibraryArchiveImport.ImportAsync(raw, [new(0, secondary, false)], null,
                    (_, _) => throw new Exception("A cancelled item must not register"), (_, _) => Task.CompletedTask,
                    update => { if (update.TotalBytes.HasValue && update.BytesProcessed > largeFileSize / 4) cancel.Cancel(); },
                    (_, error) => throw error, cancel.Token);
                throw new Exception("Expected cancellation");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            Check(!Directory.EnumerateDirectories(secondary, ModLibraryMove.TemporaryDirectoryPrefix + "*", SearchOption.AllDirectories).Any(),
                "cancellation leaves no partial import directory");

            installed.Remove(mod.id + mod.version);
            await Import(fast, [new(0, secondary, false)]);
            var stored = installed[mod.id + mod.version];
            Check(stored.modSettings.customCmdLine == null && stored.modSettings.isCompressed &&
                File.Exists(Path.Combine(stored.fullPath, "data", "fixture.tbl.lz41")),
                "LZ4 import through short reads keeps existing LZ41 payloads and restores settings only when requested");

            await CheckBulkExport(environment);
            await CheckRetailTransfers(environment);
            await CheckRemoteImports();

            Task Import(LibraryImportSource archive, IReadOnlyList<LibraryImportSelection> selection) =>
                LibraryArchiveImport.ImportAsync(archive, selection, null, (_, imported) =>
                {
                    installed.Add(imported.id + imported.version, imported);
                    return Task.CompletedTask;
                }, (_, _) => Task.CompletedTask, importUpdates.Add, (_, error) => errors.Add(error.Message), CancellationToken.None);
        }

        async Task CheckBulkExport(string environment)
        {
            var first = CreateBulkSource(library, "bulk-campaign", "1.0.0", ModType.tc);
            var second = CreateBulkSource(library, first.id, "2.0.0", ModType.tc, developer: true);
            var common = CreateBulkSource(secondary, "bulk-common", "1.0.0", ModType.tc);
            var addon = CreateBulkSource(secondary, "bulk-dlc", "1.0.0", ModType.dlc);
            var engine = CreateBulkSource(secondary, "bulk-engine", "1.0.0", ModType.engine);
            var devAddon = CreateBulkSource(secondary, "bulk-dev-dlc", "1.0.0", ModType.dlc, developer: true);
            var devEngine = CreateBulkSource(secondary, "bulk-dev-engine", "1.0.0", ModType.engine, developer: true);
            addon.parent = devAddon.parent = first.id;
            addon.packages = devAddon.packages = [Pkg("core", "required", Dep(first.id))];
            engine.packages = [new() { name = "core", environment = environment,
                executables = [new() { file = "fixture.txt", properties = FsoBuild.FillProperties(environment) }] }];
            foreach (var release in new[] { first, second })
            {
                release.packages = [Pkg("core", "required", Dep(common.id))];
                release.modSettings.EnabledDlcs = new Dictionary<string, string> { [addon.id] = addon.version };
            }
            second.modSettings.customDependencies = [Dep(common.id), Dep(engine.id)];

            using var bulk = new LibraryExportViewModel(new LibraryExportInventory([first, second, common], [new(engine), new(devEngine)], [addon, devAddon]));
            Check(bulk.Compression == LibraryArchiveCompression.Lz4 && bulk.XzThreads == defaultThreads,
                "bulk export defaults to LZ4 and starts with the configured XZ thread count");
            var catalog = bulk.Catalog!;
            Check(catalog.Libraries.Select(option => option.Path).SequenceEqual([null, library, secondary]) &&
                catalog.Rows.OfType<ExportVersion>().Count() == 7 && !bulk.CanExport,
                "bulk export starts with all libraries visible and no selected releases");
            Check(catalog.Rows.OfType<ExportCatalogHeading>().Select(heading => heading.Title)
                    .SequenceEqual(["Mods", "DLCs", "Engine builds", "Developer mode", "Mods", "DLCs", "Engine builds"]),
                "bulk export groups all three content types and puts developer releases in a separate section");

            catalog.SelectedLibrary = catalog.Libraries[1];
            catalog.SelectShownCommand.Execute(null);
            bulk.Dependencies = true;
            bulk.Dlcs = true;
            await bulk.PreviewTask;
            var plan = bulk.Plan!;
            Check(catalog.Rows.OfType<ExportVersion>().Count() == 2 && catalog.SelectedCount == 2 &&
                plan.Items.Count == 4 && plan.Items.Single(item => item.Mod == common).Primary == false &&
                plan.Relationships.Count(link => link.Kind == TransferRelationshipKind.EnabledDlc) == 2,
                "one library can be selected while shared dependencies and enabled DLCs are included from other libraries");

            bulk.Settings = true;
            bulk.Engines = true;
            await bulk.PreviewTask;
            Check(bulk.Plan!.Items.Any(item => item.Mod == engine && !item.Primary) &&
                bulk.Plan.Items.Count(item => item.IncludeSettings) == 2,
                "bulk settings apply to both selected versions and resolve their configured engine builds");

            catalog.SelectedLibrary = catalog.Libraries[2];
            catalog.Search = "bulk-common";
            Check(catalog.Rows.OfType<ExportVersion>().Single().Mod == common && catalog.SelectedCount == 2,
                "searching another library preserves earlier selections");
            catalog.SelectShownCommand.Execute(null);
            await bulk.PreviewTask;
            plan = bulk.Plan!;
            var commonIndex = plan.Items.ToList().FindIndex(item => item.Mod == common);
            Check(plan.Items.Count == 5 && plan.Items[commonIndex] is { Primary: true, IncludeSettings: true } &&
                plan.Relationships.Count(link => link.Item == commonIndex && link.Kind == TransferRelationshipKind.Dependency) == 2,
                "selecting a shared dependency explicitly promotes one copy and retains both owners");

            catalog.Search = "";
            catalog.SelectedLibrary = catalog.Libraries[0];
            foreach (var width in new[] { 320, 760 })
            {
                var dialog = new LibraryExportView { DataContext = bulk };
                var host = new Window { Width = width, Height = 580, Content = dialog };
                host.Show();
                Pump();
                var tabs = dialog.GetVisualDescendants().OfType<TabControl>().Single();
                Check(tabs.GetVisualDescendants().OfType<LibraryExportCatalogView>().Any(view => view.Bounds.Width > 0 && view.Bounds.Width <= width),
                    $"bulk export catalog fits at {width}px");
                tabs.SelectedIndex = 1;
                Pump();
                var options = tabs.GetVisualDescendants().OfType<CheckBox>().Select(check => (check.Content as TextBlock)?.Text).ToArray();
                Check(options.Contains("Include enabled DLCs") && options.Contains("Include required engine builds") &&
                    options.Contains("Include installed mod dependencies"),
                    $"bulk options are reachable at {width}px");
                if (width == 320)
                {
                    var compression = tabs.GetVisualDescendants().OfType<ComboBox>().Single();
                    var threads = tabs.GetVisualDescendants().OfType<NumericUpDown>().Single();
                    Check(Equals(compression.SelectedValue, LibraryArchiveCompression.Lz4) && !threads.IsEffectivelyVisible,
                        "the archive dialog selects LZ4 by default and hides XZ threads");
                    compression.SelectedIndex = 2;
                    Pump();
                    Check(threads.IsEffectivelyVisible && threads.Value == defaultThreads && threads.Maximum == LibraryTransferArchive.MaxXzThreads,
                        "the XZ thread control shows the configured default and supported range");
                    threads.Value = LibraryTransferArchive.MaxXzThreads;
                    compression.SelectedIndex = 1;
                    Pump();
                    Check(bulk.Compression == LibraryArchiveCompression.None && bulk.XzThreads == LibraryTransferArchive.MaxXzThreads &&
                        !threads.IsEffectivelyVisible,
                        "editing the XZ thread control affects the export and the control is hidden for plain TAR");
                }
                host.Close();
            }

            var archive = Path.Combine(output, "bulk-fixture.kne");
            bulk.Compression = LibraryArchiveCompression.None;
            await using (var stream = File.Create(archive))
                await LibraryTransferArchive.WriteAsync(stream, plan, bulk.Compression, _ => { }, CancellationToken.None);
            var source = await Open(archive);
            var import = new LibraryImportViewModel([library, secondary], library);
            import.Load([source], [], null);
            var promoted = import.Groups.Single().Items.Single(item => item.Index == commonIndex);
            promoted.Selected = false;
            Check(source.Manifest.Items[commonIndex].ArchivePath(commonIndex).StartsWith("export/mods/", StringComparison.Ordinal) &&
                promoted.Description.StartsWith("Mod ·", StringComparison.Ordinal) &&
                promoted.RelatedTo.Contains(first.ToString()) && promoted.RelatedTo.Contains(second.ToString()) &&
                import.Groups.Single().Items.Count(item => item.Selected) == 4,
                "the exported manifest keeps the promoted item and shows both owners during selective import");

            catalog.SelectShownCommand.Execute(null);
            var pending = bulk.PreviewTask;
            catalog.ClearSelectionCommand.Execute(null);
            await pending;
            Check(catalog.SelectedCount == 0 && bulk.Plan == null && !bulk.CanExport,
                "clearing selection during a bulk preview discards its obsolete plan");
        }

        async Task CheckRetailTransfers(string environment)
        {
            var retail = CreateBulkSource(library, "FS2", "1.20.0", ModType.tc);
            retail.parent = "FS2";
            var pack = Path.Combine(retail.fullPath, "root_fs2.vpc");
            File.WriteAllBytes(pack, []);
            var child = CreateBulkSource(library, "retail-dependent", "1.0.0", ModType.mod);
            child.parent = "FS2";
            var copy = CreateBulkSource(library, "retail-files-copy", "1.0.0", ModType.tc);
            File.WriteAllBytes(Path.Combine(copy.fullPath, "sparky_fs2.vp"), []);
            var independent = CreateBulkSource(library, "retail-independent", "1.0.0", ModType.tc);
            var engine = CreateBulkSource(library, "retail-test-engine", "1.0.0", ModType.engine);
            engine.packages = [new() { name = "core", environment = environment,
                executables = [new() { file = "fixture.txt", properties = FsoBuild.FillProperties(environment) }] }];
            child.packages = [Pkg("core", "required", Dep(retail.id), Dep(independent.id))];
            retail.packages = [Pkg("core", "required", Dep(engine.id))];
            var inventory = new LibraryExportInventory([retail, child, independent], [new(engine)], []);

            var plan = LibraryExportPlan.Create([child], dependencies: true, engines: false, dlcs: false, settings: false, inventory);
            Check(plan.Items.Select(item => item.Mod).SequenceEqual([child, independent]) && !inventory.Versions.Contains(retail),
                "the mod dependency switch adds mods while the catalog and plan omit FreeSpace 2 Retail");
            plan = LibraryExportPlan.Create([child], dependencies: false, engines: true, dlcs: false, settings: false, inventory);
            Check(plan.Items.Select(item => item.Mod).SequenceEqual([child, engine]) &&
                plan.Relationships.SequenceEqual([new(0, 1, TransferRelationshipKind.Dependency)]),
                "engine-only export traces through the retail requirement and links the build to the exported mod");

            foreach (var blocked in new[] { retail, copy })
            {
                using var outputStream = new MemoryStream();
                try
                {
                    await LibraryTransferArchive.WriteAsync(outputStream, new([new(blocked, true, false)], [], []),
                        LibraryArchiveCompression.Lz4, _ => { }, CancellationToken.None);
                    throw new Exception("Retail content should be rejected before writing an archive.");
                }
                catch (InvalidDataException ex)
                {
                    Check(ex.Message == LibraryTransferPolicy.RetailContentBlocked && outputStream.Length == 0,
                        "the exporter blocks retail identities and base packs before emitting a transfer");
                }
            }

            var archive = Path.Combine(output, "retail-dependent.kne");
            await using (var stream = File.Create(archive))
                await LibraryTransferArchive.WriteAsync(stream, new([new(child, true, false)], [], []),
                    LibraryArchiveCompression.None, _ => { }, CancellationToken.None);
            var source = await Open(archive);
            var view = new LibraryImportViewModel([secondary], secondary);
            view.Load([source], [], null);
            var row = view.Groups.Single().Items.Single();
            Check(!row.Available && !view.CanImport && row.Status.Contains("Install FreeSpace 2 Retail"),
                "the preview disables parent-FS2 items while retail is unavailable");
            string? error = null;
            var installed = false;
            await Import();
            Check(!installed && error?.Contains("Install FreeSpace 2 Retail") == true,
                "the import task enforces the retail prerequisite even when invoked directly");

            Knossos.NET.Knossos.AddMod(retail);
            try
            {
                view.Load([source], [], null);
                await Import();
                Check(installed && view.CanImport, "a locally installed retail root enables the dependent import");
                Check(LibraryTransferPolicy.GetImportBlock(source.Manifest.Items[0] with { Id = "FS2", Type = ModType.tc }, retailInstalled: true) ==
                    LibraryTransferPolicy.RetailContentBlocked, "an existing retail install does not allow the retail release into import");
                File.Delete(pack);
                Check(!LibraryTransferPolicy.HasInstalledRetail(), "a stale retail registration does not satisfy the prerequisite");
            }
            finally
            {
                typeof(Knossos.NET.Knossos).GetMethod("UnregisterMod", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [retail]);
            }

            Task Import() => LibraryArchiveImport.ImportAsync(source, [new(0, secondary, false)], null,
                (_, _) => { installed = true; return Task.CompletedTask; }, (_, _) => Task.CompletedTask, _ => { },
                (_, failed) => error = failed.Message, CancellationToken.None);
        }

        async Task CheckRemoteImports()
        {
            var origin = new LibraryImportSourceView();
            var host = new Window { Width = 320, Height = 480, Content = origin };
            host.Show();
            Pump();
            var choices = origin.GetVisualDescendants().OfType<Button>().Where(button => button.Content is Grid)
                .ToDictionary(button => Avalonia.Automation.AutomationProperties.GetName(button)!);
            Check(choices.Count == 3 && choices["Import from file"].IsEnabled && choices["Import from remote file"].IsEnabled &&
                choices["Knossos Network"].IsEnabled, "the compact source chooser exposes the file, URL, and network options");
            host.Close();

            foreach (var compression in Enum.GetValues<LibraryArchiveCompression>())
            {
                var mod = CreateBulkSource(library, "remote-" + compression.ToString().ToLowerInvariant(), "1.0.0", ModType.tc);
                var name = mod.id + LibraryTransferArchive.GetExtension(compression);
                var path = Path.Combine(output, name);
                await using (var stream = File.Create(path))
                    await LibraryTransferArchive.WriteAsync(stream, new([new(mod, true, false)], [], []), compression, _ => { }, CancellationToken.None);
                var bytes = await File.ReadAllBytesAsync(path);
                var local = await Open(path);
                var previewBytes = compression == LibraryArchiveCompression.None ? 512 + (local.Metadata.Length + 511) / 512 * 512 : bytes.Length;
                var checkCancellation = compression == LibraryArchiveCompression.Xz;

                using var server = new TcpListener(IPAddress.Loopback, 0);
                server.Start();
                var url = new Uri($"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/download?fixture=1");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                var previewRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var serve = ServeAsync();
                try
                {
                    var source = await LibraryImportSource.ReadRemoteAsync(url, timeout.Token);
                    Check(source.Name == name && source.Manifest.Items.Single().Id == mod.id,
                        $"remote {name} opens its manifest through a download URL without a file extension");
                    previewRead.TrySetResult();
                    Mod? installed = null;
                    await LibraryArchiveImport.ImportAsync(source, [new(0, secondary, false)], null,
                        (_, item) => { installed = item; return Task.CompletedTask; }, (_, _) => Task.CompletedTask, _ => { },
                        (_, failed) => throw failed, timeout.Token);
                    Check(installed != null && File.Exists(Path.Combine(installed.fullPath, "fixture.txt")),
                        $"remote {name} reopens its stream and installs the selected item");

                    if (checkCancellation)
                    {
                        await using var input = await source.Open(timeout.Token);
                        var signature = new byte[6];
                        await input.Stream.ReadExactlyAsync(signature, timeout.Token);
                        using var readCancellation = new CancellationTokenSource();
                        var pendingRead = input.Stream.ReadAsync(new byte[1], readCancellation.Token).AsTask();
                        readCancellation.Cancel();
                        try
                        {
                            await pendingRead.WaitAsync(timeout.Token);
                            throw new Exception("The stalled remote read should be cancelled.");
                        }
                        catch (OperationCanceledException) when (readCancellation.IsCancellationRequested && !timeout.IsCancellationRequested)
                        {
                            Check(pendingRead.IsCanceled, "cancelling a remote XZ read interrupts the HTTP stream without cancelling the import");
                        }
                    }
                }
                finally
                {
                    previewRead.TrySetResult();
                    timeout.Cancel();
                    try { await serve; }
                    catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
                }

                async Task ServeAsync()
                {
                    for (var request = 0; request < (checkCancellation ? 3 : 2); request++)
                    {
                        using var client = await server.AcceptTcpClientAsync(timeout.Token);
                        await using var stream = client.GetStream();
                        using var reader = new StreamReader(stream, leaveOpen: true);
                        while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
                        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {bytes.Length}\r\nContent-Disposition: attachment; filename=\"{name}\"\r\nConnection: close\r\n\r\n"), timeout.Token);
                        var count = request switch { 0 => previewBytes, 1 => bytes.Length, _ => 6 };
                        await stream.WriteAsync(bytes.AsMemory(0, count), timeout.Token);
                        if (request == 0) await previewRead.Task.WaitAsync(timeout.Token);
                        if (request == 2) await Task.Delay(Timeout.InfiniteTimeSpan, timeout.Token);
                    }
                }

                if (compression == LibraryArchiveCompression.Lz4)
                {
                    bytes[^1] ^= 1;
                    var damaged = await LibraryImportSource.ReadAsync(name,
                        () => Task.FromResult<Stream>(new FragmentedLz4Input(bytes)), CancellationToken.None);
                    Exception? error = null;
                    await LibraryArchiveImport.ImportAsync(damaged, [new(0, library, false)], null,
                        (_, _) => throw new Exception("A damaged LZ4 frame must not register a mod."), (_, _) => Task.CompletedTask,
                        _ => { }, (_, ex) => error = ex, CancellationToken.None);
                    Check(error?.Message.Contains("checksum", StringComparison.OrdinalIgnoreCase) == true &&
                        !Directory.Exists(Path.Combine(library, mod.id, mod.id + "-" + mod.version)),
                        "the LZ4 footer checksum is verified before installing the final release");
                }
            }
        }

        Mod CreateBulkSource(string root, string id, string version, ModType type, bool developer = false)
        {
            var mod = Make(id, version);
            mod.type = type;
            mod.devMode = developer;
            mod.installed = true;
            mod.fullPath = Directory.CreateDirectory(Path.Combine(root, "bulk-source", id + "-" + version)).FullName + Path.DirectorySeparatorChar;
            File.WriteAllText(Path.Combine(mod.fullPath, "fixture.txt"), "bulk export fixture");
            return mod;
        }

        Mod CreateSource(string id, string version)
        {
            var mod = Make(id, version);
            mod.installed = true;
            mod.fullPath = Directory.CreateDirectory(Path.Combine(sourceFolder, id + "-" + version)).FullName;
            File.WriteAllText(Path.Combine(mod.fullPath, "fixture.txt"), "test contents");
            return mod;
        }

        static Task<LibraryImportSource> Open(string path) => LibraryImportSource.ReadAsync(Path.GetFileName(path),
            () => Task.FromResult<Stream>(File.OpenRead(path)), CancellationToken.None);
    }

    private sealed class FragmentedLz4Input(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 97)], cancellationToken);
    }
}
