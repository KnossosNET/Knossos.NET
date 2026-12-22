using System;
using Knossos.NET.Classes.Tasks;
using System.IO;
using System.Threading.Tasks;
using System.Threading;
using VP.NET;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        private async Task<bool> ExtractVP(FileInfo vpFile, CancellationTokenSource? cancelSource = null, string? stagingRoot = null)
        {
            string? stagedOutput = null;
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
                    Name = "Extracting: " + vpFile.Name;

                    if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();

                    Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.ExtractVP()", "Starting to extractVP VP file: " + vpFile.Name);

                    if (stagingRoot != null)
                        stagedOutput = Directory.CreateDirectory(Path.Combine(stagingRoot, ".vp-" + Guid.NewGuid().ToString("N"))).FullName;
                    var destination = vpFile.Directory!.FullName;
                    await Task.Run(async () => {
                        var vp = new VPContainer();
                        await vp.LoadVP(vpFile.FullName);
                        await vp.ExtractVpAsync(stagedOutput ?? destination, extractCallback);
                    });

                    if (cancellationTokenSource.IsCancellationRequested)
                    {
                        try
                        {
                            File.Delete(vpFile.FullName);
                        }
                        catch { }
                        return CompleteTaskCancellation();
                    }
                    if (stagedOutput != null && !InstalledModFile.PublishFiles(stagedOutput, destination, cancellationTokenSource.Token))
                        return CompleteTaskCancellation();
                    File.Delete(vpFile.FullName);
                    Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.ExtractVP()", "ExtractVP VP finished: " + vpFile.Name + " Processed Files: " + ProgressBarMax);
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
                return CompleteTaskFailure(ex, nameof(ExtractVP));
            }
            finally
            {
                if (stagedOutput != null) ModLibraryMove.CleanTemporaryDirectory(stagedOutput);
            }
        }
    }
}
