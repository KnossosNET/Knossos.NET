using Knossos.NET;
using Knossos.NET.Classes.Mods;
using Knossos.NET.ViewModels.Templates.Tasks;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;

static partial class Program
{
    static void StreamingArchiveChecks(string workspace, string archivePath, string[] checksum, byte[] expected)
    {
        var folder = Directory.CreateDirectory(Path.Combine(workspace, "streamed-downloads")).FullName;
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}";
        var endpoints = new[] { url + "/first", url + "/second" };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var archive = File.ReadAllBytes(archivePath);
        var destination = Path.Combine(folder, "package.tar.xz");
        var extracted = Path.Combine(folder, "payload");
        var payload = Path.Combine(extracted, "data", "fixture.tbl");
        var method = typeof(TaskItemViewModel).GetMethod("DownloadNebulaArchive", BindingFlags.Instance | BindingFlags.NonPublic)!;

        static void Command(TaskItemViewModel row, string name) =>
            typeof(TaskItemViewModel).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(row, null);

        Task<bool?> Download(TaskItemViewModel row, CancellationTokenSource cancellation, string[]? urls = null) =>
            (Task<bool?>)method.Invoke(row, new object[]
            {
                new ModFile { filename = "package.tar.xz", urls = urls ?? endpoints, checksum = checksum },
                destination, extracted, cancellation, true
            })!;

