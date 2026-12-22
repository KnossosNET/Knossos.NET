using Avalonia.Threading;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Tasks;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Threading;
using System.Linq;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        public async Task<bool> CreateModVersion(Mod oldMod, string newVersion, CancellationTokenSource? cancelSource = null)
        {
            using var ownedCancellation = cancelSource == null ? new CancellationTokenSource() : null;
            string? incompleteFolder = null;
            try
            {
                if (!TaskIsSet)
                {
                    TaskIsSet = true;
                    ProgressBarMax = 1;
                    ProgressCurrent = 0;
                    ShowProgressText = false;
                    CancelButtonVisible = true;
                    Name = "Creating Mod Version: " + oldMod.title + " " + newVersion;
                    var currentDir = new DirectoryInfo(oldMod.fullPath);
                    var parentDir = currentDir.Parent;
                    var newDir = parentDir!.FullName + Path.DirectorySeparatorChar + oldMod.id + "-" + newVersion;

                    cancellationTokenSource = cancelSource ?? ownedCancellation!;
                    Info = "In Queue";
                    if (!await WaitForQueueAsync(cancellationTokenSource.Token)) return CompleteTaskCancellation();

                    ProgressBarMax = Directory.GetFiles(currentDir.FullName, "*", SearchOption.AllDirectories).Length;

                    if (Directory.Exists(newDir) || File.Exists(newDir))
                        throw new IOException("The destination version already exists: " + newDir);
                    Directory.CreateDirectory(newDir);
                    incompleteFolder = newDir;

                    using (StreamWriter writer = new StreamWriter(newDir + Path.DirectorySeparatorChar + "knossos_net_download.token"))
                    {
                        writer.WriteLine("Warning: This token indicates an incomplete folder copy. If this token is present on the next KnossosNET startup this folder WILL BE DELETED.");
                    }

                    var copied = await KnUtils.CopyDirectoryAsync(
                        currentDir.FullName, 
                        newDir, 
                        true, 
                        cancellationTokenSource, 
                        copyCallback,
                        Knossos.globalSettings.skipExtensionsModFilecopy != null && Knossos.globalSettings.skipExtensionsModFilecopy.Any() ? Knossos.globalSettings.skipExtensionsModFilecopy.ToArray() : null);

                    if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                    if (!copied) throw new IOException("Could not copy the files for the new version.");

                    var newMod = new Mod(newDir, oldMod.id + "-" + newVersion);
                    newMod.version = newVersion;
                    if (!newMod.TrySaveJson()) throw new IOException("Could not save the new version metadata.");
                    File.Delete(newDir + Path.DirectorySeparatorChar + "knossos_net_download.token");
                    incompleteFolder = null;

                    if (newMod.type == ModType.engine)
                    {
                        var build = new FsoBuild(newMod);
                        await Dispatcher.UIThread.InvokeAsync(() => Knossos.AddBuild(build));
                        await Dispatcher.UIThread.InvokeAsync(() => FsoBuildsViewModel.Instance!.AddBuildToUi(build));
                    }
                    else
                    {
                        await Dispatcher.UIThread.InvokeAsync(() => Knossos.AddMod(newMod));
                        if (newMod.type != ModType.dlc)
                            await Dispatcher.UIThread.InvokeAsync(() => MainViewModel.Instance!.AddInstalledMod(newMod));

                    }
                    await Dispatcher.UIThread.InvokeAsync(() => MainViewModel.Instance!.AddDevMod(newMod));

                    Info = "";
                    CompleteTaskSuccess();
                    ProgressCurrent = ProgressBarMax;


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
                return CompleteTaskFailure(ex, nameof(CreateModVersion));
            }
            finally
            {
                CancelButtonVisible = false;
                if (incompleteFolder != null) ModLibraryMove.CleanTemporaryDirectory(incompleteFolder);
            }
        }
    }
}
