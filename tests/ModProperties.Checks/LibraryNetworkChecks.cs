using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Knossos.NET.Classes.LibraryTransfer;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Settings;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.LibraryTransfer;
using Knossos.NET.Views.LibraryTransfer;
using System.Formats.Tar;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;

static partial class Program
{
    static void LibraryNetworkChecks(string output)
    {
        var previous = Knossos.NET.Knossos.globalSettings;
        var library = Directory.CreateDirectory(Path.Combine(output, "network-library")).FullName;
        Knossos.NET.Knossos.globalSettings = new GlobalSettings { basePath = library, libraryPaths = [library] };
        try { Pump(CheckNetworkAsync()); }
        finally { Knossos.NET.Knossos.globalSettings = previous; }

        async Task CheckNetworkAsync()
        {
            var oldSettings = JsonSerializer.Deserialize<GlobalSettings>("""{"allow_library_network":true}""");
            var optedIn = JsonSerializer.Deserialize<GlobalSettings>("""{"share_library_on_local_network":true}""");
            Check(!Knossos.NET.Knossos.globalSettings.allowLibraryNetwork && oldSettings?.allowLibraryNetwork == false &&
                optedIn?.allowLibraryNetwork == true, "hosting defaults to off and requires opt-in even after the preview default was saved");

            var first = Create("FotG_R");
            first.type = ModType.tc;
            first.title = "Fate of the Galaxy";
            var second = Create("fs2_org_demo");
            second.type = ModType.tc;
            second.title = "Freespace 2 Demo";
            var registered = Create("network-installed");
            var retail = Create("FS2");
            retail.parent = "FS2";
            var requiresRetail = Create("network-retail-child");
            requiresRetail.type = ModType.mod;
            requiresRetail.parent = "FS2";
            first.packages = [Pkg("core", "required", Dep(second.id))];
            var inventory = new LibraryExportInventory([first, second, registered, retail, requiresRetail], [], []);
            var tasks = new TaskViewModel();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            LibraryArchiveCompression queuedCompression = default;
            var visible = true;
            using var server = new LibraryNetworkServer("2345", true, _ => Task.FromResult(inventory),
                (plan, stream, peer, compression, begin, token) => LibraryNetworkHost.SendAsync(plan, stream, peer, compression, async writing =>
                {
                    if (plan.Items.Any(item => item.Mod == first))
                    {
                        firstStarted.TrySetResult();
                        await Task.Delay(Timeout.InfiniteTimeSpan, writing);
                    }
                    else
                    {
                        queuedCompression = compression;
                        secondStarted.TrySetResult();
                    }
                    await begin(writing);
                }, token), IPAddress.Loopback, port: 0, canAcceptRequests: () => Volatile.Read(ref visible));

            using (var discovery = new UdpClient(AddressFamily.InterNetwork))
            {
                await discovery.SendAsync(LibraryNetworkProtocol.Discovery, server.Endpoint, timeout.Token);
                var reply = await discovery.ReceiveAsync(timeout.Token);
                var host = JsonSerializer.Deserialize<LibraryNetworkAnnouncement>(reply.Buffer, LibraryTransferManifest.Json);
                Check(host is { RequiresPin: true, Name.Length: > 0 } && !System.Text.Encoding.UTF8.GetString(reply.Buffer).Contains("2345"),
                    "a discovery reply announces the host and whether it requires a PIN");
            }
            Check((await LibraryNetworkClient.DiscoverAsync(timeout.Token, server.Endpoint)).Count == 0,
                "discovery omits a responding host on the same device");
            try
            {
                _ = LibraryNetworkClient.ParseAddress("203.0.113.1");
                throw new Exception("A public address must be refused.");
            }
            catch (ArgumentException) { }
            Check(LibraryNetworkClient.ParseAddress(server.Endpoint.ToString()).Equals(server.Endpoint), "manual connection accepts a local IP and port");

            var client = new LibraryNetworkClient(server.Endpoint, "2345");
            var entries = await client.ReadCatalogAsync(timeout.Token);
            Check(entries.Length > 0 && !Knossos.NET.Knossos.globalSettings.allowLibraryNetwork,
                "a client can import from a host with its own sharing disabled");
            Check(entries.All(entry => entry.Key.Id != "FS2"), "the host excludes retail from its network catalog");
            using (var connection = new LibraryNetworkViewModel(null))
            {
                var view = new LibraryNetworkView { DataContext = connection };
                var host = new Window { Width = 320, Height = 240, Content = view };
                host.Show();
                Pump();
                try
                {
                    var buttons = view.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
                    var connect = buttons.Single(button => Equals(button.Content, "Connect"));
                    var cancel = buttons.Single(button => Equals(button.Content, "Cancel"));
                    var top = connect.TranslatePoint(default, view)!.Value.Y;
                    Check(connect.Parent == cancel.Parent && !connect.GetVisualAncestors().OfType<ScrollViewer>().Any() &&
                        top == cancel.TranslatePoint(default, view)!.Value.Y && top + connect.Bounds.Height <= view.Bounds.Height,
                        "Connect sits beside Cancel below the scrollable form at phone height");
                }
                finally { host.Close(); }
            }
            using (var blocked = new LibraryNetworkViewModel(null))
            {
                blocked.LoadCatalog(entries.Where(entry => entry.Key.Id == requiresRetail.id));
                Check(blocked.Catalog is { HasResults: false } && blocked.CatalogStatus?.Contains("FreeSpace 2 Retail") == true,
                    "a catalog with only blocked releases explains the Retail requirement");
            }
            Knossos.NET.Knossos.AddMod(registered);
            try
            {
                using var model = new LibraryNetworkViewModel(null);
                Check(model.UseLz4, "Knossos Network defaults to LZ4");
                model.LoadCatalog(entries);
                Check(model.Catalog?.Versions.Select(version => version.Mod.id).ToHashSet().SetEquals([first.id, second.id]) == true &&
                    model.CatalogStatus == null, "standalone releases are listed without a Retail warning when other releases are blocked");
                foreach (var (width, height) in new[] { (320, 290), (830, 315), (760, 580) })
                {
                    var view = new LibraryNetworkView { DataContext = model };
                    var host = new Window { Width = width, Height = height, Content = view };
                    host.Show();
                    Pump();
                    try
                    {
                        var catalog = view.GetVisualDescendants().OfType<LibraryExportCatalogView>().Single();
                        var list = catalog.FindControl<ListBox>("CatalogList")!;
                        var viewport = list.GetVisualDescendants().OfType<ScrollViewer>().Single();
                        var fate = model.Catalog!.Versions.Single(version => version.Mod.id == first.id);
                        var demo = model.Catalog.Versions.Single(version => version.Mod.id == second.id);
                        Check(IsFullyVisible(fate), $"Fate of the Galaxy is visible without scrolling at {width}x{height} (list viewport {viewport.Viewport})");
                        list.ScrollIntoView(demo);
                        Pump();
                        Check(IsFullyVisible(demo), $"FreeSpace 2 Demo can be selected at {width}x{height}");

                        if (width == 320)
                        {
                            var filters = catalog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Filters"));
                            var flyout = (Flyout)filters.Flyout!;
                            flyout.ShowAt(filters);
                            Pump();
                            var actions = ((StackPanel)flyout.Content!).Children.OfType<Button>().ToArray();
                            var select = actions.Single(button => Equals(button.Content, "Select shown"));
                            select.Command!.Execute(null);
                            Check(model.Catalog.SelectedCount == 2, "the compact filter menu can select all shown releases");
                            var clear = actions.Single(button => Equals(button.Content, "Clear selection"));
                            clear.Command!.Execute(null);
                            Check(model.Catalog.SelectedCount == 0, "the compact filter menu can clear the selection");
                            flyout.Hide();
                        }

                        bool IsFullyVisible(ExportVersion version) => list.GetVisualDescendants().OfType<CheckBox>().Any(row =>
                            ReferenceEquals(row.DataContext, version) && row.TranslatePoint(default, viewport) is { Y: var top } &&
                            top >= 0 && row.Bounds.Height >= 44 && top + row.Bounds.Height <= viewport.Viewport.Height);
                    }
                    finally { host.Close(); }
                }
            }
            finally
            {
                typeof(Knossos.NET.Knossos).GetMethod("UnregisterMod", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [registered]);
            }

            var transfer = client.CreateTransfer([LibraryNetworkKey.From(first)], dependencies: true, engines: false, dlcs: false, settings: false, useLz4: true);
            var preview = await transfer.PreviewAsync(timeout.Token);
            Check(preview.Manifest.Items.Select(item => item.Id).SequenceEqual([first.id, second.id]) &&
                preview.Manifest.Relationships.Single() == new TransferRelationship(0, 1, TransferRelationshipKind.Dependency) &&
                tasks.TaskList.Count == 0, "network preview resolves dependencies without starting a host transfer");

            using var firstCancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var firstImport = ImportAsync(transfer, preview, 0, firstCancellation.Token);
            await firstStarted.Task.WaitAsync(timeout.Token);
            var secondImport = ImportAsync(transfer, preview, 1, timeout.Token);
            while (!tasks.TaskList.Any(task => task.IsQueued)) await Task.Delay(10, timeout.Token);
            Check(!secondStarted.Task.IsCompleted, "a second confirmed client waits in the host's task queue");

            Volatile.Write(ref visible, false);
            using (var discovery = new UdpClient(AddressFamily.InterNetwork))
            using (var probeTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
            {
                probeTimeout.CancelAfter(TimeSpan.FromMilliseconds(300));
                await discovery.SendAsync(LibraryNetworkProtocol.Discovery, server.Endpoint, timeout.Token);
                try
                {
                    await discovery.ReceiveAsync(probeTimeout.Token);
                    throw new Exception("A background Android host must not advertise.");
                }
                catch (OperationCanceledException) when (!timeout.IsCancellationRequested) { }
            }
            try
            {
                await client.ReadCatalogAsync(timeout.Token);
                throw new Exception("A background Android host must refuse a new request.");
            }
            catch (IOException ex)
            {
                Check(ex.Message == LibraryNetworkServer.HostPausedMessage && tasks.HasBackgroundWork,
                    "a background Android host stops advertising and refuses new requests while transfers stay active");
            }

            firstCancellation.Cancel();
            try { await firstImport; throw new Exception("The first import should be cancelled."); }
            catch (OperationCanceledException) when (firstCancellation.IsCancellationRequested) { }
            var installed = await secondImport;
            Check(queuedCompression == LibraryArchiveCompression.Lz4 && installed?.id == second.id &&
                File.Exists(Path.Combine(installed.fullPath, "payload.txt")) &&
                !Directory.Exists(Path.Combine(library, first.id, first.id + "-" + first.version)),
                "cancelling a client releases the host slot and the queued client can finish its LZ4 transfer in the background");

            Volatile.Write(ref visible, true);
            Check((await client.ReadCatalogAsync(timeout.Token)).Length > 0, "the host accepts requests again when the launcher becomes visible");

            var plainRequest = transfer.Request with { Action = LibraryNetworkAction.Export, Included = [1], Lz4 = false };
            await using (var input = await client.OpenArchiveAsync(plainRequest, timeout.Token))
            await using (var tar = new TarReader(input.Stream, leaveOpen: true))
            {
                var (manifest, _) = await LibraryTransferArchive.ReadManifestAsync(tar, timeout.Token);
                Check(input.Compression == LibraryArchiveCompression.None && manifest.Items.Single().Id == second.id,
                    "disabling LZ4 streams a plain TAR from a new host");
            }

            using (var legacy = new TcpListener(IPAddress.Loopback, 0))
            {
                legacy.Start();
                var legacyServer = ServeLegacyHostAsync(legacy, second, timeout.Token);
                var legacyClient = new LibraryNetworkClient((IPEndPoint)legacy.LocalEndpoint, null);
                await using var input = await legacyClient.OpenArchiveAsync(plainRequest with { Lz4 = true }, timeout.Token);
                await using var tar = new TarReader(input.Stream, leaveOpen: true);
                var (manifest, _) = await LibraryTransferArchive.ReadManifestAsync(tar, timeout.Token);
                await legacyServer;
                Check(input.Compression == LibraryArchiveCompression.None && manifest.Items.Single().Id == second.id,
                    "a client asking for LZ4 accepts plain TAR from a legacy host");
            }

            try
            {
                await new LibraryNetworkClient(server.Endpoint, null).ReadCatalogAsync(timeout.Token);
                throw new Exception("A PIN-protected catalog must require a PIN.");
            }
            catch (IOException ex) { Check(ex.Message.Contains("PIN"), "a PIN-protected host denies access without a PIN"); }
            server.RequiresPin = false;
            Check((await new LibraryNetworkClient(server.Endpoint, null).ReadCatalogAsync(timeout.Token)).Length > 0,
                "host settings can turn off the PIN requirement");
        }

        async Task ServeLegacyHostAsync(TcpListener listener, Mod mod, CancellationToken token)
        {
            using var peer = await listener.AcceptTcpClientAsync(token);
            await using var stream = peer.GetStream();
            _ = await LibraryNetworkProtocol.ReadAsync<JsonElement>(stream, LibraryNetworkProtocol.MaxRequest, token);
            await LibraryNetworkProtocol.WriteAsync(stream, new { }, LibraryNetworkProtocol.MaxReply, token);
            await LibraryTransferArchive.WriteAsync(stream, new([new(mod, true, false)], [], []),
                LibraryArchiveCompression.None, _ => { }, token);
        }

        Mod Create(string id)
        {
            var mod = Make(id, "1.0.0");
            mod.installed = true;
            mod.fullPath = Directory.CreateDirectory(Path.Combine(output, "network-source", id)).FullName;
            File.WriteAllText(Path.Combine(mod.fullPath, "payload.txt"), id);
            return mod;
        }

        async Task<Mod?> ImportAsync(LibraryNetworkTransfer transfer, LibraryImportSource preview, int index, CancellationToken token)
        {
            var (source, selections) = transfer.Select(preview, [new(index, library, false)]);
            Mod? installed = null;
            await LibraryArchiveImport.ImportAsync(source, selections, null,
                (_, mod) => { installed = mod; return Task.CompletedTask; }, (_, _) => Task.CompletedTask,
                _ => { }, (_, ex) => throw ex, token);
            return installed;
        }
    }
}
