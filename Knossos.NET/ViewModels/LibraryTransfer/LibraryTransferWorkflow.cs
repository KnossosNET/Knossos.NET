using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.LibraryTransfer;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Tasks;
using Knossos.NET.ViewModels.Templates.Tasks;
using Knossos.NET.Views;
using Knossos.NET.Views.LibraryTransfer;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels.LibraryTransfer;

internal sealed record LibraryExportRequest(IStorageFile File, LibraryExportPlan Plan, LibraryArchiveCompression Compression, int XzThreads);

internal sealed record LibraryImportRequest(LibraryImportViewModel Model, IReadOnlyList<IStorageFile> Files,
    LibraryNetworkTransfer? Network = null) : IDisposable
{
    public void Dispose()
    {
        foreach (var file in Files) file.Dispose();
    }
}

internal static class LibraryTransferWorkflow
{
    internal static Task ExportLibraryAsync() => ExportAsync(() => new LibraryExportViewModel(LibraryExportInventory.Capture()));

    internal static Task ExportAsync(Mod active, bool developerOnly = false) => ExportAsync(() =>
    {
        if (LibraryTransferPolicy.IsRetail(active)) throw new InvalidDataException(LibraryTransferPolicy.RetailContentBlocked);
        var versions = LibraryExportPlan.GetVersions(active, developerOnly);
        if (versions.Count == 0) throw new IOException("The installed files are unavailable.");
        return new LibraryExportViewModel(active, versions);
    });

    private static async Task ExportAsync(Func<LibraryExportViewModel> createModel)
    {
        try
        {
            using var model = createModel();
            var view = new LibraryExportView { DataContext = model };
            if (model.IsBulk)
            {
                view.WindowWidth = 760;
                view.WindowHeight = 680;
            }
            await view.ShowDialog<LibraryExportView>(KnUtils.GetActiveWindow());
            if (view.DialogResult is not LibraryExportRequest request) return;
            using var file = request.File;
            if (TaskViewModel.Instance is not { } tasks) throw new InvalidOperationException("The task manager is unavailable.");
            using var operation = new ModInstallOperation(_ => { }, request.Plan.Items.Select(item => item.Mod));
            MainViewModel.Instance?.ClickOnMenuButton("Tasks");
            await tasks.RunTaskAsync("Exporting " + file.Name, queued: true, (task, cancellation) =>
                Task.Run(async () =>
                {
                    var token = cancellation.Token;
                    var report = CreateProgressReporter(task);
                    var destination = file.TryGetLocalPath();
                    if (destination != null && request.Plan.Items.Any(item => Knossos.IsPathInLibrary(item.Mod.fullPath, destination)))
                        throw new IOException("Save the export outside the folders included in the archive.");
                    var temporary = destination == null
                        ? Path.Combine(KnUtils.GetKnossosDataFolderPath(), Guid.NewGuid().ToString("N") + ".kne.part")
                        : destination + "." + Guid.NewGuid().ToString("N") + ".part";
                    try
                    {
                        await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                            await LibraryTransferArchive.WriteAsync(output, request.Plan, request.Compression, report, token, request.XzThreads);
                        token.ThrowIfCancellationRequested();
                        if (destination == null)
                        {
                            await using var input = File.OpenRead(temporary);
                            var activity = "Saving " + file.Name;
                            var total = input.Length;
                            long saved = 0;
                            report(new(activity, saved, total));
                            await using var output = await file.OpenWriteAsync();
                            if (output.CanSeek) output.SetLength(0);
                            await input.CopyToAsync(new TransferProgressStream(output, count => report(new(activity, saved += count, total))), token);
                        }
                        else
                        {
                            PublishExport(temporary, destination);
                            TryMarkReadOnly(destination);
                        }
                        await SetCompletedProgressAsync(task, file.Name);
                        return true;
                    }
                    finally
                    {
                        try { File.Delete(temporary); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            Log.Add(Log.LogSeverity.Warning, nameof(ExportAsync), ex);
                        }
                    }
                }, cancellation.Token), result => result, false, operation);
        }
        catch (Exception ex) { NotifyFailure("Export", ex); }
    }

