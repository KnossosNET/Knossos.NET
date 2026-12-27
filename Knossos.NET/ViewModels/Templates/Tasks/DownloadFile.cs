using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.Classes.Tasks;
using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel
    {
        private volatile CancellationTokenSource? restartCancellation;
        internal string? DownloadETag { get; private set; }

        public Task<bool?> DownloadFile(string url, string dest, string msg, bool showStopButton, string? tooltip,
            CancellationTokenSource? cancelSource = null) =>
            DownloadFile(new[] { url }, dest, msg, showStopButton, tooltip, cancelSource);

        public async Task<bool?> DownloadFile(string[] mirrors, string dest, string msg, bool showStopButton, string? tooltip,
            CancellationTokenSource? cancelSource = null, bool applyMirrorPreferences = false)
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
                while (true)
                {
                    if (token.IsCancellationRequested) return CompleteTaskCancellation();
                    using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                    restartCancellation = attempt;
                    restartDownload = false;
                    ProgressCurrent = 0;
                    ProgressBarMax = 0;
                    Info = attempts == 0 ? "Connecting…" : $"Retrying download ({attempts + 1}/{maxAttempts})…";

                    var skipPrevious = previousMirror >= 0 && eligible.Length > 1;
                    var index = Random.Shared.Next(eligible.Length - (skipPrevious ? 1 : 0));
                    if (skipPrevious && index >= previousMirror) index++;
                    previousMirror = index;
                    var uri = new Uri(eligible[index]);
                    CurrentMirror = uri.Host;

                    try
                    {
                        temporaryCreated = true;
                        var (finished, etag) = await DownloadToFileAsync(uri, temporary, attempt.Token).ConfigureAwait(false);
                        if (!finished || restartDownload) continue;

                        if (token.IsCancellationRequested) return CompleteTaskCancellation();
                        File.Move(temporary, dest, overwrite: true);
                        temporaryCreated = false;
                        DownloadETag = etag;
                        CompleteTaskSuccess();
                        return true;
                    }
                    catch (OperationCanceledException) when (restartDownload && !token.IsCancellationRequested)
                    {
                        // An explicit restart does not use a retry.
                    }
                    catch (Exception error) when ((error is HttpRequestException or HttpIOException or OperationCanceledException or TimeoutException) &&
                        !token.IsCancellationRequested)
                    {
                        if (++attempts == maxAttempts) throw;
                        Log.Add(Log.LogSeverity.Warning, nameof(DownloadFile), error);
                    }
                    finally
                    {
                        restartCancellation = null;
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

        private async Task<(bool Finished, string? ETag)> DownloadToFileAsync(Uri url, string destination, CancellationToken token)
        {
            Log.Add(Log.LogSeverity.Information, nameof(DownloadFile), "Downloading file: " + url);
            using var client = KnUtils.GetHttpClient();
            var isJson = url.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            if (isJson) client.DefaultRequestHeaders.Add("Accept-Encoding", "br, gzip, deflate");
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength;
            ProgressBarMax = total > 0 ? 100 : 0;
            await using var responseStream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var limit = Knossos.globalSettings.maxDownloadSpeed;
            using var throttled = limit > 0 && !isJson
                ? new ThrottledStream(responseStream, limit) : null;
            var input = (Stream?)throttled ?? responseStream;
            const int bufferSize = 262144;
            await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize, useAsync: true);
            var buffer = new byte[throttled != null ? (int)Math.Clamp(limit, 1, bufferSize) : bufferSize];
            var speedTimer = Stopwatch.StartNew();
            var stallTimer = Stopwatch.StartNew();
            long bytes = 0, bytesAtLastReport = 0, bytesAtLastStallCheck = 0;
            var antiStuck = Knossos.globalSettings.antiStuck;
            var stallWindow = TimeSpan.FromSeconds(30);
            const long minimumBytesPerWindow = 102400;

            while (!restartDownload)
            {
                while (pauseDownload && !restartDownload)
                {
                    await Task.Delay(250, token).ConfigureAwait(false);
                    speedTimer.Restart();
                    stallTimer.Restart();
                    bytesAtLastStallCheck = bytes;
                    bytesAtLastReport = bytes;
                }
                if (restartDownload) break;

                int received;
                using (var timeout = antiStuck ? CancellationTokenSource.CreateLinkedTokenSource(token) : null)
                {
                    timeout?.CancelAfter(stallWindow);
                    try { received = await input.ReadAsync(buffer.AsMemory(), timeout?.Token ?? token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (timeout?.IsCancellationRequested == true && !token.IsCancellationRequested)
                    {
                        throw new TimeoutException($"{url.Host} stopped sending data.");
                    }
                }

                if (received == 0)
                {
                    if (total.HasValue && bytes != total.Value)
                        throw new HttpRequestException($"Received {bytes} of {total} expected bytes from {url.Host}.");

                    await output.FlushAsync(token).ConfigureAwait(false);
                    Info = KnUtils.FormatBytes(bytes) + " downloaded";
                    ProgressCurrent = ProgressBarMax;
                    return (true, response.Headers.ETag?.Tag.Trim('"'));
                }

                await output.WriteAsync(buffer.AsMemory(0, received), token).ConfigureAwait(false);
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
                    stallTimer.Restart();
                }
            }

            return (false, null);
        }
    }
}
