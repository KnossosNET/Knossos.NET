using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.Tasks;
using Knossos.NET.Controls;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.Templates.Tasks;
using Knossos.NET.Views;
using Knossos.NET.Views.Templates.Mods;
using Knossos.NET.Views.Templates.Tasks;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using VP.NET;

static partial class Program
{
    private static void TaskSystemChecks(string output)
    {
        var tasks = new TaskViewModel();
        var indicator = new TaskInfoButtonViewModel(tasks);
        var reservation = new TaskItemViewModel();
        tasks.EnqueueTask(reservation);
        Check(tasks.TaskList.Count == 0 && !tasks.IsSafeState(), "a queue reservation alone prevents file deletion and library changes");
        tasks.CompleteQueuedTask(reservation);
        Check(tasks.IsSafeState(), "releasing the only reservation restores the safe state");

        var success = ExampleTask.RunAsync(tasks, _ => Task.CompletedTask);
        Pump(success);
        Check(success.Result && tasks.TaskList[^1] is { IsCompleted: true, IsFailed: false, IsCancelled: false, ProgressCurrent: 1 },
            "a queued task reports progress and completes");

        var failed = ExampleTask.RunAsync(tasks, _ => throw new IOException("Could not write the example output."));
        Pump(failed);
        Check(!failed.Result && tasks.TaskList[^1] is { IsFailed: true, IsCancelled: false, Info: "Could not write the example output." },
            "a task exposes the actual failure reason");

        var interrupted = ExampleTask.RunAsync(tasks, _ => throw new TaskCanceledException());
        Pump(interrupted);
        Check(!interrupted.Result && tasks.TaskList[^1] is { IsFailed: true, IsCancelled: false } item && item.Info.Contains("interrupted"),
            "an unrelated cancellation exception is reported as a failure");

        TaskSummaryChecks(tasks);

        Check(TaskError.Describe(new TaskCanceledException("HTTP timeout", new TimeoutException())).Contains("timed out") &&
            TaskError.Describe(new HttpRequestException(null, null, HttpStatusCode.Forbidden)).Contains("denied access") &&
            TaskError.Describe(new HttpRequestException(null, null, HttpStatusCode.NotFound)).Contains("not found") &&
            TaskError.Describe(new HttpRequestException(null, null, HttpStatusCode.ServiceUnavailable)).Contains("HTTP 503"),
            "timeouts, missing files, authorization and server errors give different task details");

        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            var wait = new TaskItemViewModel().WaitForQueueAsync(cancelled.Token);
            Pump(wait);
            Check(!wait.Result, "an already cancelled request returns from the queue without throwing");

            using var observer = new CancellationExceptionObserver(typeof(Program));
            try { cancelled.Token.ThrowIfCancellationRequested(); }
            catch (OperationCanceledException) { }
            Check(observer.Observed is OperationCanceledException,
                "the exception observer recognizes launcher calls to ThrowIfCancellationRequested");
        }

        var nebula = new NebulaModListViewModel();
        nebula.AddMod(Make("running-mod", "1.0.0"));
        nebula.AddMod(Make("queued-mod", "1.0.0"));
        var runningCard = nebula.GetModCardByID("running-mod") ?? throw new InvalidOperationException("Expected Nebula test card.");
        var card = nebula.GetModCardByID("queued-mod") ?? throw new InvalidOperationException("Expected Nebula test card.");
        tasks.ModInstallStatusChanged += id => nebula.RefreshModInstallStatus(tasks, id);

