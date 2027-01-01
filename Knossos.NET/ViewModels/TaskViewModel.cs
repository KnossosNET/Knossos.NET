using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Tasks;
using Knossos.NET.ViewModels.Templates.Fso;
using Knossos.NET.ViewModels.Templates.Tasks;
using Knossos.NET.Views;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels
{
    /// <summary>Owns the task list, the FIFO queue, and the lifetime of top-level work.</summary>
    public partial class TaskViewModel : ViewModelBase
    {
        public static TaskViewModel? Instance { get; private set; }
        internal ObservableCollection<TaskItemViewModel> TaskList { get; } = new();
        private readonly List<(TaskItemViewModel Item, TaskCompletionSource Turn)> queue = new();
        private readonly HashSet<TaskItemViewModel> activeTasks = new();
        private readonly HashSet<ModInstallOperation> activeOperations = new();
        private volatile bool hasBackgroundWork;

        [ObservableProperty] internal bool buttonsVisible = true;
        internal event Action? ActivityChanged;
        internal event Action<bool>? BackgroundWorkChanged;
        internal event Action<string>? ModInstallStatusChanged;

        public TaskViewModel()
        {
            Instance = this;
        }

        internal void EnqueueTask(TaskItemViewModel task)
        {
            Dispatcher.UIThread.VerifyAccess();
            var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            task.QueueTurn = turn.Task;
            queue.Add((task, turn));
            if (queue.Count == 1) turn.SetResult();
            UpdateBackgroundWork(workAdded: true);
        }

        internal IReadOnlyList<TaskItemViewModel> QueuedTasks => queue.Select(entry => entry.Item).ToArray();

        internal void CompleteQueuedTask(TaskItemViewModel task)
        {
            Dispatcher.UIThread.Invoke(() =>
            {
                var index = queue.FindIndex(entry => ReferenceEquals(entry.Item, task));
                if (index < 0) return;
                queue.RemoveAt(index);
                if (index == 0 && queue.Count != 0) queue[0].Turn.TrySetResult();
                UpdateBackgroundWork();
            });
        }

        internal async Task<T> RunTaskAsync<T>(string name, bool queued, Func<TaskItemViewModel, CancellationTokenSource, Task<T>> work,
            Func<T, bool> succeeded, T failure, ModInstallOperation? operation = null, bool canCancel = true,
            Action<TaskItemViewModel>? track = null, CancellationToken token = default, (string Id, string? Version)? install = null,
            bool showModInstallStatus = false)
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(operation?.Token ?? CancellationToken.None, token);
            var task = new TaskItemViewModel
            {
                Name = name,
                IsQueued = queued,
                CancelButtonVisible = canCancel,
                ExecutionCancellation = cancellation,
                InstallId = install?.Id,
                InstallVersion = install?.Version,
                ShowsModInstallStatus = showModInstallStatus
            };
            using var installCancellation = showModInstallStatus
                ? cancellation.Token.Register(() =>
                {
                    void Refresh()
                    {
                        if (activeTasks.Contains(task)) RefreshModInstallStatus(task);
                    }

                    if (Dispatcher.UIThread.CheckAccess()) Refresh();
                    else Dispatcher.UIThread.Post(Refresh);
                })
                : default;

            try
            {
                Dispatcher.UIThread.Invoke(() =>
                {
                    activeTasks.Add(task);
                    if (queued) EnqueueTask(task);
                    else UpdateBackgroundWork(workAdded: true);
                    TaskList.Add(task);
                    RefreshModInstallStatus(task);
                    operation?.Track(task);
                    track?.Invoke(task);
                    ActivityChanged?.Invoke();
                });

                if (queued && await task.WaitForQueueAsync(cancellation.Token))
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        task.IsQueued = false;
                        RefreshModInstallStatus(task);
                    });

                if (cancellation.IsCancellationRequested)
                {
                    task.CompleteTaskCancellation();
                    return failure;
                }

                var result = await work(task, cancellation);
                if (!task.IsFinished)
                {
                    if (succeeded(result))
                        task.CompleteTaskSuccess();
                    else if (cancellation.IsCancellationRequested)
                        task.CompleteTaskCancellation();
                    else // No exception or task-specific failure detail was provided.
                    {
                        Log.Add(Log.LogSeverity.Error, name, "The task returned a failure without reporting a reason.");
                        task.CompleteTaskFailure("The operation could not finish. See the log for details.");
                    }
                }
                return result;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                task.CompleteTaskCancellation();
                return failure;
            }
            catch (Exception error)
            {
                task.CompleteTaskFailure(error, name);
                return failure;
            }
            finally
            {
                void ReleaseTask()
                {
                    task.ExecutionCancellation = null;
                    activeTasks.Remove(task);
                    if (queued) CompleteQueuedTask(task);
                    UpdateBackgroundWork();
                    task.CancelButtonVisible = false;
                    task.CancellationPending = false;
                    RefreshModInstallStatus(task);
                    ActivityChanged?.Invoke();
                }

                try
                {
                    if (Dispatcher.UIThread.CheckAccess()) ReleaseTask();
                    else await Dispatcher.UIThread.InvokeAsync(ReleaseTask).GetTask().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    Log.Add(Log.LogSeverity.Error, nameof(RunTaskAsync), error);
                }
            }
        }

        internal void RegisterOperation(ModInstallOperation operation) => Dispatcher.UIThread.Invoke(() =>
        {
            activeOperations.Add(operation);
            UpdateBackgroundWork(workAdded: true);
        });

        internal void CompleteOperation(ModInstallOperation operation) => Dispatcher.UIThread.Invoke(() =>
        {
            activeOperations.Remove(operation);
            UpdateBackgroundWork();
        });

        public bool HasBackgroundWork => hasBackgroundWork;

        private void UpdateBackgroundWork(bool workAdded = false)
        {
            var active = activeTasks.Count != 0 || queue.Count != 0 || activeOperations.Count != 0;
            var changed = active != hasBackgroundWork;
            // A new request can recover the Android service while another request is still cleaning up.
            if (!changed && !workAdded) return;
            hasBackgroundWork = active;
            try { AndroidHelper.UpdateTaskActivity?.Invoke(active); }
            catch (Exception error) { Log.Add(Log.LogSeverity.Error, nameof(UpdateBackgroundWork), error); }
            if (changed) BackgroundWorkChanged?.Invoke(active);
        }

        public void CancelAllRunningTasks() => Dispatcher.UIThread.Invoke(() =>
        {
            foreach (var task in activeTasks.ToArray()) task.CancelTaskCommand();
            foreach (var operation in activeOperations.ToArray()) operation.Cancel();
        });

        public void CancelAllInstallTaskWithID(string id, string? version) => Dispatcher.UIThread.Invoke(() =>
        {
            foreach (var task in ModInstallTasks(id, version).ToArray())
                task.CancelTaskCommand();
        });

        internal TaskItemViewModel? GetModInstallTask(string id, string? version = null)
        {
            Dispatcher.UIThread.VerifyAccess();
            return ModInstallTasks(id, version).OrderBy(task => task.IsQueued).FirstOrDefault();
        }

        private IEnumerable<TaskItemViewModel> ModInstallTasks(string id, string? version) =>
            activeTasks.Where(task => task.ShowsModInstallStatus && task.InstallId == id &&
                (version == null || task.InstallVersion == version));

        private void RefreshModInstallStatus(TaskItemViewModel task)
        {
            if (task.ShowsModInstallStatus && task.InstallId is { } id)
            {
                try { ModInstallStatusChanged?.Invoke(id); }
                catch (Exception error) { Log.Add(Log.LogSeverity.Error, nameof(RefreshModInstallStatus), error); }
            }
        }

        public void ShowButtons(bool state) => ButtonsVisible = state;

        public bool IsSafeState() => !HasBackgroundWork;

        public void CleanCommand() => Dispatcher.UIThread.Invoke(() =>
        {
            for (int index = TaskList.Count - 1; index >= 0; index--)
            {
                if (TaskList[index].IsFinished && !activeTasks.Contains(TaskList[index]))
                    TaskList.RemoveAt(index);
            }
        });

        public async Task<bool?> AddFileDownloadTask(string url, string dest, string msg, bool showStopButton,
            string? tooltip = null, CancellationTokenSource? cancelSource = null, Action<string?>? reportETag = null)
        {
            TaskItemViewModel? download = null;
            var result = await RunTaskAsync(msg, queued: false, async (task, cancellation) =>
            {
                var downloaded = await task.DownloadFile(url, dest, msg, showStopButton, tooltip, cancellation);
                if (downloaded == true) reportETag?.Invoke(task.DownloadETag);
                return downloaded;
            }, downloaded => downloaded == true, (bool?)false, canCancel: showStopButton,
                track: task => download = task, token: cancelSource?.Token ?? CancellationToken.None);
            if (download?.IsCancelled == true) TaskItemViewModel.RequestCancellation(cancelSource);
            return result;
        }

        public Task<bool> AddFileDecompressionTask(string filePath, string destFolder, bool extractFullPath = true) =>
            RunTaskAsync("Extracting " + filePath, queued: false, (task, cancellation) =>
                task.DecompressNebulaFile(filePath, Path.GetFileName(filePath), destFolder, cancellation, extractFullPath),
                result => result, false);

        public void AddMessageTask(string msg, string? tooltip = null) => Dispatcher.UIThread.Invoke(() =>
        {
            var task = new TaskItemViewModel();
            task.ShowMsg(msg, tooltip);
            TaskList.Add(task);
        });

        public void AddDisplayUpdatesTask(List<Mod> updatedMods) => Dispatcher.UIThread.Invoke(() =>
        {
            var task = new TaskItemViewModel();
            task.DisplayUpdates(updatedMods);
            TaskList.Add(task);
        });

        public async Task<FsoBuild?> InstallBuild(FsoBuild build, FsoBuildItemViewModel? sender, Mod? modJson = null,
            List<ModPackage>? modifyPkgs = null, bool cleanupOldVersions = false, bool installInDevMode = false,
            Action<string>? reportError = null, ModInstallOperation? operation = null, string? libraryPath = null,
            IReadOnlySet<(string Name, string? Folder)>? selectedPackages = null)
        {
            if (Knossos.GetKnossosLibraryPath() == null)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    const string message = "Choose a library in Settings before installing an engine build.";
                    if (reportError != null) reportError(message);
                    else MessageBox.Notify(KnUtils.GetActiveWindow(), message, "Library required");
                });
                return null;
            }

            return await RunTaskAsync((modifyPkgs == null ? "Downloading " : "Modifying ") + build, queued: true, async (task, cancellation) =>
            {
                var result = await task.InstallBuild(build, cancellation, modJson, modifyPkgs, cleanupOldVersions,
                    installInDevMode, reportError, libraryPath, selectedPackages);
                if (result != null) await SummarizeCustomTaskAsync(task);
                return result;
            }, result => result != null, null, operation, track: task =>
            {
                if (operation != null) sender?.TrackTask(operation, task);
            }, install: (build.id, build.version));
        }

        public async void InstallMod(Mod mod, List<ModPackage>? reinstallPkgs = null, bool? manualCompress = null,
            bool cleanupOldVersions = false, bool cleanInstall = false, bool allowHardlinks = true) =>
            await InstallModAsync(mod, reinstallPkgs, manualCompress, cleanupOldVersions, cleanInstall, allowHardlinks);

        public async Task<bool> InstallModAsync(Mod mod, List<ModPackage>? reinstallPkgs = null, bool? manualCompress = null,
            bool cleanupOldVersions = false, bool cleanInstall = false, bool allowHardlinks = true, bool reinstallCurrentVersion = false,
            Action<string>? reportError = null, bool addOnly = false, ModInstallOperation? operation = null,
            IReadOnlyDictionary<string, bool>? packageActivation = null, IReadOnlyCollection<string>? removePackages = null, string? libraryPath = null)
        {
            try
            {
                if (Knossos.GetKnossosLibraryPath() == null)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        const string message = "Choose a library in Settings before installing mods.";
                        if (reportError != null) reportError(message);
                        else MessageBox.Notify(KnUtils.GetActiveWindow(), message, "Library required");
                    });
                    return false;
                }

                if (mod.type == ModType.engine)
                {
                    if (FsoBuildsViewModel.Instance != null)
                        return await FsoBuildsViewModel.Instance.InstallDependencyAsync(mod, reportError, operation);

                    return await InstallBuild(new FsoBuild(mod), null, mod, cleanupOldVersions: cleanupOldVersions,
                        reportError: reportError, operation: operation) != null;
                }

                var isDlc = mod.type == ModType.dlc;
                var initial = isDlc ? Knossos.GetInstalledDlc(mod.id, mod.version) : Knossos.GetInstalledMod(mod.id, mod.version);
                // Only packages present when the request was queued can be removed by it.
                var preserveExisting = addOnly || initial == null;
                var authorizedRemovals = !preserveExisting && reinstallPkgs == null
                    ? initial!.packages.Where(p => removePackages?.Contains(p.name) ??
                        mod.packages.Any(requested => requested.name == p.name && !requested.isSelected)).Select(p => p.name).ToArray()
                    : Array.Empty<string>();

                return await RunTaskAsync("Downloading " + mod, queued: true, async (task, cancellation) =>
                {
                    var result = await task.InstallMod(mod, cancellation, reinstallPkgs, manualCompress,
                        cleanupOldVersions, cleanInstall, allowHardlinks, reinstallCurrentVersion, reportError,
                        preserveExisting: preserveExisting, packageActivation: packageActivation,
                        authorizedRemovals: authorizedRemovals, libraryPath: libraryPath);
                    if (result) await SummarizeCustomTaskAsync(task);
                    return result;
                }, result => result, false, operation, install: (mod.id, mod.version), showModInstallStatus: !isDlc);
            }
            catch (Exception error)
            {
                Log.Add(Log.LogSeverity.Error, nameof(InstallModAsync), error);
                return false;
            }
        }

        internal Task<bool> MoveModsAsync(IReadOnlyList<Mod> mods, string library, ModInstallOperation operation, Action<string> reportError) =>
            RunTaskAsync("Moving mods", queued: true, (task, cancellation) =>
                task.MoveModsAsync(mods, library, cancellation, reportError), result => result, false, operation,
                install: mods.Count == 0 ? null : (mods[0].id, mods.Count == 1 ? mods[0].version : null));

        public Task CompressMod(Mod mod) => ChangeModCompressionAsync(mod, compress: true);
        public Task DecompressMod(Mod mod) => ChangeModCompressionAsync(mod, compress: false);

        public async Task<bool> ChangeModCompressionAsync(Mod mod, bool compress, ModInstallOperation? operation = null, bool onlyIfNeeded = false)
        {
            if (mod.type == ModType.engine) return false;

            var name = (compress ? "Compressing " : "Decompressing ") + mod;
            if (onlyIfNeeded)
            {
                var token = operation?.Token ?? CancellationToken.None;
                try
                {
                    var needsChange = await Task.Run(() => InstalledModFile.NeedsCompressionChange(mod, compress, token));
                    if (token.IsCancellationRequested) return false;
                    if (!needsChange) return true;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return false;
                }
                catch (Exception error)
                {
                    return await RunTaskAsync(name, queued: false, (_, _) => Task.FromException<bool>(error),
                        result => result, false, operation);
                }
            }

            return await RunTaskAsync(name, queued: true, async (task, cancellation) =>
            {
                if (mod.type == ModType.dlc && Knossos.GetInstalledDlc(mod.id, mod.version) != mod)
                    return task.CompleteTaskFailure("The installed DLC version is no longer available.");

                var result = compress
                    ? await task.CompressMod(mod, cancellation, onlyIfNeeded: onlyIfNeeded)
                    : await task.DecompressMod(mod, cancellation, onlyIfNeeded);
                if (result) await SummarizeCustomTaskAsync(task);
                return result;
            }, result => result, false, operation, install: (mod.id, mod.version));
        }

        public async void VerifyMod(Mod mod) => await VerifyModAsync(mod);

        public Task<bool> VerifyModAsync(Mod mod, Action<string>? reportError = null, ModInstallOperation? operation = null) =>
            mod.type == ModType.engine ? Task.FromResult(false) :
                RunTaskAsync("Verifying " + mod, queued: true, (task, cancellation) =>
                    task.VerifyMod(mod, cancellation, true, reportError, operation), result => result, false, operation,
                    install: (mod.id, mod.version));

        public async void CreateModVersion(Mod oldMod, string newVersion, Action refreshVersions)
        {
            try
            {
                await RunTaskAsync("Creating " + oldMod.id + " " + newVersion, queued: true,
                    (task, cancellation) => task.CreateModVersion(oldMod, newVersion, cancellation), result => result, false);
                await Dispatcher.UIThread.InvokeAsync(refreshVersions);
            }
            catch (Exception error)
            {
                Log.Add(Log.LogSeverity.Error, nameof(CreateModVersion), error);
            }
        }

        public async void UploadModVersion(Mod mod, bool isNewMod, bool metadataonly = false, int parallelCompression = 1,
            int parallelUploads = 1, List<DevModAdvancedUploadData>? advData = null) =>
            await RunTaskAsync("Uploading " + mod, queued: true, (task, cancellation) => task.UploadModVersion(mod,
                isNewMod, metadataonly, cancellation, parallelCompression, parallelUploads, advData), result => result, false);

        public Task<bool> DownloadTool(Tool tool, Tool? updateFrom) =>
            RunTaskAsync((updateFrom == null ? "Installing " : "Updating ") + tool.name, queued: true,
                (task, cancellation) => task.InstallTool(tool, updateFrom, cancellation), result => result, false);

        private async Task SummarizeCustomTaskAsync(TaskItemViewModel task)
        {
            if (!Knossos.inSingleTCMode) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                TaskList.Remove(task);
                AddMessageTask("Completed: " + task.Name);
            });
        }
    }
}
