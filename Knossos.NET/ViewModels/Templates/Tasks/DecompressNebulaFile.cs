using Avalonia.Threading;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel
    {
        public async Task<bool> DecompressNebulaFile(string filepath, string? filename, string dest,
            CancellationTokenSource? cancelSource = null, bool extractFullPath = true)
        {
            using var ownedCancellation = cancelSource == null ? new CancellationTokenSource() : null;
            var cancellation = cancelSource ?? ownedCancellation!;
            var token = cancellation.Token;
            try
            {
                if (TaskIsSet) throw new InvalidOperationException("This task has already been assigned.");
                TaskIsSet = true;
                cancellationTokenSource = cancellation;
                Name = "Extracting " + filename;
                Info = string.Empty;
                ProgressBarMax = 100;
                if (token.IsCancellationRequested) return CompleteTaskCancellation();

                if (!File.Exists(filepath)) throw new FileNotFoundException("The archive could not be found.", filepath);
                if (!Directory.Exists(dest)) throw new DirectoryNotFoundException("The extraction folder is unavailable: " + dest);

                var extracted = await KnUtils.DecompressFile(filepath, dest, cancellation, extractFullPath, deCompressionCallback);
                if (token.IsCancellationRequested) return CompleteTaskCancellation();
                if (!extracted)
                    return CompleteTaskFailure("Could not extract the archive. Check the archive and available disk space.");

                ProgressCurrent = ProgressBarMax;
                CompleteTaskSuccess();
                return true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return CompleteTaskCancellation();
            }
            catch (Exception error)
            {
                return CompleteTaskFailure(error, nameof(DecompressNebulaFile));
            }
            finally
            {
                CancelButtonVisible = false;
                cancellationTokenSource = null;
            }
        }

        internal async Task<bool> ExtractChildArchiveAsync(string path, string filename, string destination, CancellationTokenSource cancellation)
        {
            var extraction = new TaskItemViewModel { Name = "Extracting " + filename };
            await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, extraction));
            var extracted = await extraction.DecompressNebulaFile(path, filename, destination, cancellation);
            if (extracted)
            {
                await Dispatcher.UIThread.InvokeAsync(() => TaskList.Remove(extraction));
                return true;
            }

            if (cancellation.IsCancellationRequested) return false;
            throw new IOException(filename + ": " + extraction.Info);
        }

    }
}
