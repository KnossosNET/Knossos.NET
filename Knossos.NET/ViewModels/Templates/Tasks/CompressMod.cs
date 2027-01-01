using Avalonia.Threading;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Tasks;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using VP.NET;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        public Task<bool> CompressMod(Mod mod, CancellationTokenSource? cancelSource = null, bool isSubTask = false, bool onlyIfNeeded = false)
            => CompressModAsync(mod, cancelSource, isSubTask, onlyIfNeeded, preservedFiles: null);

        internal async Task<bool> CompressModAsync(Mod mod, CancellationTokenSource? cancelSource, bool isSubTask, bool onlyIfNeeded,
            IReadOnlySet<string>? preservedFiles)
        {
            using var ownedCancellation = cancelSource == null ? new CancellationTokenSource() : null;
            try
            {
                if (!TaskIsSet)
                {
                    TaskIsSet = true;
                    if (!isSubTask)
                    {
                        CancelButtonVisible = true;
                        Name = (mod.type == ModType.dlc ? "Compressing DLC: " : "Compressing mod: ") + mod.title + " " + mod.version;
                    }
                    else
                    {
                        Name = mod.type == ModType.dlc ? "Compressing DLC" : "Compressing mod";
                    }

                    ShowProgressText = false;
                    ProgressBarMin = 0;
                    ProgressCurrent = 0;

                    cancellationTokenSource = cancelSource ?? ownedCancellation!;

                    if (!isSubTask)
                    {
                        mod = (mod.type == ModType.dlc ? Knossos.GetInstalledDlc(mod.id, mod.version) :
                            Knossos.GetInstalledMod(mod.id, mod.version)) ?? mod;
                        mod.modSettings.Load(mod.fullPath);
                        if (onlyIfNeeded)
                        {
                            var needsCompression = await Task.Run(() => InstalledModFile.NeedsCompressionChange(mod, true, cancellationTokenSource.Token));
                            if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                            if (!needsCompression)
                            {
                                Info = "Already compressed";
                                CompleteTaskSuccess();
                                return true;
                            }
                        }
                    }

                    Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.CompressMod()", "Starting to compress Mod: " + mod.title);

                    if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                    var vpFiles = Directory.EnumerateFiles(mod.fullPath, "*.vp", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, MatchCasing = MatchCasing.CaseInsensitive })
                        .Where(CanRenameFile).ToHashSet(Knossos.LibraryPathComparer);
                    ProgressBarMax = vpFiles.Count + 1;

                    //Loose Files Compression
                    var dataFolder = new DirectoryInfo(Path.Combine(mod.fullPath, "data"));
                    if (mod.devMode || dataFolder.Exists && (dataFolder.Attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        var searchDir = mod.devMode ? mod.fullPath : dataFolder.FullName;
                        var files = new FileSystemEnumerable<string>(searchDir, (ref FileSystemEntry entry) => entry.ToFullPath(),
                            new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
                        {
                            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory,
                            // Launcher metadata stays in its original format in every package.
                            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                                !entry.FileName.Equals("launcher", StringComparison.OrdinalIgnoreCase) ||
                                !Path.GetFileName(entry.Directory).Equals("data", StringComparison.OrdinalIgnoreCase)
                        };
                        var looseFiles = new List<string>();
                        int skipped = 0;
                        foreach (var fileInData in files.Where(CanRenameFile))
                        {
                            if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                            var file = new FileInfo(fileInData);
                            var extension = file.Extension.ToLowerInvariant();

                            if (file.IsReadOnly || file.Length < VPCompression.MinimumSize ||
                                VPCompression.ExtensionIgnoreList.Contains(extension) || extension == ".lz41")
                            {
                                if (!file.IsReadOnly && extension == ".vp" && vpFiles.Add(fileInData))
                                    ProgressBarMax++;
                                skipped++;
                            }
                            else
                            {
                                looseFiles.Add(fileInData);
                            }
                        }
                        //Process
                        var fileTask = new TaskItemViewModel();
                        await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, fileTask));
                        Info = "Tasks: " + ProgressCurrent + "/" + ProgressBarMax;
                        var result = await fileTask.CompressLosseFiles(looseFiles, skipped, cancellationTokenSource);
                        if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                        if (!result) throw new IOException(fileTask.Info);
                    }
                    ProgressCurrent++;
                    Info = "Tasks: " + ProgressCurrent + "/" + ProgressBarMax;

                    foreach (var file in vpFiles)
                    {
                        if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                        var vpTask = new TaskItemViewModel();
                        await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, vpTask));
                        var result = await vpTask.CompressVP(new FileInfo(file), cancellationTokenSource);
                        if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                        if (!result) throw new IOException(Path.GetFileName(file) + ": " + vpTask.Info);
                        ProgressCurrent++;
                        Info = "Tasks: " + ProgressCurrent + "/" + ProgressBarMax;
                    }

                    if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();

                    //Update settings json
                    mod.modSettings.Load(mod.fullPath);
                    var wasCompressed = mod.modSettings.isCompressed;
                    mod.modSettings.isCompressed = true;
                    if (!mod.modSettings.TrySave())
                    {
                        mod.modSettings.isCompressed = wasCompressed;
                        throw new IOException("Could not save the mod compression settings.");
                    }

                    CompleteTaskSuccess();
                    ProgressCurrent = ProgressBarMax;
                    Info = string.Empty;
                    CancelButtonVisible = false;

                    return true;
                }
                else
                {
                    throw new Exception("The task is already set, it cant be changed or re-assigned.");
                }
            }
            catch (OperationCanceledException) when (cancellationTokenSource?.IsCancellationRequested == true)
            {
                return CompleteTaskCancellation();
            }
            catch (Exception ex)
            {
                return CompleteTaskFailure(ex, nameof(CompressMod));
            }
            finally
            {
                CancelButtonVisible = false;
            }

            bool CanRenameFile(string file) => preservedFiles == null ||
                !preservedFiles.Contains(file) && !preservedFiles.Contains(InstalledModFile.CompressedPath(file));
        }
    }
}