        async Task<string> ServeAsync(byte[] data, int sendBytes, Func<NetworkStream, Task>? afterSend = null)
        {
            using var client = await server.AcceptTcpClientAsync(timeout.Token);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, leaveOpen: true);
            var request = await reader.ReadLineAsync(timeout.Token);
            while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n"), timeout.Token);
            await stream.WriteAsync(data.AsMemory(0, sendBytes), timeout.Token);
            if (afterSend != null) await afterSend(stream);
            return request!;
        }

        var seenBeforeEnd = false;
        async Task ServeMirrorsAsync()
        {
            // Valid XZ padding changes the archive hash without damaging the payload.
            var bad = await ServeAsync(archive.Concat(new byte[4]).ToArray(), archive.Length + 4);
            var split = archive.Length / 2;
            var good = await ServeAsync(archive, split, async stream =>
            {
                var limit = DateTime.UtcNow + TimeSpan.FromSeconds(3);
                while (DateTime.UtcNow < limit)
                {
                    var partial = new FileInfo(payload);
                    if (partial.Exists && partial.Length > 0)
                    {
                        seenBeforeEnd = true;
                        break;
                    }
                    await Task.Delay(25, timeout.Token);
                }
                await stream.WriteAsync(archive.AsMemory(split), timeout.Token);
            });
            Check(bad != good, "a streamed archive whose SHA-256 differs retries on a different mirror");
        }

        var serving = ServeMirrorsAsync();
        using (var cancellation = new CancellationTokenSource())
        {
            var download = Download(new TaskItemViewModel(), cancellation);
            Pump(Task.WhenAll(serving, download));
            Check(download.Result == true && seenBeforeEnd && !File.Exists(destination) &&
                File.ReadAllBytes(payload).SequenceEqual(expected),
                "TAR.XZ extracts before the response ends and publishes files only after verifying the archive");
        }

        Directory.Delete(extracted, recursive: true);
        using (var cancellation = new CancellationTokenSource())
        {
            var row = new TaskItemViewModel();
            Command(row, "PauseDownloadCommand");
            var prefixSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var available = ServeAsync(archive, 128, async stream =>
            {
                prefixSent.TrySetResult();
                await stream.WriteAsync(archive.AsMemory(128), timeout.Token);
            });
            var download = Download(row, cancellation);
            Pump(prefixSent.Task);
            Check(!download.IsCompleted && !Directory.EnumerateFileSystemEntries(folder).Any(),
                "pausing a streamed archive holds extraction while the response is available");
            Command(row, "ResumeDownloadCommand");
            Pump(Task.WhenAll(available, download));
            Check(download.Result == true && File.ReadAllBytes(payload).SequenceEqual(expected),
                "resuming continues the same response and extracts the package");
            Directory.Delete(extracted, recursive: true);
        }

        using (var cancellation = new CancellationTokenSource())
        {
            var extractionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseInterruptedResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var interrupted = ServeAsync(archive, Math.Min(2 * 1024 * 1024, archive.Length / 2), async _ =>
            {
                var partial = new FileInfo(payload);
                while (!partial.Exists || partial.Length == 0)
                {
                    await Task.Delay(25, timeout.Token);
                    partial.Refresh();
                }
                extractionStarted.TrySetResult();
                await releaseInterruptedResponse.Task.WaitAsync(timeout.Token);
            });
            var row = new TaskItemViewModel();
            var download = Download(row, cancellation);
            var cleanStage = false;
            try
            {
                Pump(extractionStarted.Task);
                var replacement = ServeAsync(archive, 0, async stream =>
                {
                    cleanStage = !Directory.Exists(extracted);
                    await stream.WriteAsync(archive, timeout.Token);
                });
                Command(row, "RestartDownloadCommand");
                Pump(download);
                Check(download.Result == true, "restarting during XZ extraction succeeds: " + row.Info);
                releaseInterruptedResponse.TrySetResult();
                Pump(Task.WhenAll(interrupted, replacement));
                Check(interrupted.Result != replacement.Result && cleanStage &&
                    File.ReadAllBytes(payload).SequenceEqual(expected) && !File.Exists(destination),
                    "Restart discards the interrupted extraction before receiving the archive from the next mirror");
                Directory.Delete(extracted, recursive: true);
            }
            finally
            {
                releaseInterruptedResponse.TrySetResult();
            }
        }

        var httpFactory = typeof(KnUtils).GetField("httpClientFactory", BindingFlags.Static | BindingFlags.NonPublic)!;
        var originalFactory = httpFactory.GetValue(null);
        var requests = 0;
        var interruptedExtraction = false;
        var cleanAfterError = false;
        httpFactory.SetValue(null, new DownloadClientFactory(() =>
        {
            switch (++requests)
            {
                case 1:
                    throw new WebException("Canceled", WebExceptionStatus.RequestCanceled);
                case 2:
                    var partial = new StreamContent(new DisconnectedResponseStream(archive[..(archive.Length / 2)],
                        () => interruptedExtraction |= File.Exists(payload)));
                    partial.Headers.ContentLength = archive.Length;
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = partial };
                default:
                    cleanAfterError = !Directory.Exists(extracted);
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) };
            }
        }));
        try
        {
            using var cancellation = new CancellationTokenSource();
            var download = Download(new TaskItemViewModel(), cancellation, new[] { endpoints[0] });
            Pump(download);
            Check(download.Result == true && requests == 3 && interruptedExtraction && cleanAfterError &&
                File.ReadAllBytes(payload).SequenceEqual(expected),
                "a single mirror retries a canceled HTTP request and a closed TLS response, cleaning partial extraction first");
            Directory.Delete(extracted, recursive: true);
        }
        finally
        {
            httpFactory.SetValue(null, originalFactory);
        }

        var responseStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalled = ServeAsync(archive, 8, async _ =>
        {
            responseStarted.SetResult();
            await releaseResponse.Task.WaitAsync(timeout.Token);
        });
        using (var cancellation = new CancellationTokenSource())
        {
            var row = new TaskItemViewModel();
            var download = Download(row, cancellation);
            try
            {
                Pump(responseStarted.Task);
                cancellation.Cancel();
                Pump(download);
                Check(download.Result == false && row.IsCancelled && !Directory.EnumerateFileSystemEntries(folder).Any(),
                    "cancelling a streamed download leaves no archive or extracted files behind");
            }
            finally
            {
                releaseResponse.TrySetResult();
                Pump(stalled);
            }
        }
    }

    private sealed class DownloadClientFactory(Func<HttpResponseMessage> respond) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new DownloadResponseHandler(respond));

        private sealed class DownloadResponseHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(respond());
        }
    }

    private sealed class DisconnectedResponseStream(byte[] prefix, Action onDisconnect) : MemoryStream(prefix)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position < Length) return base.ReadAsync(buffer, cancellationToken);
            onDisconnect();
            return ValueTask.FromException<int>(new ObjectDisposedException("System.Net.Security.SslStream"));
        }
    }
}
