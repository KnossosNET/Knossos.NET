using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Knossos.NET.Classes.Mods;

public sealed record ModArtwork(string Directory, string File)
{
    internal async Task<Bitmap?> DecodeBitmapAsync(int width, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = await OpenAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return stream == null ? null : Bitmap.DecodeToWidth(stream, width);
    }

    internal async Task<Stream?> OpenAsync(CancellationToken token)
    {
        if (Uri.TryCreate(File, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme is "https" or "http")
                return await KnUtils.GetRemoteResourceStream(File, token).ConfigureAwait(false);
            if (uri.Scheme == "avares") return AssetLoader.Open(uri);
        }
        return System.IO.File.OpenRead(Path.Combine(Directory, File));
    }
}