        var started = new TaskCompletionSource();
        var releaseCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var downloadedTile = new TaskItemViewModel();
        downloadedTile.ShowMsg("Downloaded tile image", null);
        var running = tasks.RunTaskAsync("Running mod", queued: true, async (item, cancellation) =>
        {
            item.TaskList.Add(downloadedTile);
            started.SetResult();
            try { await Task.Delay(Timeout.Infinite, cancellation.Token); }
            finally { await releaseCleanup.Task; }
            return true;
        }, result => result, false, install: ("running-mod", "1.0.0"), showModInstallStatus: true);
        Pump(started.Task);
        var runningItem = tasks.TaskList[^1];
        var host = new Window { Content = new TaskView { DataContext = tasks }, Width = 680, Height = 500 };
        var cardView = new NebulaModCardView { DataContext = runningCard };
        var cardHost = new Window { Content = cardView, Width = 240, Height = 330 };
        host.Show();
        cardHost.Show();
        Pump();
        var cardCancel = cardView.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && Equals(button.Content, "Cancel"));
        Check(runningCard.InstallStatus == "Installing…" && cardCancel.IsEffectivelyEnabled,
            "an active mod card can cancel its installation");

        var invokedWhileQueued = false;
        var cancelledWhileQueued = tasks.RunTaskAsync("Queued task", queued: true, (_, _) =>
        {
            invokedWhileQueued = true;
            return Task.FromResult(true);
        }, result => result, false, install: ("queued-mod", "1.0.0"), showModInstallStatus: true);
        var queuedItem = tasks.TaskList[^1];
        var next = tasks.RunTaskAsync("Other mod version", queued: true, (item, _) =>
        {
            Check(tasks.GetModInstallTask("queued-mod") == item && item.InstallStatus == "Installing…",
                "the install status changes when the next version starts running");
            return Task.FromResult(true);
        }, result => result, false, install: ("queued-mod", "2.0.0"), showModInstallStatus: true);
        Check(queuedItem.IsQueued && card is { InstallStatus: "In Queue", CanCancelInstall: true },
            "the queued mod card shows it is waiting for its turn and can cancel");
        card.CancelInstallCommand();
        Check(card is { InstallStatus: "Cancelling…" or null, CanCancelInstall: false },
            "cancelling from the queued mod card disables that action immediately");
        Pump(cancelledWhileQueued);
        Check(!cancelledWhileQueued.Result && !invokedWhileQueued && card.InstallStatus == null &&
            queuedItem is { IsCancelled: true, IsFailed: false, Detail.Length: 0 } &&
            tasks.QueuedTasks.SequenceEqual(new[] { runningItem, tasks.TaskList[^1] }) && !next.IsCompleted &&
            tasks.GetModInstallTask("queued-mod", "1.0.0") == null && tasks.GetModInstallTask("queued-mod") == tasks.TaskList[^1],
            "cancelling from a mod card removes only its version and keeps the other version visible");

        var button = host.GetVisualDescendants().OfType<Button>().Single(button =>
            ReferenceEquals(button.DataContext, runningItem) && Equals(button.Content, "Cancel"));
        Check(button.IsVisible && button.Command?.CanExecute(null) == true, "the task view exposes a working cancel command");
        button.Command!.Execute(null);
        Pump();
        Check(runningCard.InstallStatus == "Cancelling…" && !cardCancel.IsEffectivelyEnabled && !running.IsCompleted,
            "cancelling from the task row updates the card and disables its button before cleanup completes");
        tasks.CleanCommand();
        Check(runningItem.CancellationPending && tasks.TaskList.Contains(runningItem) && indicator.Animate &&
            !next.IsCompleted && !tasks.IsSafeState(), "cleanup keeps a cancelled request active and holds the queue until it finishes");
        releaseCleanup.SetResult();
        Pump(Task.WhenAll(running, next));
        Check(!running.Result && runningItem is { IsCancelled: true, IsFailed: false, CancelButtonVisible: false } &&
            runningItem.TaskList.Single() == downloadedTile &&
            next.Result && runningCard.InstallStatus == null && tasks.GetModInstallTask("queued-mod") == null &&
            tasks.IsSafeState() && !indicator.Animate,
            "user cancellation keeps the completed child row and releases the queue for the following task");
        host.Close();
        cardHost.Close();

        using (var first = new ModInstallOperation(_ => { }))
        using (var second = new ModInstallOperation(_ => { }))
        {
            Check(tasks.QueuedTasks.Count == 0 && !tasks.IsSafeState() && tasks.HasBackgroundWork,
                "Android background work and library guards stay active between task rows");
            var startedInOperation = new TaskCompletionSource();
            var cleanupCount = 0;
            var operationWork = tasks.RunTaskAsync("Operation work", queued: true, async (_, cancellation) =>
            {
                startedInOperation.SetResult();
                try { await Task.Delay(Timeout.Infinite, cancellation.Token); }
                finally { cleanupCount++; }
                return true;
            }, result => result, false, operation: first);
            Pump(startedInOperation.Task);
            tasks.CancelAllRunningTasks();
            tasks.CancelAllRunningTasks();
            Pump(operationWork);
            Check(!operationWork.Result && tasks.TaskList[^1].IsCancelled && cleanupCount == 1 && tasks.QueuedTasks.Count == 0,
                "cancelling the task and its operation only runs the worker cleanup once");
            Check(first.Token.IsCancellationRequested && second.Token.IsCancellationRequested && tasks.HasBackgroundWork,
                "cancelling all tasks reaches operations between rows and keeps them active until cleanup");
            first.Dispose();
            Check(tasks.HasBackgroundWork, "finishing one operation keeps background work active for the other");
        }
        Check(!tasks.HasBackgroundWork && tasks.IsSafeState(), "finishing the last operation releases background execution and guards");

        using (var draining = new ModInstallOperation(_ => { }))
        {
            var previousActivity = AndroidHelper.UpdateTaskActivity;
            var activity = new List<bool>();
            try
            {
                AndroidHelper.UpdateTaskActivity = activity.Add;
                var replacement = ExampleTask.RunAsync(tasks, _ => Task.CompletedTask);
                Pump(replacement);
                Check(replacement.Result && tasks.HasBackgroundWork && activity.SequenceEqual(new[] { true }),
                    "new work announces itself while an earlier operation is still open");
            }
            finally
            {
                AndroidHelper.UpdateTaskActivity = previousActivity;
            }
        }

        var extractFolder = Directory.CreateDirectory(Path.Combine(output, "task-extraction")).FullName;
        var archive = Path.Combine(output, "test-archive.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        using (var entry = new StreamWriter(zip.CreateEntry("payload.txt").Open()))
            entry.Write("extracted content");
        var parent = new TaskItemViewModel();
        using var cancellation = new CancellationTokenSource();
        var extracted = parent.ExtractChildArchiveAsync(archive, "test-archive.zip", extractFolder, cancellation);
        Pump(extracted);
        Check(extracted.Result && File.ReadAllText(Path.Combine(extractFolder, "payload.txt")) == "extracted content" && parent.TaskList.Count == 0,
            "successful extraction removes its child row");

        var cancelledParent = new TaskItemViewModel();
        var cancelledFolder = Directory.CreateDirectory(Path.Combine(output, "cancelled-extraction")).FullName;
        using var extractionCancellation = new CancellationTokenSource();
        // Cancel as the child appears, after the caller has already decided to start extraction.
        cancelledParent.TaskList.CollectionChanged += (_, _) => extractionCancellation.Cancel();
        var cancelledExtraction = cancelledParent.ExtractChildArchiveAsync(archive, "test-archive.zip", cancelledFolder, extractionCancellation);
        Pump(cancelledExtraction);
        Check(!cancelledExtraction.Result && cancelledParent.TaskList.Single() is { IsCancelled: true, IsFailed: false } &&
            !Directory.EnumerateFileSystemEntries(cancelledFolder).Any(),
            "cancelling as extraction starts returns to the parent without throwing or extracting files");

        var missing = Path.Combine(output, "missing.zip");
        var extractionFailure = tasks.AddFileDecompressionTask(missing, extractFolder);
        Pump(extractionFailure);
        Check(!extractionFailure.Result && tasks.TaskList[^1] is { IsFailed: true, IsCancelled: false } extraction &&
            extraction.Info.Contains("archive could not be found"), "invalid extraction leaves a descriptive failure and releases the runner");

        Pump(VpProgressChecks(output));
        DownloadTaskChecks(tasks, output);
        UploadCancellationChecks(tasks, output);
        TaskIconChecks(tasks, indicator);
        TaskLayoutChecks(tasks);
    }

    private static void TaskSummaryChecks(TaskViewModel tasks)
    {
        static void AddDownloadRows(TaskItemViewModel parent)
        {
            var child = new TaskItemViewModel();
            child.ShowMsg("Downloaded mod images", null);
            var grandchild = new TaskItemViewModel();
            grandchild.ShowMsg("Downloaded screenshot", null);
            child.TaskList.Add(grandchild);
            parent.TaskList.Add(child);
        }

        var releaseCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var success = tasks.RunTaskAsync("Modifying test mod", queued: true, async (parent, _) =>
        {
            AddDownloadRows(parent);
            parent.Info = "Saved mod metadata";
            try { return parent.CompleteTaskSuccess(); }
            finally { await releaseCleanup.Task; }
        }, result => result, false);
        Pump();
        var completed = tasks.TaskList[^1];
        Check(!success.IsCompleted && completed.IsCompleted && completed.TaskList.Single().TaskList.Count == 1,
            "task rows stay visible while the successful worker is still cleaning up");
        releaseCleanup.SetResult();
        Pump(success);
        Check(success.Result && tasks.TaskList[^1] == completed && completed is
            { Name: "Modifying test mod", Status: "Completed", Detail.Length: 0, TaskList.Count: 0 },
            "the runner keeps the original task row and clears its child rows and visible detail after success");

        var failed = tasks.RunTaskAsync<bool>("Modifying test mod", queued: true, (parent, _) =>
        {
            AddDownloadRows(parent);
            parent.CompleteTaskSuccess();
            throw new IOException("Could not finish cleanup.");
        }, result => result, false);
        Pump(failed);
        Check(!failed.Result && tasks.TaskList[^1] is { IsFailed: true, Detail: "Could not finish cleanup." } failure &&
            failure.TaskList.Single().TaskList.Single().Name == "Downloaded screenshot",
            "when cleanup fails, the parent shows the error and keeps its nested child rows");
    }

    private static async Task VpProgressChecks(string output)
    {
        var workspace = Path.Combine(output, "vp-progress");
        var source = Path.Combine(workspace, "source");
        string[] files = ["readme.txt", "data/ships.tbl", "data/tables/ships-extra.tbm", "data/tables/weapons-extra.tbm"];
        var contents = new string('x', 32_768);
        foreach (var file in files)
        {
            var path = Path.Combine(source, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, contents);
        }

        var expectedNames = files.Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal);
        bool ReportsAllFiles(IEnumerable<(string Name, int Total)> updates) =>
            updates.All(update => update.Total == files.Length) &&
            updates.Skip(1).Select(update => update.Name).Order(StringComparer.Ordinal).SequenceEqual(expectedNames);

        async Task CheckSaveAsync(VPContainer vp, string path, string operation)
        {
            var updates = new List<(string Name, int Total)>();
            await vp.SaveAsAsync(path, (name, total) => updates.Add((name, total)));
            Check(updates.FirstOrDefault() == (string.Empty, files.Length) && ReportsAllFiles(updates),
                operation + " reports every file once, including files in nested VP folders");
        }

        var vpPath = Path.Combine(workspace, "package.vp");
        var vpcPath = Path.Combine(workspace, "package.vpc");
        var vp = new VPContainer();
        vp.AddFolderToRoot(source);
        await CheckSaveAsync(vp, vpPath, "Packing");
        await vp.LoadVP(vpPath);
        vp.EnableCompression();
        await CheckSaveAsync(vp, vpcPath, "Compressing");
        Check(new FileInfo(vpcPath).Length < new FileInfo(vpPath).Length, "the VP progress fixture produces compressed entries");

        foreach (var path in new[] { vpPath, vpcPath })
        {
            await vp.LoadVP(path);
            var destination = Directory.CreateDirectory(path + "-extracted").FullName;
            var updates = new List<(string Name, int Step, int Total)>();
            await vp.ExtractVpAsync(destination, (name, step, total) => updates.Add((name, step, total)));
            Check(updates.FirstOrDefault() == (string.Empty, 0, files.Length) && updates.Skip(1).All(update => update.Step == 1) &&
                ReportsAllFiles(updates.Select(update => (update.Name, update.Total))),
                $"Extracting {Path.GetExtension(path)} reports one progress step for each file at every depth");
            Check(files.All(file => File.ReadAllText(Path.Combine(destination, file)) == contents),
                $"Extracting {Path.GetExtension(path)} preserves the files and directory structure");
        }

        vp.DisableCompression();
        await CheckSaveAsync(vp, Path.Combine(workspace, "restored.vp"), "Decompressing");
    }

    private static void TaskIconChecks(TaskViewModel tasks, TaskInfoButtonViewModel indicator)
    {
        var badge = new TaskInfoButtonView { DataContext = indicator };
        var window = new Window { Content = badge, Width = 120, Height = 120 };
        window.Show();
        try
        {
            Pump();
            var icon = badge.GetVisualDescendants().OfType<AnimatedImage>().Single();
            var timerField = typeof(AnimatedImage).GetField("_timer", BindingFlags.Instance | BindingFlags.NonPublic)!;
            bool IsTimerRunning() => timerField.GetValue(icon) is DispatcherTimer { IsEnabled: true };
            Check(icon.Source != null && !icon.Playing && !IsTimerRunning(), "the idle task menu shows the APNG without advancing it");

            using var operation = new ModInstallOperation(_ => { });
            Check(icon.Playing && IsTimerRunning(), "an operation starts the icon before its first task row");
            var finished = tasks.RunTaskAsync("Last task in the plan", queued: true, (_, _) => Task.FromResult(true),
                result => result, false, operation: operation);
            Pump(finished);
            Check(finished.Result && tasks.QueuedTasks.Count == 0 && icon.Playing && IsTimerRunning(),
                "the task icon animates until the operation finishes, including gaps between rows");

            var frame = icon.Source;
            Pump(Task.Run(operation.Dispose));
            Check(tasks.IsSafeState() && !indicator.Animate && !icon.Playing && !IsTimerRunning() && ReferenceEquals(icon.Source, frame),
                "finishing the last operation from a background thread pauses the APNG and keeps its frame visible");
        }
        finally
        {
            window.Close();
        }
    }

    private static void UploadCancellationChecks(TaskViewModel tasks, string output)
    {
        var mod = Make("cancel-upload", "1.0.0", Pkg("core", "required"));
        mod.fullPath = Directory.CreateDirectory(Path.Combine(output, mod.id)).FullName;
        using var exceptions = new CancellationExceptionObserver(typeof(TaskItemViewModel));
        var upload = tasks.RunTaskAsync("Publish mod metadata", queued: true, (parent, cancellation) =>
            parent.UploadModVersion(mod, isNewMod: false, metaOnly: true, cancelSource: cancellation),
            result => result, false, track: parent =>
                parent.TaskList.CollectionChanged += (_, _) => parent.CancelTaskCommand());
        Pump(upload);

        var item = tasks.TaskList[^1];
        Check(!upload.Result && item is { IsCancelled: true, IsFailed: false } &&
            item.TaskList.Single() is { IsCancelled: true, IsFailed: false } && !mod.inNebula && tasks.IsSafeState(),
            "cancelling at the start of an upload subtask stops publication and releases the queue");
        Check(exceptions.Observed == null,
            "upload cancellation returns through the child and parent without throwing: " + exceptions.Observed);
    }

    private static void DownloadTaskChecks(TaskViewModel tasks, string output)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/payload";
        var destination = Path.Combine(output, "download-test.bin");
        using var serverTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        string? etag = null;
        var serving = ServeTaskDownloadAsync(server, "payload", 7, serverTimeout.Token);
        var download = tasks.AddFileDownloadTask(url, destination, "Test download", true, reportETag: value => etag = value);
        Pump(Task.WhenAll(serving, download));
        Check(download.Result == true && File.ReadAllText(destination) == "payload" && etag == "test-payload",
            "download publishes the completed file and its ETag");

        var streaming = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopStreaming = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        serving = ServeTaskDownloadAsync(server, "partial", 1024, serverTimeout.Token, async () =>
        {
            streaming.SetResult();
            await stopStreaming.Task.WaitAsync(serverTimeout.Token);
        });
        var cancelled = tasks.AddFileDownloadTask(url, destination, "Streaming test download", true);
        try
        {
            Pump(streaming.Task);
            tasks.TaskList[^1].CancelTaskCommand();
            Pump(cancelled);
            Check(cancelled.Result == false && tasks.TaskList[^1] is { IsCancelled: true, IsFailed: false } &&
                File.ReadAllText(destination) == "payload" && !Directory.EnumerateFiles(output, "*.part").Any(),
                "cancelling a download removes the temporary file and preserves the existing destination");
        }
        finally
        {
            stopStreaming.TrySetResult();
            Pump(serving);
        }

        var failed = tasks.RunTaskAsync("Download without mirrors", queued: false, (item, cancellation) =>
            item.DownloadFile(Array.Empty<string>(), destination, "Download without mirrors", true, null, cancellation),
            result => result == true, (bool?)false);
        Pump(failed);
        Check(failed.Result == false && tasks.TaskList[^1] is { IsFailed: true, IsCancelled: false, Info: "No download URLs are available." },
            "a download with no mirrors surfaces its failure and leaves the task list idle");
    }

    private static async Task ServeTaskDownloadAsync(TcpListener server, string payload, int length, CancellationToken token,
        Func<Task>? afterSend = null)
    {
        using var connection = await server.AcceptTcpClientAsync(token);
        await using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, leaveOpen: true);
        while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
        var response = $"HTTP/1.1 200 OK\r\nContent-Length: {length}\r\nETag: \"test-payload\"\r\nConnection: close\r\n\r\n{payload}";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), token);
        if (afterSend != null) await afterSend();
    }

    private static void TaskLayoutChecks(TaskViewModel tasks)
    {
        tasks.CleanCommand();
        tasks.AddMessageTask("Parent");
        var parent = tasks.TaskList.Single();
        var child = new TaskItemViewModel();
        child.ShowMsg("Nested task · " + new string('W', 105), null);
        var grandchild = new TaskItemViewModel();
        grandchild.ShowMsg("Child of the nested task", null);
        parent.TaskList.Add(child);
        child.TaskList.Add(grandchild);
        var following = tasks.RunTaskAsync("Following task", queued: false, (item, _) =>
        {
            item.Info = "Downloaded banner image";
            return Task.FromResult(true);
        }, result => result, false);
        Pump(following);
        tasks.ShowButtons(false);

        var view = new TaskView { DataContext = tasks };
        var host = new Window { Content = view, Width = 800, Height = 440 };
        host.Show();
        foreach (var (width, height) in new[] { (800, 440), (320, 360), (235, 120) })
        {
            host.Width = width;
            host.Height = height;
            Pump();
            var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().Single();
            var rows = view.GetVisualDescendants().OfType<TaskItemView>().ToDictionary(row => row.DataContext!);
            var first = rows[parent];
            var second = rows[tasks.TaskList[^1]];
            var firstOrigin = first.TranslatePoint(default(Point), view)!.Value;
            var secondOrigin = second.TranslatePoint(default(Point), view)!.Value;
            Check(firstOrigin.X == secondOrigin.X && first.Bounds.Width == second.Bounds.Width && secondOrigin.Y > firstOrigin.Y &&
                rows[child].Bounds.Width < first.Bounds.Width && rows[grandchild].Bounds.Width < rows[child].Bounds.Width,
                $"task rows use one column with nested indentation at {width}x{height}");
            Check(scroll.Extent.Width <= scroll.Viewport.Width + 1 &&
                (height != 120 || scroll.Extent.Height > scroll.Viewport.Height),
                $"task rows stay inside the viewport and scroll vertically at {width}x{height}");
            Check(second.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible)
                .Select(text => text.Text).SequenceEqual(new[] { "Following task", "Completed" }),
                $"a completed task shows only its title and status at {width}x{height}");
        }
        host.Close();
    }
}
