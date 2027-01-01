using Avalonia.Threading;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Tasks;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using VP.NET;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        public async Task<bool> DecompressMod(Mod mod, CancellationTokenSource? cancelSource = null, bool onlyIfNeeded = false)
        {
            using var ownedCancellation = cancelSource == null ? new CancellationTokenSource() : null;
            try
            {
                if (!TaskIsSet)
                {
                    TaskIsSet = true;
                    CancelButtonVisible = true;
                    Name = (mod.type == ModType.dlc ? "Decompressing DLC: " : "Decompressing mod: ") + mod.title + " " + mod.version;
                    ShowProgressText = false;
                    ProgressBarMin = 0;
                    ProgressCurrent = 0;

                    cancellationTokenSource = cancelSource ?? ownedCancellation!;

                    mod = (mod.type == ModType.dlc ? Knossos.GetInstalledDlc(mod.id, mod.version) :
                        Knossos.GetInstalledMod(mod.id, mod.version)) ?? mod;
                    mod.modSettings.Load(mod.fullPath);
                    if (onlyIfNeeded)
                    {
                        var needsDecompression = await Task.Run(() => InstalledModFile.NeedsCompressionChange(mod, false, cancellationTokenSource.Token));
                        if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                        if (!needsDecompression)
                        {
                            Info = "Already decompressed";
                            CompleteTaskSuccess();
                            return true;
                        }
                    }

                    Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.DecompressMod()", "Starting to decompress Mod: " + mod.title);

                    if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                    var vpcFiles = Directory.EnumerateFiles(mod.fullPath, "*.vpc", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, MatchCasing = MatchCasing.CaseInsensitive })
                        .ToHashSet(Knossos.LibraryPathComparer);
                    ProgressBarMax = vpcFiles.Count + 1;

                    //Loose Files Compression
                    if (Directory.Exists(mod.fullPath + Path.DirectorySeparatorChar + "data") || mod.devMode)
                    {
                        var searchDir = mod.devMode ? mod.fullPath : mod.fullPath + Path.DirectorySeparatorChar + "data";
                        var allFilesInDataFolder = Directory.EnumerateFiles(searchDir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).ToList();
                        int skipped = 0;
                        //Filter
                        foreach (var fileInData in allFilesInDataFolder.ToList())
                        {
                            var file = new FileInfo(fileInData);

                            if (file.IsReadOnly || file.Extension.ToLower() != ".lz41")
                            {
                                if (file.Extension.Equals(".vpc", StringComparison.OrdinalIgnoreCase) && vpcFiles.Add(fileInData))
                                {
                                    ProgressBarMax++;
                                }

                                allFilesInDataFolder.Remove(fileInData);
                                skipped++;
                            }
                        }
                        //Process
                        var fileTask = new TaskItemViewModel();
                        await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, fileTask));
                        Info = "Tasks: " + ProgressCurrent + "/" + ProgressBarMax;
                        var result = await fileTask.DecompressLosseFiles(allFilesInDataFolder, skipped, cancellationTokenSource);
                        if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                        if (!result) throw new IOException(fileTask.Info);
                    }
                    ProgressCurrent++;
                    Info = "Tasks: " + ProgressCurrent + "/" + ProgressBarMax;

                    foreach (var file in vpcFiles)
                    {
                        if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                        var vpTask = new TaskItemViewModel();
                        await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, vpTask));
                        var result = await vpTask.DecompressVP(new FileInfo(file), cancellationTokenSource);
                        if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                        if (!result) throw new IOException(Path.GetFileName(file) + ": " + vpTask.Info);
                        ProgressCurrent++;
                        Info = "Tasks: " + ProgressCurrent + "/" + ProgressBarMax;
                    }

                    if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();

                    //Update settings json
                    mod.modSettings.Load(mod.fullPath);
                    var wasCompressed = mod.modSettings.isCompressed;
                    mod.modSettings.isCompressed = false;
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
                return CompleteTaskFailure(ex, nameof(DecompressMod));
            }
            finally
            {
                CancelButtonVisible = false;
            }
        }
    }
}
