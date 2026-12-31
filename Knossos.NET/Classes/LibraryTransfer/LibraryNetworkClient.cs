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

internal sealed record LibraryNetworkPeer(IPEndPoint Endpoint, LibraryNetworkAnnouncement Announcement)
{
    public string Name => Announcement.Name + " · " + Endpoint.Address;
}

internal sealed class LibraryNetworkClient(IPEndPoint endpoint, string? pin)
{
    internal const string ArchiveName = "Knossos Network";

    internal static IPEndPoint ParseAddress(string? text)
    {
        var address = text?.Trim() ?? "";
        var endpoint = IPAddress.TryParse(address, out var ip) ? new IPEndPoint(ip, LibraryNetworkProtocol.Port) :
            IPEndPoint.TryParse(address, out var parsed) ? parsed : null;
        if (endpoint == null || endpoint.Port == 0 || !LibraryNetworkProtocol.IsLocal(endpoint.Address))
            throw new ArgumentException("Enter a private or local IP address, with an optional port.");
        return endpoint;
    }

    internal static async Task<IReadOnlyList<LibraryNetworkPeer>> DiscoverAsync(CancellationToken token, IPEndPoint? probeEndpoint = null)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        var peers = new Dictionary<IPEndPoint, LibraryNetworkPeer>();
        var ownAddresses = LibraryNetworkHost.GetLocalAddresses().ToHashSet();
        await udp.SendAsync(LibraryNetworkProtocol.Discovery, probeEndpoint ?? new IPEndPoint(IPAddress.Broadcast, LibraryNetworkProtocol.Port), token);
        try
        {
            while (true)
            {
                var reply = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                var address = reply.RemoteEndPoint.Address;
                if (reply.Buffer.Length > 512 || !LibraryNetworkProtocol.IsLocal(address) ||
                    IPAddress.IsLoopback(address) || ownAddresses.Contains(address)) continue;
                try
                {
                    var announcement = JsonSerializer.Deserialize<LibraryNetworkAnnouncement>(reply.Buffer, LibraryTransferManifest.Json);
                    if (announcement is { Name.Length: > 0 }) peers[reply.RemoteEndPoint] = new(reply.RemoteEndPoint, announcement);
                }
                catch (JsonException) { }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        return peers.Values.OrderBy(peer => peer.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    internal async Task<LibraryNetworkEntry[]> ReadCatalogAsync(CancellationToken token)
    {
        using var connection = await ConnectAsync(new(LibraryNetworkProtocol.Version, LibraryNetworkAction.Catalog, pin), token);
        var reply = await ReadReplyAsync(connection.GetStream(), token);
        return reply.Catalog ?? throw new InvalidDataException("The host did not send an inventory.");
    }

    internal LibraryNetworkTransfer CreateTransfer(LibraryNetworkKey[] releases, bool dependencies, bool engines, bool dlcs, bool settings, bool useLz4) =>
        new(this, new(LibraryNetworkProtocol.Version, LibraryNetworkAction.Preview, pin, releases, dependencies, engines, dlcs, settings, Lz4: useLz4));

    internal async Task<LibraryTransferManifest> ReadManifestAsync(LibraryNetworkRequest request, CancellationToken token)
    {
        using var connection = await ConnectAsync(request, token);
        var reply = await ReadReplyAsync(connection.GetStream(), token);
        return reply.Manifest ?? throw new InvalidDataException("The host did not send an archive manifest.");
    }

    internal async Task<LibraryImportInput> OpenArchiveAsync(LibraryNetworkRequest request, CancellationToken token)
    {
        var connection = await ConnectAsync(request, token);
        try
        {
            var stream = connection.GetStream();
            var reply = await ReadReplyAsync(stream, token);
            if (reply.Lz4 && !request.Lz4) throw new InvalidDataException("The host used LZ4 without being asked.");
            return new LibraryImportInput(ArchiveName, stream, reply.Lz4 ? LibraryArchiveCompression.Lz4 : LibraryArchiveCompression.None,
                Client: connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private async Task<TcpClient> ConnectAsync(LibraryNetworkRequest request, CancellationToken token)
    {
        if (!LibraryNetworkProtocol.IsLocal(endpoint.Address)) throw new IOException("Knossos Network requires a local IP address.");
        var connection = new TcpClient(endpoint.AddressFamily);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            await connection.ConnectAsync(endpoint.Address, endpoint.Port, timeout.Token).ConfigureAwait(false);
            await LibraryNetworkProtocol.WriteAsync(connection.GetStream(), request, LibraryNetworkProtocol.MaxRequest, timeout.Token);
            return connection;
        }
        catch (Exception ex)
        {
            connection.Dispose();
            token.ThrowIfCancellationRequested();
            throw new IOException($"Could not connect to Knossos at {endpoint}.", ex);
        }
    }

    private static async Task<LibraryNetworkReply> ReadReplyAsync(Stream stream, CancellationToken token)
    {
        var reply = await LibraryNetworkProtocol.ReadAsync<LibraryNetworkReply>(stream, LibraryNetworkProtocol.MaxReply, token);
        if (reply.Error != null) throw new IOException(reply.Error);
        return reply;
    }
}

internal sealed record LibraryNetworkTransfer(LibraryNetworkClient Client, LibraryNetworkRequest Request)
{
    internal async Task<LibraryImportSource> PreviewAsync(CancellationToken token)
    {
        var manifest = await Client.ReadManifestAsync(Request, token);
        return BuildSource(manifest, Request with { Action = LibraryNetworkAction.Export });
    }

    internal (LibraryImportSource Source, LibraryImportSelection[] Selections) Select(LibraryImportSource preview, LibraryImportSelection[] selections)
    {
        var ordered = selections.OrderBy(selection => selection.Index).ToArray();
        var indexes = ordered.Select(selection => selection.Index).ToArray();
        return (BuildSource(preview.Manifest.Keep(indexes), Request with { Action = LibraryNetworkAction.Export, Included = indexes }),
            ordered.Select((selection, index) => selection with { Index = index }).ToArray());
    }

    private LibraryImportSource BuildSource(LibraryTransferManifest manifest, LibraryNetworkRequest request) =>
        new(LibraryNetworkClient.ArchiveName, token => Client.OpenArchiveAsync(request, token), manifest, LibraryTransferArchive.SerializeManifest(manifest));
}
