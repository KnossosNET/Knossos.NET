using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using System;
using System.Threading.Tasks;
using System.Threading;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        private async Task<string> PreFlightCheck(Mod mod, CancellationTokenSource? cancelSource = null)
        {
            using var ownedCancellation = cancelSource == null ? new CancellationTokenSource() : null;
            try
            {
                if (!TaskIsSet)
                {
                    TaskIsSet = true;
                    ProgressBarMax = 0;
                    ProgressCurrent = 0;
                    ShowProgressText = false;
                    CancelButtonVisible = false;
                    IsTextTask = false;
                    IsFileDownloadTask = false;
                    Name = "Pre-flight Check";

                    cancellationTokenSource = cancelSource ?? ownedCancellation!;

                    if (cancellationTokenSource.IsCancellationRequested)
                    {
                        CompleteTaskCancellation();
                        return "fail";
                    }

                    var cleanMod = new Mod();
                    cleanMod.id = mod.id;
                    cleanMod.title = mod.title;
                    cleanMod.type = mod.type;
                    cleanMod.parent = mod.parent;
                    cleanMod.cmdline = mod.cmdline;
                    cleanMod.description = mod.description;
                    cleanMod.version = mod.version;
                    cleanMod.firstRelease = mod.firstRelease;
                    cleanMod.lastUpdate = mod.lastUpdate;
                    cleanMod.isPrivate = mod.isPrivate;
                    cleanMod.videos = mod.videos;
                    cleanMod.packages = mod.packages;
                    cleanMod.stability = mod.stability;
                    cleanMod.releaseThread = mod.releaseThread;
                    cleanMod.tile = string.Empty;
                    cleanMod.banner = string.Empty;
                    cleanMod.screenshots = new string[0];
                    cleanMod.attachments = new string[0];

                    var result = await Nebula.PreflightCheck(cleanMod);
                    if (cancellationTokenSource.IsCancellationRequested)
                    {
                        CompleteTaskCancellation();
                        return "fail";
                    }
                    if (result == null || (result != "ok" && result.ToLower() != "duplicated version"))
                    {
                        if (result != null)
                        {
                            throw new InvalidOperationException("Preflight failed. Reason: " + result);
                        }
                        else
                        {
                            throw new InvalidOperationException("Preflight failed for unknown reasons.");
                        }
                    }
                    Info = result;
                    CompleteTaskSuccess();
                    ProgressCurrent = ProgressBarMax;
                    return result;
                }
                else
                {
                    throw new Exception("The task is already set, it cant be changed or re-assigned.");
                }
            }
            catch (OperationCanceledException) when (cancellationTokenSource?.IsCancellationRequested == true)
            {
                CompleteTaskCancellation();
                return "fail";
            }
            catch (Exception ex)
            {
                CompleteTaskFailure(ex, nameof(PreFlightCheck));
                return "fail";
            }
        }
    }
}
