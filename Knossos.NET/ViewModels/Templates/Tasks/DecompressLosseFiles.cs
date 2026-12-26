using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using VP.NET;
using System.Text;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        private async Task<bool> DecompressLosseFiles(List<string> filePaths, int alreadySkipped, CancellationTokenSource? cancelSource = null)
        {
            using var ownedCancellation = cancelSource == null ? new CancellationTokenSource() : null;
            try
            {
                if (!TaskIsSet)
                {
                    TaskIsSet = true;
                    ProgressBarMax = filePaths.Count();
                    ProgressCurrent = 0;
                    ShowProgressText = false;
                    cancellationTokenSource = cancelSource ?? ownedCancellation!;
                    CancelButtonVisible = false;
                    Name = "Decompressing loose files";

                    if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();

                    int skippedCount = alreadySkipped;
                    int decompressedCount = 0;

                    Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.DecompressLosseFiles()", "Starting to decompress loose files");

                    var decompression = Parallel.ForEachAsync(filePaths, new ParallelOptions
                    {
                        MaxDegreeOfParallelism = Knossos.globalSettings.compressionMaxParallelism,
                        CancellationToken = cancellationTokenSource.Token
                    }, (file, token) =>
                    {
                        PostProgress(() => Info = "Processing " + Path.GetFileName(file));
                        var destination = file[..^".lz41".Length];
                        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            using (var input = File.OpenRead(file))
                            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                                VPCompression.DecompressStream(input, output, CompressionHeader.LZ41, cancellationToken: token);

                            if (token.IsCancellationRequested) return ValueTask.CompletedTask;
                            File.Move(temporary, destination, overwrite: true);
                            File.Delete(file);
                            Interlocked.Increment(ref decompressedCount);
                        }
                        finally { File.Delete(temporary); }
                        ProgressCurrent++;
                        return ValueTask.CompletedTask;
                    });
                    if (!await WaitForTaskCompletionAsync(decompression, cancellationTokenSource.Token) || cancellationTokenSource.IsCancellationRequested)
                        return CompleteTaskCancellation();

                    CompleteTaskSuccess();
                    ProgressCurrent = ProgressBarMax;
                    Info = "Decompressed: " + decompressedCount + " Skipped: " + skippedCount;
                    Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.DecompressLosseFiles()", "Decompressing loose files finished: " + Info);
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
                return CompleteTaskFailure(ex, nameof(DecompressLosseFiles));
            }
        }
    }
}
