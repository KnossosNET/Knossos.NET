using System;
using System.IO;
using System.Threading.Tasks;
using System.Threading;
using VP.NET;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        private async Task<bool> CompressVP(FileInfo vpFile, CancellationTokenSource? cancelSource = null)
        {
            using var ownedCancellation = cancelSource == null ? new CancellationTokenSource() : null;
            try
            {
                if (!TaskIsSet)
                {
                    TaskIsSet = true;
                    ProgressBarMax = 1;
                    ProgressCurrent = 0;
                    ShowProgressText = false;
                    cancellationTokenSource = cancelSource ?? ownedCancellation!;
                    CancelButtonVisible = false;
                    Name = "Compressing: " + vpFile.Name;

                    if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();

                    Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.CompressVP()", "Starting to compress VP file: " + vpFile.Name);

                    var saved = await Task.Run(async () => {
                        var vp = new VPContainer();
                        await vp.LoadVP(vpFile.FullName);
                        if (cancellationTokenSource.IsCancellationRequested) return false;
                        vp.EnableCompression();
                        await vp.SaveAsAsync(vpFile.FullName + "c", compressionCallback, cancellationTokenSource);
                        return !cancellationTokenSource.IsCancellationRequested;
                    });
                    if (!saved) return CompleteTaskCancellation();

                    File.Delete(vpFile.FullName);

                    Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.CompressVP()", "Compress VP finished: " + vpFile.Name + " Processed Files: " + ProgressBarMax);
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
                return CompleteTaskFailure(ex, nameof(CompressVP));
            }
        }
    }
}
