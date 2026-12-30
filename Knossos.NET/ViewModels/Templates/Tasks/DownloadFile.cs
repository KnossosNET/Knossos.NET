using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Tasks;
using SharpCompress.Common;
using SharpCompress.Readers;
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel
    {
        private volatile CancellationTokenSource? restartCancellation;
        internal string? DownloadETag { get; private set; }
        internal bool ExtractedWhileDownloading { get; private set; }

        private sealed record StreamedArchive(string Name, string Destination, string Sha256);

        public Task<bool?> DownloadFile(string url, string dest, string msg, bool showStopButton, string? tooltip,
            CancellationTokenSource? cancelSource = null) =>
            DownloadFile(new[] { url }, dest, msg, showStopButton, tooltip, cancelSource);

        public Task<bool?> DownloadFile(string[] mirrors, string dest, string msg, bool showStopButton, string? tooltip,
            CancellationTokenSource? cancelSource = null, bool applyMirrorPreferences = false) =>
            DownloadFileCore(mirrors, dest, msg, showStopButton, tooltip, cancelSource, applyMirrorPreferences);

        internal Task<bool?> DownloadNebulaArchive(ModFile file, string dest, string extractedFolder,
            CancellationTokenSource cancellation, bool allowStreaming = true)
        {
            // Old and unidentified archives still use the download and extraction tasks.
            var archive = allowStreaming && file.filename?.EndsWith(NebulaPackageArchive.Extension, StringComparison.OrdinalIgnoreCase) == true
                && file.checksum is { Length: >= 2 } hash && hash[0].Equals("sha256", StringComparison.OrdinalIgnoreCase)
                ? new StreamedArchive(file.filename!, extractedFolder, hash[1])
                : null;
            return DownloadFileCore(file.urls ?? Array.Empty<string>(), dest, "Downloading " + file.filename,
                false, null, cancellation, applyMirrorPreferences: true, archive);
        }

        private async Task<bool?> DownloadFileCore(string[] mirrors, string dest, string msg, bool showStopButton,
            string? tooltip, CancellationTokenSource? cancelSource, bool applyMirrorPreferences, StreamedArchive? archive = null)
        {
            using var ownedCancellation = cancelSource == null ? new CancellationTokenSource() : null;
            var cancellation = cancelSource ?? ownedCancellation!;
            var token = cancellation.Token;
            var temporary = dest + "." + Guid.NewGuid().ToString("N") + ".part";
            var temporaryCreated = false;

            try
            {
                if (TaskIsSet) throw new InvalidOperationException("This task has already been assigned.");
                TaskIsSet = true;
                cancellationTokenSource = cancellation;
                CancelButtonVisible = showStopButton;
                Name = msg;
                Tooltip = tooltip?.Trim();
                IsFileDownloadTask = true;

                if (token.IsCancellationRequested) return CompleteTaskCancellation();
                var eligible = applyMirrorPreferences ? Nebula.SelectArchiveUrls(mirrors) : mirrors;
                if (eligible.Length == 0)
                    return CompleteTaskFailure(mirrors.Length == 0 ? "No download URLs are available." : "All mirrors for this archive are disabled.");

                var previousMirror = -1;
                var attempts = 0;
                const int maxAttempts = 15;
                var retryDelay = TimeSpan.Zero;
                while (true)
                {
                    if (token.IsCancellationRequested) return CompleteTaskCancellation();
                    using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                    restartCancellation = attempt;
                    Name = msg;
                    ProgressCurrent = 0;
                    ProgressBarMax = 0;
                    Info = attempts == 0 ? "Connecting…" : $"Retrying download ({attempts + 1}/{maxAttempts})…";

                    var unpacked = archive?.Destination;
                    if (unpacked != null && Directory.Exists(unpacked))
                        throw new IOException("The archive staging directory already exists: " + unpacked);
                    var keepUnpacked = false;

                    try
                    {
                        var delay = retryDelay;
                        retryDelay = TimeSpan.Zero;
                        await Task.Delay(delay, attempt.Token).ConfigureAwait(false);

                        var skipPrevious = previousMirror >= 0 && eligible.Length > 1;
                        var index = Random.Shared.Next(eligible.Length - (skipPrevious ? 1 : 0));
                        if (skipPrevious && index >= previousMirror) index++;
                        previousMirror = index;
                        var uri = new Uri(eligible[index]);
                        CurrentMirror = uri.Host;
                        temporaryCreated = true;
                        var (streamed, etag) = await DownloadToFileAsync(uri, temporary, archive, attempt.Token).ConfigureAwait(false);
                        attempt.Token.ThrowIfCancellationRequested();

                        if (token.IsCancellationRequested) return CompleteTaskCancellation();
                        if (streamed) File.Delete(temporary);
                        else File.Move(temporary, dest, overwrite: true);
                        temporaryCreated = false;
                        keepUnpacked = streamed;
                        ExtractedWhileDownloading = streamed;
                        DownloadETag = etag;
                        CompleteTaskSuccess();
                        return true;
                    }
                    catch (Exception error) when (error is HttpRequestException or HttpIOException or OperationCanceledException or TimeoutException)
                    {
                        if (token.IsCancellationRequested) return CompleteTaskCancellation();
                        if (attempt.IsCancellationRequested) continue;
                        if (++attempts == maxAttempts) throw;
                        Log.Add(Log.LogSeverity.Warning, nameof(DownloadFile), error);
                        retryDelay = TimeSpan.FromSeconds(Math.Min(attempts, 8));
                    }
                    finally
                    {
                        restartCancellation = null;
                        if (!keepUnpacked && unpacked != null && Directory.Exists(unpacked))
                        {
                            try { Directory.Delete(unpacked, recursive: true); }
                            catch (Exception error) { Log.Add(Log.LogSeverity.Warning, nameof(DownloadFile), error); }
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return CompleteTaskCancellation();
            }
            catch (Exception error)
            {
                return CompleteTaskFailure(error, nameof(DownloadFile));
            }
            finally
            {
                CancelButtonVisible = false;
                if (ReferenceEquals(cancellationTokenSource, cancellation)) cancellationTokenSource = null;
                if (temporaryCreated)
                {
                    try { File.Delete(temporary); }
                    catch (Exception error) { Log.Add(Log.LogSeverity.Warning, nameof(DownloadFile), error); }
                }
            }
        }

        private async Task<(bool Streamed, string? ETag)> DownloadToFileAsync(Uri url, string destination,
            StreamedArchive? archive, CancellationToken token)
        {
            Log.Add(Log.LogSeverity.Information, nameof(DownloadFile), "Downloading file: " + url);
            using var client = KnUtils.GetHttpClient();
            var isJson = url.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            if (isJson) client.DefaultRequestHeaders.Add("Accept-Encoding", "br, gzip, deflate");
            using var response = await RequestDownloadAsync(client, url, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength;
            ProgressBarMax = total > 0 ? 100 : 0;
            await using var responseStream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var limit = Knossos.globalSettings.maxDownloadSpeed;
            using var throttled = limit > 0 && !isJson
                ? new ThrottledStream(responseStream, limit) : null;
            var input = (Stream?)throttled ?? responseStream;
            const int bufferSize = 262144;
            var chunkSize = throttled != null ? (int)Math.Clamp(limit, 1, bufferSize) : bufferSize;
            var speedTimer = Stopwatch.StartNew();
            var stallTimer = new Stopwatch();
            long bytes = 0, bytesAtLastReport = 0, bytesAtLastStallCheck = 0;
            var antiStuck = Knossos.globalSettings.antiStuck;
            var stallWindow = TimeSpan.FromSeconds(30);
            const long minimumBytesPerWindow = 102400;

            using var checksum = archive == null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var hashEnabled = checksum != null;

            async ValueTask<int> ReadNetworkAsync(Memory<byte> buffer, CancellationToken readToken)
            {
                using var linked = readToken.CanBeCanceled && readToken != token
                    ? CancellationTokenSource.CreateLinkedTokenSource(token, readToken) : null;
                var readCancellation = linked?.Token ?? token;
                while (pauseDownload)
                {
                    await Task.Delay(250, readCancellation).ConfigureAwait(false);
                    speedTimer.Restart();
                    stallTimer.Reset();
                    bytesAtLastStallCheck = bytes;
                    bytesAtLastReport = bytes;
                }
                readCancellation.ThrowIfCancellationRequested();

                int received;
                stallTimer.Start();
                using (var timeout = antiStuck ? CancellationTokenSource.CreateLinkedTokenSource(readCancellation) : null)
                {
                    timeout?.CancelAfter(stallWindow);
                    try { received = await input.ReadAsync(buffer[..Math.Min(buffer.Length, chunkSize)], timeout?.Token ?? readCancellation).ConfigureAwait(false); }
                    catch (Exception error) when (error is OperationCanceledException || IsTransportIoError(error))
                    {
                        readCancellation.ThrowIfCancellationRequested();
                        if (timeout?.IsCancellationRequested == true)
                            throw new TimeoutException($"{url.Host} stopped sending data.", error);
                        if (error is OperationCanceledException) throw;
                        throw new HttpRequestException($"Error reading data from {url.Host}: {error.Message}", error);
                    }
                    finally { stallTimer.Stop(); }
                }

                if (received == 0)
                {
                    if (total.HasValue && bytes != total.Value)
                        throw new HttpRequestException($"Received {bytes} of {total} expected bytes from {url.Host}.");

                    return 0;
                }

                if (hashEnabled) checksum!.AppendData(buffer.Span[..received]);
                bytes += received;
                if (speedTimer.Elapsed.TotalSeconds >= 1)
                {
                    var rate = KnUtils.FormatBytes((long)((bytes - bytesAtLastReport) / speedTimer.Elapsed.TotalSeconds));
                    if (total > 0) ProgressCurrent = (float)(100.0 * bytes / total.Value);
                    var size = total.HasValue ? " / " + KnUtils.FormatBytes(total.Value) : string.Empty;
                    Info = $"{KnUtils.FormatBytes(bytes)}{size} · {rate}/s";
                    bytesAtLastReport = bytes;
                    speedTimer.Restart();
                }

                if (antiStuck && stallTimer.Elapsed >= stallWindow)
                {
                    if (bytes - bytesAtLastStallCheck < minimumBytesPerWindow && (limit <= 0 || limit >= 4096))
                        throw new TimeoutException($"{url.Host} is transferring data too slowly.");

                    bytesAtLastStallCheck = bytes;
                    stallTimer.Reset();
                }
                return received;
            }

            using var download = new DownloadInput(ReadNetworkAsync);
            var streamed = archive != null && await download.HasXzSignatureAsync(token).ConfigureAwait(false);
            if (streamed)
            {
                Name = "Downloading and extracting " + archive!.Name;
                Directory.CreateDirectory(archive.Destination);
                using var buffered = new BufferedStream(download, bufferSize);
                try
                {
                    await using var reader = await ReaderFactory.OpenAsyncReader(buffered,
                        new ReaderOptions { LeaveStreamOpen = true }, token).ConfigureAwait(false);
                    await KnUtils.ExtractTarEntriesAsync(reader, archive.Destination, true, token).ConfigureAwait(false);
                }
                catch (SharpCompressException error) when (token.IsCancellationRequested)
                {
                    // The decoder may report a data error when a read is interrupted.
                    throw new OperationCanceledException("Archive decoding was interrupted.", error, token);
                }
                catch (Exception error) when (error is InvalidDataException or InvalidFormatException
                    or IncompleteArchiveException or EndOfStreamException)
                {
                    throw new HttpRequestException("Could not decode the package archive from " + url.Host + ".", error);
                }

                // The TAR reader can finish before the footer of the compressed stream.
                await buffered.CopyToAsync(Stream.Null, token).ConfigureAwait(false);
                if (!Convert.ToHexString(checksum!.GetHashAndReset()).Equals(archive!.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new HttpRequestException($"The archive from {url.Host} failed its SHA-256 check.");
            }
            else
            {
                hashEnabled = false;
                await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize, useAsync: true);
                await download.CopyToAsync(output, chunkSize, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
            }

            Info = KnUtils.FormatBytes(bytes) + (streamed ? " downloaded and extracted" : " downloaded");
            ProgressCurrent = ProgressBarMax;
            return (streamed, response.Headers.ETag?.Tag.Trim('"'));
        }

        private static async Task<HttpResponseMessage> RequestDownloadAsync(HttpClient client, Uri url, CancellationToken token)
        {
            try
            {
                return await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            }
            catch (Exception error) when (IsTransportIoError(error))
            {
                token.ThrowIfCancellationRequested();
                throw new HttpRequestException($"Error connecting to {url.Host}: {error.Message}", error);
            }
        }

        // Limit these exceptions to the HTTP calls. Local archive and disk errors are handled separately.
        private static bool IsTransportIoError(Exception error) => error is IOException or WebException or ObjectDisposedException
#if ANDROID
            or Java.IO.IOException
#endif
            ;
    }
}
