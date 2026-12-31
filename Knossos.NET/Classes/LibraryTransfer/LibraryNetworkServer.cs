using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.LibraryTransfer;

internal sealed class LibraryNetworkServer : IDisposable
{
    internal const string HostPausedMessage = "Open Knossos.NET on the Android host and try again.";

    internal delegate Task<bool> SendArchive(LibraryExportPlan plan, Stream stream, IPAddress peer, LibraryArchiveCompression compression,
        Func<CancellationToken, Task> beginWrite, CancellationToken token);

    private readonly TcpListener listener;
    private readonly UdpClient? discovery;
    private readonly CancellationTokenSource lifetime = new();
    private readonly CancellationToken stopping;
    private readonly SemaphoreSlim connections = new(16);
    private readonly Dictionary<IPAddress, DateTimeOffset> nextPinAttempt = new();
    private readonly Func<CancellationToken, Task<LibraryExportInventory>> snapshot;
    private readonly SendArchive send;
    private readonly Func<bool> canAcceptRequests;
    private readonly string pin;
    private volatile bool requiresPin;

    internal bool RequiresPin { get => requiresPin; set => requiresPin = value; }
    internal IPEndPoint Endpoint => (IPEndPoint)listener.LocalEndpoint;

    internal LibraryNetworkServer(string pin, bool requiresPin, Func<CancellationToken, Task<LibraryExportInventory>> snapshot,
        SendArchive send, IPAddress? bind = null, int port = LibraryNetworkProtocol.Port, bool advertise = true,
        Func<bool>? canAcceptRequests = null)
    {
        this.pin = pin;
        this.requiresPin = requiresPin;
        this.snapshot = snapshot;
        this.send = send;
        this.canAcceptRequests = canAcceptRequests ?? (static () => true);
        stopping = lifetime.Token;
        var address = bind ?? (Socket.OSSupportsIPv6 ? IPAddress.IPv6Any : IPAddress.Any);
        listener = new TcpListener(address, port);
        try
        {
            if (address.Equals(IPAddress.IPv6Any)) listener.Server.DualMode = true;
            listener.Start(16);
        }
        catch
        {
            listener.Stop();
            lifetime.Dispose();
            throw;
        }

        if (advertise)
        {
            try { discovery = new UdpClient(new IPEndPoint(IPAddress.Any, Endpoint.Port)); }
            catch (SocketException ex) { Log.Add(Log.LogSeverity.Warning, nameof(LibraryNetworkServer), ex); }
            if (discovery != null) _ = AdvertiseAsync(discovery);
        }
        _ = AcceptAsync();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stopping).ConfigureAwait(false);
                if (client.Client.RemoteEndPoint is IPEndPoint peer && LibraryNetworkProtocol.IsLocal(peer.Address) && connections.Wait(0))
                    _ = HandleAsync(client, peer.Address.IsIPv4MappedToIPv6 ? peer.Address.MapToIPv4() : peer.Address);
                else client.Dispose();
            }
        }
        catch (Exception ex)
        {
            if (!stopping.IsCancellationRequested) Log.Add(Log.LogSeverity.Error, nameof(LibraryNetworkServer), ex);
        }
    }

    private async Task AdvertiseAsync(UdpClient socket)
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                var probe = await socket.ReceiveAsync(stopping).ConfigureAwait(false);
                if (!canAcceptRequests() || !probe.Buffer.AsSpan().SequenceEqual(LibraryNetworkProtocol.Discovery) ||
                    !LibraryNetworkProtocol.IsLocal(probe.RemoteEndPoint.Address)) continue;
                var reply = JsonSerializer.SerializeToUtf8Bytes(new LibraryNetworkAnnouncement(Environment.MachineName, RequiresPin), LibraryTransferManifest.Json);
                await socket.SendAsync(reply, probe.RemoteEndPoint, stopping).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            if (!stopping.IsCancellationRequested) Log.Add(Log.LogSeverity.Warning, nameof(AdvertiseAsync), ex);
        }
    }

    private bool AcceptsPin(IPAddress address, string? provided)
    {
        if (!RequiresPin) return true;
        lock (nextPinAttempt)
        {
            var now = DateTimeOffset.UtcNow;
            if (nextPinAttempt.GetValueOrDefault(address) > now) return false;
            if (provided == pin) return true;
            foreach (var expired in nextPinAttempt.Where(attempt => attempt.Value <= now).Select(attempt => attempt.Key).ToArray())
                nextPinAttempt.Remove(expired);
            nextPinAttempt[address] = now.AddSeconds(2);
            return false;
        }
    }

    private async Task HandleAsync(TcpClient client, IPAddress peer)
    {
        using (client)
        using (var connection = CancellationTokenSource.CreateLinkedTokenSource(stopping))
        {
            NetworkStream stream;
            try { stream = client.GetStream(); }
            catch (Exception ex) when (ex is InvalidOperationException or SocketException)
            {
                connections.Release();
                return;
            }
            var token = connection.Token;
            Task? disconnect = null;
            var started = false;
            try
            {
                LibraryNetworkRequest request;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(12));
                    request = await LibraryNetworkProtocol.ReadAsync<LibraryNetworkRequest>(stream, LibraryNetworkProtocol.MaxRequest, timeout.Token);
                }
                if (request.Version != LibraryNetworkProtocol.Version)
                {
                    await ReplyAsync(new("This client and host use different Knossos Network protocol versions."));
                    return;
                }
                if (!canAcceptRequests())
                {
                    await ReplyAsync(new(HostPausedMessage));
                    return;
                }
                if (!AcceptsPin(peer, request.Pin))
                {
                    await ReplyAsync(new("Check the four-digit PIN in the host's settings and retry."));
                    return;
                }

                disconnect = WatchPeerAsync(stream, connection);
                var inventory = await snapshot(token);
                if (request.Action == LibraryNetworkAction.Catalog)
                {
                    await ReplyAsync(new(Catalog: Catalog(inventory)));
                    return;
                }

                var plan = CreatePlan(inventory, request, token);
                if (request.Action == LibraryNetworkAction.Preview)
                {
                    var manifest = await LibraryTransferArchive.DescribeAsync(plan, token);
                    _ = LibraryTransferArchive.SerializeManifest(manifest);
                    await ReplyAsync(new(Manifest: manifest));
                }
                else if (request.Action == LibraryNetworkAction.Export)
                {
                    var compression = request.Lz4 ? LibraryArchiveCompression.Lz4 : LibraryArchiveCompression.None;
                    var success = await send(plan, stream, peer, compression, async writingToken =>
                    {
                        await LibraryNetworkProtocol.WriteAsync(stream, new LibraryNetworkReply(Lz4: request.Lz4), LibraryNetworkProtocol.MaxReply, writingToken);
                        started = true;
                    }, token);
                    if (!success && !started && !token.IsCancellationRequested)
                        await ReplyAsync(new("The host could not start the export. See the host's Tasks view."));
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Log.Add(Log.LogSeverity.Warning, nameof(LibraryNetworkServer), ex);
                if (!started)
                {
                    try { await ReplyAsync(new(ex is InvalidDataException ? ex.Message : "The host could not prepare this transfer.")); }
                    catch (Exception error) when (error is IOException or SocketException or OperationCanceledException) { }
                }
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            finally
            {
                connection.Cancel();
                try { if (disconnect != null) await disconnect; }
                finally { connections.Release(); }
            }

            Task ReplyAsync(LibraryNetworkReply reply) => LibraryNetworkProtocol.WriteAsync(stream, reply, LibraryNetworkProtocol.MaxReply, token);
        }
    }

    private static async Task WatchPeerAsync(Stream stream, CancellationTokenSource connection)
    {
        try { await stream.ReadAsync(new byte[1], connection.Token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { }
        finally { if (!connection.IsCancellationRequested) connection.Cancel(); }
    }

    private static LibraryNetworkEntry[] Catalog(LibraryExportInventory inventory)
    {
        var roots = Knossos.GetLibraryPaths();
        var labels = roots.Select((path, index) => (path, label: "Library " + (index + 1)))
            .ToDictionary(root => root.path, root => root.label, Knossos.LibraryPathComparer);
        return inventory.Versions.Select(mod => new LibraryNetworkEntry(LibraryNetworkKey.From(mod), mod.title, mod.parent, mod.devMode,
            Knossos.GetLibraryForPath(mod.fullPath) is { } path ? labels.GetValueOrDefault(path) : null,
            mod.type == ModType.dlc ? DeveloperDlc.GetCore(mod)?.dependencies : null)).ToArray();
    }

    private static LibraryExportPlan CreatePlan(LibraryExportInventory inventory, LibraryNetworkRequest request, CancellationToken token)
    {
        if (request.Items is not { Length: > 0 }) throw new InvalidDataException("Select releases from the host's library.");
        var available = inventory.Versions.ToDictionary(LibraryNetworkKey.From);
        var requested = request.Items.Distinct().Select(key => key != null && available.TryGetValue(key, out var mod) ? mod :
            throw new InvalidDataException("A requested release is no longer available on the host.")).ToArray();
        var plan = LibraryExportPlan.Create(requested, request.Dependencies, request.Engines, request.Dlcs, request.Settings, inventory, token);
        if (request.Action != LibraryNetworkAction.Export || request.Included == null) return plan;
        var indexes = request.Included.Distinct().Order().ToArray();
        if (indexes.Length == 0 || indexes[0] < 0 || indexes[^1] >= plan.Items.Count)
            throw new InvalidDataException("The host's export changed. Refresh the preview and try again.");
        return new(indexes.Select(index => plan.Items[index]).ToArray(), TransferRelationship.Keep(plan.Relationships, indexes), plan.Warnings);
    }

    public void Dispose()
    {
        if (stopping.IsCancellationRequested) return;
        lifetime.Cancel();
        discovery?.Dispose();
        listener.Stop();
        lifetime.Dispose();
    }
}
