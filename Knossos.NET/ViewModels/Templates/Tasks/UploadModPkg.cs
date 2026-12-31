using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.Classes.Tasks;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Threading;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        private async Task<bool> UploadModPkg(ModPackage pkg, string modFullPath, CancellationTokenSource? cancelSource = null)
        {
            using var ownedCancellation = cancelSource == null ? new CancellationTokenSource() : null;
            try
            {
                if (!TaskIsSet)
                {
                    TaskIsSet = true;
                    ProgressBarMax = 100;
                    ProgressCurrent = 0;
                    ShowProgressText = false;
                    CancelButtonVisible = false;
                    IsTextTask = false;
                    IsFileDownloadTask = false;
                    Name = "Uploading: " + pkg.name;

                    cancellationTokenSource = cancelSource ?? ownedCancellation!;

                    if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();

                    var archivePath = Path.Combine(modFullPath, "kn_upload", pkg.folder + NebulaPackageArchive.Extension);
                    if (!File.Exists(archivePath))
                        throw new FileNotFoundException("The prepared package archive is missing.", archivePath);

                    Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.UploadPkg()", "Uploading: " + archivePath);

                    var multi = new Nebula.MultipartUploader(archivePath, cancellationTokenSource, multiuploaderCallback);
                    if (!await multi.Upload())
                    {
                        if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                        throw new IOException("Could not upload the package archive to Nebula.");
                    }
                    await Task.Delay(300);
                    //Info = "OK";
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
                return CompleteTaskFailure(ex, nameof(UploadModPkg));
            }
        }
    }
}
