using Avalonia.Threading;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Tasks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel
    {
        internal async Task<bool> MoveModsAsync(IReadOnlyList<Mod> requested, string library,
            CancellationTokenSource cancellation, Action<string> reportError)
        {
            var token = cancellation.Token;
            TaskIsSet = true;
            cancellationTokenSource = cancellation;
            installID = requested[0].id;
            installVersion = requested.Count == 1 ? requested[0].version : null;
            Name = requested.Count == 1 ? $"Move {requested[0]}" : $"Move all versions of {requested[0].title}";

            Tooltip = library;
            CancelButtonVisible = true;
            ProgressBarMax = requested.Count;
            Info = "In queue";
            int completed = 0;

            bool CancelMove() => CompleteTaskCancellation(completed == 0 ? "Move cancelled" : $"Move cancelled after {completed} of {requested.Count} versions");

            try
            {
                if (!await WaitForQueueAsync(token)) return CancelMove();
                var libraries = Knossos.GetLibraryPaths();
                var moves = requested.Select(mod => Knossos.GetInstalledMod(mod.id, mod.version)
                    ?? throw new IOException($"{mod} is no longer installed."))
                    .Select(mod => (Mod: mod, Destination: ModLibraryMove.GetDestination(mod, library, libraries))).ToArray();
                if (moves.Select(move => move.Destination).Distinct(Knossos.LibraryPathComparer).Count() != moves.Length)
                    throw new IOException("Multiple versions have the same destination.");

                foreach (var (mod, destination) in moves)
                {
                    if (token.IsCancellationRequested) return CancelMove();
                    Info = $"Moving version {mod.version} ({completed + 1}/{moves.Length})";
                    var progressBeforeCopy = completed;
                    var moved = await Task.Run(() => ModLibraryMove.MoveAsync(mod, library, destination, token,
                        progress => Dispatcher.UIThread.Post(() =>
                        {
                            if (completed == progressBeforeCopy)
                                ProgressCurrent = progressBeforeCopy + progress;
                        })));
                    if (!moved) return CancelMove();

                    mod.fullPath = destination + Path.DirectorySeparatorChar;
                    mod.folderName = Path.GetFileName(destination);
                    mod.modSettings.Load(mod.fullPath);
                    ProgressCurrent = ++completed;
                    MainViewModel.Instance?.InstalledModsView?.RefreshLibraryFilter();
                }

                Info = $"Moved to {library}";
                CompleteTaskSuccess();
                return true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return CancelMove();
            }
            catch (Exception ex)
            {
                var message = TaskError.Describe(ex);
                CompleteTaskFailure(completed == 0 ? message : $"Moved {completed} of {requested.Count} versions. {message}");
                Log.Add(Log.LogSeverity.Error, nameof(MoveModsAsync), ex);
                reportError(Info);
                return false;
            }
            finally
            {
                CancelButtonVisible = false;
            }
        }
    }
}