    internal static async Task ImportAsync(Mod? target = null, Action? closeProperties = null)
    {
        try
        {
            var libraries = Knossos.GetLibraryPaths();
            if (libraries.Count == 0) throw new IOException("Add a library in Settings before importing.");
            var chooser = new LibraryImportSourceView
            {
                Title = target == null ? "Import mods" : "Import DLCs",
                PrepareImport = (top, url) => PrepareImportAsync(top, url, libraries, target),
                PrepareNetworkImport = top => PrepareNetworkImportAsync(top, libraries, target)
            };
            await chooser.ShowDialog<LibraryImportSourceView>(KnUtils.GetActiveWindow());
            if (chooser.DialogResult is not LibraryImportRequest accepted) return;
            using var request = accepted;
            var model = request.Model;
            if (TaskViewModel.Instance is not { } tasks) throw new InvalidOperationException("The task manager is unavailable.");
            var requests = model.Groups.Select(group => (group.Source, Selections: group.Items.Where(item => item.Selected && item.Available && item.Library != null)
                .Select(item => new LibraryImportSelection(item.Index, item.Library!, item.ImportSettings)).ToArray()))
                .Where(group => group.Selections.Length > 0).ToArray();
            if (requests.Length == 0) return;
            if (request.Network is { } network) requests = requests.Select(group => network.Select(group.Source, group.Selections)).ToArray();

            var versions = requests.SelectMany(group => group.Selections.Select(selection => group.Source.Manifest.Items[selection.Index]))
                .Select(item => new Mod { id = item.Id, version = item.Version });
            if (target != null) versions = versions.Append(target);
            using var operation = new ModInstallOperation(_ => { }, versions);
            closeProperties?.Invoke();
            MainViewModel.Instance?.ClickOnMenuButton("Tasks");
            var compress = model.Compress;
            await tasks.RunTaskAsync("Importing library content", queued: true, (task, cancellation) =>
                Task.Run(async () =>
                {
                    var errors = 0;
                    var report = CreateProgressReporter(task);
                    foreach (var (source, selections) in requests)
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        try
                        {
                            await LibraryArchiveImport.ImportAsync(source, selections, target, RegisterAsync, CompressAsync,
                                report, (item, ex) => AddFailure(item.Name, ex), cancellation.Token);
                        }
                        catch (Exception ex) when (!cancellation.IsCancellationRequested) { AddFailure(source.Name, ex); }
                    }
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (errors > 0) return task.CompleteTaskFailure($"{errors} import issue(s). See the items below for details.");
                    await SetCompletedProgressAsync(task, "Import complete");
                    return true;

                    void AddFailure(string name, Exception error)
                    {
                        errors++;
                        var row = new TaskItemViewModel { Name = name };
                        row.CompleteTaskFailure(error, nameof(ImportAsync));
                        Dispatcher.UIThread.Invoke(() => task.TaskList.Add(row));
                    }

                    async Task CompressAsync(TransferItem item, Mod mod)
                    {
                        if (!compress || item.Type == ModType.engine) return;
                        report(new("Compressing " + item.Name));
                        var linkedFiles = item.Files.Where(file => file.Kind == TransferFileKind.FileLink)
                            .SelectMany(file => new[] { file.Path, file.Target! })
                            .Select(path => Path.GetFullPath(Path.Combine(mod.fullPath, path))).ToHashSet(Knossos.LibraryPathComparer);
                        var row = new TaskItemViewModel();
                        await Dispatcher.UIThread.InvokeAsync(() => task.TaskList.Add(row));
                        var result = await row.CompressModAsync(mod, cancellation, isSubTask: true, onlyIfNeeded: false, preservedFiles: linkedFiles);
                        cancellation.Token.ThrowIfCancellationRequested();
                        if (result) await Dispatcher.UIThread.InvokeAsync(() => task.TaskList.Remove(row));
                        else errors++;
                    }
                }, cancellation.Token), result => result, false, operation);
        }
        catch (Exception ex) { NotifyFailure("Import", ex); }
    }

    private static async Task<LibraryImportRequest?> PrepareNetworkImportAsync(TopLevel top, IReadOnlyList<string> libraries, Mod? target)
    {
        using var model = new LibraryNetworkViewModel(target);
        var view = new LibraryNetworkView { DataContext = model };
        await view.ShowDialog<LibraryNetworkView>(top as Window);
        return view.DialogResult is LibraryNetworkTransfer transfer
            ? await PrepareImportAsync(top, null, libraries, target, transfer) : null;
    }

    private static async Task<LibraryImportRequest?> PrepareImportAsync(TopLevel top, Uri? url, IReadOnlyList<string> libraries,
        Mod? target, LibraryNetworkTransfer? network = null)
    {
        IReadOnlyList<IStorageFile> files = [];
        LibraryImportRequest? request = null;
        try
        {
            if (url == null && network == null)
            {
                files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = target == null ? "Choose library exports" : "Choose DLC exports",
                    AllowMultiple = true,
                    FileTypeFilter = [new("Knossos library exports") { Patterns = ["*.kne", "*.kne.lz4", "*.kne.xz"], MimeTypes = ["application/octet-stream", "application/x-lz4", "application/x-xz", "application/x-tar"] }, FilePickerFileTypes.All]
                });
                if (files.Count == 0) return null;
            }

            var defaultLibrary = Knossos.GetLibraryForPath(target?.fullPath) ?? libraries[0];
            var model = new LibraryImportViewModel(libraries, defaultLibrary);
            var view = new LibraryImportView { DataContext = model, Title = target == null ? "Import library content" : "Import DLCs for " + target.title };
            using var preview = new CancellationTokenSource();
            var showing = view.ShowDialog<LibraryImportView>(top as Window);
            var reading = ReadPreviewsAsync(files, url, network, model, target, preview.Token);
            try { await showing; }
            finally
            {
                preview.Cancel();
                await reading;
            }
            if (view.DialogResult is true) request = new LibraryImportRequest(model, files, network);
            return request;
        }
        finally
        {
            if (request == null)
                foreach (var file in files) file.Dispose();
        }
    }

    internal static Action<LibraryTransferProgress> CreateProgressReporter(TaskItemViewModel task)
    {
        string? lastActivity = null;
        long updatedAt = 0;
        return update =>
        {
            if (update.Activity == lastActivity && Stopwatch.GetElapsedTime(updatedAt) < TimeSpan.FromMilliseconds(150)) return;
            lastActivity = update.Activity;
            updatedAt = Stopwatch.GetTimestamp();
            task.PostProgress(() =>
            {
                task.ProgressBarMax = 100;
                task.ProgressIsIndeterminate = update.TotalBytes is not > 0;
                task.ShowProgressText = !task.ProgressIsIndeterminate;
                task.ProgressCurrent = update.TotalBytes is > 0 ? (float)Math.Min(100, 100.0 * update.BytesProcessed / update.TotalBytes.Value) : 0;
                var activity = update.Activity;
                if (update.TotalBytes is > 0)
                    activity += $" · {KnUtils.FormatBytes(update.BytesProcessed)} / {KnUtils.FormatBytes(update.TotalBytes.Value)}";
                else if (update.BytesProcessed > 0)
                    activity += $" · {KnUtils.FormatBytes(update.BytesProcessed)} processed";
                task.Info = activity;
            });
        };
    }

    private static async Task SetCompletedProgressAsync(TaskItemViewModel task, string message) =>
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            task.ProgressIsIndeterminate = false;
            task.ProgressCurrent = task.ProgressBarMax;
            task.Info = message;
        }, DispatcherPriority.Background);

    private static Task ReadPreviewsAsync(IReadOnlyList<IStorageFile> files, Uri? url, LibraryNetworkTransfer? network,
        LibraryImportViewModel model, Mod? target, CancellationToken token) =>
        Task.Run(async () =>
        {
            var sources = new List<LibraryImportSource>();
            var errors = new List<string>();
            try
            {
                if (url != null) await ReadAsync("Remote archive", () => LibraryImportSource.ReadRemoteAsync(url, token));
                if (network != null) await ReadAsync("Knossos Network", () => network.PreviewAsync(token));
                foreach (var file in files)
                {
                    token.ThrowIfCancellationRequested();
                    await ReadAsync(file.Name, () => LibraryImportSource.ReadAsync(file.Name, file.OpenReadAsync, token));
                }
                await Dispatcher.UIThread.InvokeAsync(() => { if (!token.IsCancellationRequested) model.Load(sources, errors, target); });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }

            async Task ReadAsync(string name, Func<Task<LibraryImportSource>> open)
            {
                try { sources.Add(await open()); }
                catch (Exception ex)
                {
                    token.ThrowIfCancellationRequested();
                    Log.Add(Log.LogSeverity.Warning, nameof(ReadPreviewsAsync), ex);
                    errors.Add($"{name}: {TaskError.Describe(ex)}");
                }
            }
        });

    private static async Task RegisterAsync(TransferItem item, Mod mod)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var build = item.Type == ModType.engine ? new FsoBuild(mod) : null;
            if (build != null) Knossos.AddBuild(build);
            else Knossos.AddMod(mod);

            try
            {
                if (build != null) FsoBuildsViewModel.Instance?.AddBuildToUi(build);
                else if (item.Type != ModType.dlc)
                {
                    MainViewModel.Instance?.NebulaModsView?.RemoveMod(mod.id);
                    MainViewModel.Instance?.AddInstalledMod(mod);
                }
                if (mod.devMode)
                {
                    MainViewModel.Instance?.AddDevMod(mod);
                    DeveloperModsViewModel.Instance?.UpdateVersionManager(mod.id);
                }
                MainViewModel.Instance?.RunModStatusChecks();
            }
            catch (Exception ex) { Log.Add(Log.LogSeverity.Error, nameof(RegisterAsync), ex); }
        });
    }

    private static void TryMarkReadOnly(string destination)
    {
        try { File.SetAttributes(destination, File.GetAttributes(destination) | FileAttributes.ReadOnly); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Add(Log.LogSeverity.Warning, nameof(TryMarkReadOnly), ex);
        }
    }

    private static void PublishExport(string temporary, string destination)
    {
        FileAttributes? previous = null;
        try
        {
            if (OperatingSystem.IsWindows() && File.Exists(destination))
            {
                var attributes = File.GetAttributes(destination);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(destination, attributes & ~FileAttributes.ReadOnly);
                    previous = attributes;
                }
            }
            File.Move(temporary, destination, overwrite: true);
        }
        catch
        {
            if (previous.HasValue) TryMarkReadOnly(destination);
            throw;
        }
    }

    private static void NotifyFailure(string action, Exception error)
    {
        Log.Add(Log.LogSeverity.Error, nameof(LibraryTransferWorkflow), error);
        MessageBox.Notify(KnUtils.GetActiveWindow(), error.Message, action + " unavailable");
    }
}
