using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using System;
using System.Threading.Tasks;
using System.Threading;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        private async Task<bool> CreateModNebula(Mod mod, CancellationTokenSource? cancelSource = null)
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
                    Name = "Creating mod on Nebula Database";

                    cancellationTokenSource = cancelSource ?? ownedCancellation!;

                    if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();

                    var cleanMod = new Mod();
                    cleanMod.id = mod.id;
                    cleanMod.type = mod.type;
                    cleanMod.title = mod.title;
                    cleanMod.parent = mod.parent;
                    cleanMod.tags = mod.tags;
                    cleanMod.isPrivate = true;
                    var result = await Nebula.CreateMod(cleanMod);
                    if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                    if (result == null || result != "ok")
                    {
                        if (result != null)
                        {
                            Info = "Create mod fail. Reason: " + result;
                        }
                        else
                        {
                            Info = "Create mod failed for unknown reasons.";
                        }
                        throw new InvalidOperationException(Info);
                    }
                    Info = "Done";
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
                return CompleteTaskFailure(ex, nameof(CreateModNebula));
            }
        }
    }
}
