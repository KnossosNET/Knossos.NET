using Knossos.NET.Classes.Tasks;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.LibraryTransfer;

internal sealed record LibraryImportInput(string Name, Stream Stream, LibraryArchiveCompression Compression,
    IDisposable? Response = null, IDisposable? Client = null) : IAsyncDisposable
{
    public async ValueTask DisposeAsync()
    {
        try { await Stream.DisposeAsync().ConfigureAwait(false); }
        finally
        {
            Response?.Dispose();
            Client?.Dispose();
        }
    }
}

internal static class LibraryRemoteArchive
{
    internal static bool TryParseUrl(string? text, out Uri? url)
    {
        if (Uri.TryCreate(text?.Trim(), UriKind.Absolute, out url) &&
            (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp) &&
            url.Host.Length != 0 && url.UserInfo.Length == 0)
            return true;
        url = null;
        return false;
    }

    internal static async Task<LibraryImportInput> OpenAsync(Uri url, CancellationToken token)
    {
        var client = KnUtils.GetHttpClient();
        HttpResponseMessage? response = null;
        try
        {
            response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var input = new DownloadInput(async (buffer, readToken) =>
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, readToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(45));
                try { return await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested &&
                    !token.IsCancellationRequested && !readToken.IsCancellationRequested)
                {
                    throw new TimeoutException($"{url.Host} stopped sending archive data.");
                }
            }, token);

            // The signature also handles direct downloads whose URLs use opaque names.
            var prefix = await input.PeekPrefixAsync().ConfigureAwait(false);
            var compression = LibraryLz4Stream.HasSignature(prefix.Span) ? LibraryArchiveCompression.Lz4 :
                DownloadInput.IsXzSignature(prefix.Span) ? LibraryArchiveCompression.Xz : LibraryArchiveCompression.None;
            var extension = LibraryTransferArchive.GetExtension(compression);
            var disposition = response.Content.Headers.ContentDisposition;
            var name = new[] { disposition?.FileNameStar, disposition?.FileName,
                Uri.UnescapeDataString((response.RequestMessage?.RequestUri ?? url).AbsolutePath), Uri.UnescapeDataString(url.AbsolutePath) }
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!.Trim('"').Replace('\\', '/').Split('/')[^1])
                .FirstOrDefault(value => value.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
            return new LibraryImportInput(name ?? ("remote-export" + extension), input, compression, response, client);
        }
        catch
        {
            response?.Dispose();
            client.Dispose();
            throw;
        }
    }
}
