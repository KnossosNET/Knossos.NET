using Knossos.NET.Classes.Mods;
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.LibraryTransfer;

internal enum LibraryNetworkAction { Catalog, Preview, Export }

internal sealed record LibraryNetworkKey(string Id, string Version, ModType Type)
{
    internal static LibraryNetworkKey From(Mod mod) => new(mod.id, mod.version, mod.type!.Value);
}

internal sealed record LibraryNetworkEntry(LibraryNetworkKey Key, string Title, string? Parent, bool Developer,
    string? Library, ModDependency[]? DlcTargets);

internal sealed record LibraryNetworkRequest(int Version, LibraryNetworkAction Action, string? Pin,
    LibraryNetworkKey[]? Items = null, bool Dependencies = false, bool Engines = false, bool Dlcs = false,
    bool Settings = false, int[]? Included = null, bool Lz4 = false);

internal sealed record LibraryNetworkReply(string? Error = null, LibraryNetworkEntry[]? Catalog = null,
    LibraryTransferManifest? Manifest = null, bool Lz4 = false);

internal sealed record LibraryNetworkAnnouncement(string Name, bool RequiresPin);

internal static class LibraryNetworkProtocol
{
    internal const int Port = 47782;
    internal const int Version = 1;
    internal const int MaxRequest = 1024 * 1024;
    internal const int MaxReply = LibraryTransferManifest.MaxMetadataBytes + 1024;
    internal static readonly byte[] Discovery = "KNOSSOS-LIBRARY-1"u8.ToArray();

    internal static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal || (bytes[0] & 0xfe) == 0xfc;
        return bytes is [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _] or [169, 254, _, _];
    }

    internal static async Task<T> ReadAsync<T>(Stream stream, int limit, CancellationToken token)
    {
        var length = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(length, token).ConfigureAwait(false);
        var size = BinaryPrimitives.ReadInt32LittleEndian(length);
        if (size <= 0 || size > limit) throw new InvalidDataException("Invalid Knossos Network message length.");
        var bytes = new byte[size];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(bytes, LibraryTransferManifest.Json) ??
            throw new InvalidDataException("Empty Knossos Network message.");
    }

    internal static async Task WriteAsync<T>(Stream stream, T value, int limit, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, LibraryTransferManifest.Json);
        if (bytes.Length > limit) throw new InvalidDataException("The Knossos Network message is too large.");
        var length = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
        await stream.WriteAsync(length, token).ConfigureAwait(false);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
    }
}
