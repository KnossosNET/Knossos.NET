using Avalonia.Threading;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Tasks;
using Knossos.NET.Views;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VP.NET;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        private static readonly SemaphoreSlim uploadRetryPromptLock = new(1, 1);

        private static async Task<bool> ConfirmPackageCompressionRetry(string archivePath, Exception error,
            CancellationToken token)
        {
            await uploadRetryPromptLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (token.IsCancellationRequested) return false;
                var recovery = error is InvalidDataException
                    ? "The archive failed its integrity check. Select Continue to rebuild it."
                    : "Check the available space and write permissions for this path, then select Continue to retry.";
                var result = await Dispatcher.UIThread.InvokeAsync(async () => await MessageBox.Show(
                    MainWindow.instance,
                    "The package archive could not be created or verified.\n\n" +
                    error.Message + "\n\n" +
                    recovery + "\n" +
                    archivePath,
                    "Package creation failed",
                    MessageBox.MessageBoxButtons.ContinueCancel));
                return result == MessageBox.MessageBoxResult.Continue && !token.IsCancellationRequested;
            }
            finally
            {
                uploadRetryPromptLock.Release();
            }
        }

        private async Task<bool> PrepareModPkg(ModPackage pkg, string modFullPath, int compressionThreads,
            CancellationTokenSource? cancelSource = null)
        {
            using var ownedCancellation = cancelSource == null ? new CancellationTokenSource() : null;
            var cancellation = cancelSource ?? ownedCancellation!;
            var token = cancellation.Token;
            try
            {
                if (TaskIsSet) throw new InvalidOperationException("This task has already been assigned.");
                TaskIsSet = true;
                ProgressBarMax = 0;
                ProgressCurrent = 0;
                ShowProgressText = false;
                CancelButtonVisible = false;
                IsTextTask = false;
                IsFileDownloadTask = false;
                Name = "Prepare Pkg: " + pkg.name;
                cancellationTokenSource = cancellation;
                token.ThrowIfCancellationRequested();

                if (string.IsNullOrWhiteSpace(pkg.folder)) throw new IOException("The package has no folder: " + pkg.name);
                var packageFolder = Path.Combine(modFullPath, pkg.folder);
                if (!Directory.Exists(packageFolder))
                    throw new DirectoryNotFoundException("Package folder is missing: " + packageFolder);
                if (!Directory.EnumerateFiles(packageFolder, "*", SearchOption.AllDirectories).Any())
                    throw new IOException("Package folder is empty: " + packageFolder);

                var archiveName = pkg.folder + NebulaPackageArchive.Extension;
                var uploadFolder = Path.Combine(modFullPath, "kn_upload");
                var archivePath = Path.Combine(uploadFolder, archiveName);
                IReadOnlyList<NebulaPackageArchive.Entry>? entries = null;
                NebulaPackageArchive.Result result;
                const int maxAttempts = 25;
                for (var attempt = 1; ; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (entries == null)
                        {
                            if (pkg.isVp)
                            {
                                Info = "Creating VP";
                                ProgressBarMax = 100;
                                ProgressCurrent = 0;
                                var vpName = pkg.folder + ".vp";
                                var vpPath = Path.Combine(uploadFolder, "vps", vpName);
                                Directory.CreateDirectory(Path.GetDirectoryName(vpPath)!);
                                var vp = new VPContainer();
                                vp.AddFolderToRoot(packageFolder);
                                vp.DisableCompression();
                                await vp.SaveAsAsync(vpPath, compressionCallback, cancellation);
                                entries = new[] { new NebulaPackageArchive.Entry(vpPath, vpName) };
                            }
                            else
                            {
                                entries = NebulaPackageArchive.EnumerateFolder(packageFolder).ToArray();
                            }
                        }

                        // Apply queued VP progress before resetting the bar for TAR creation.
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            Info = "Creating TAR";
                            ProgressBarMax = 100;
                            ProgressCurrent = 0;
                            ShowProgressText = true;
                        }, DispatcherPriority.Background, token);
                        result = await NebulaPackageArchive.CreateAsync(archivePath, entries, compressionThreads,
                            update => PostProgress(() =>
                            {
                                Info = update.Stage switch
                                {
                                    NebulaPackageArchive.Stage.WritingTar => "Creating TAR",
                                    NebulaPackageArchive.Stage.CompressingXz => "Compressing (.tar.xz)",
                                    _ => "Verifying package archive"
                                };
                                ProgressBarMax = update.Stage == NebulaPackageArchive.Stage.Verifying ? 0 : 100;
                                ProgressCurrent = update.Percent;
                                ShowProgressText = ProgressBarMax > 0;
                            }), token);
                        break;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        token.ThrowIfCancellationRequested();
                        Log.Add(Log.LogSeverity.Error, nameof(PrepareModPkg), error);
                        if (attempt >= maxAttempts) throw;
                        if (!await ConfirmPackageCompressionRetry(archivePath, error, token))
                        {
                            RequestCancellation(cancellation);
                            return CompleteTaskCancellation();
                        }
                    }
                }

                pkg.files = new[]
                {
                    new ModFile
                    {
                        filename = archiveName,
                        dest = "",
                        filesize = result.Size,
                        extractedsize = result.ExtractedSize,
                        checksum = new[] { "sha256", result.Sha256 }
                    }
                };
                pkg.filelist = result.Files.Select(file => new ModFilelist
                {
                    archive = archiveName,
                    filename = file.Name,
                    origName = file.Name,
                    checksum = new[] { "sha256", file.Sha256 }
                }).ToArray();
                pkg.executables ??= new List<ModExecutable>();
                pkg.dependencies ??= Array.Empty<ModDependency>();
                Info = "OK";
                CompleteTaskSuccess();
                ProgressCurrent = ProgressBarMax;
                return true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return CompleteTaskCancellation();
            }
            catch (Exception error)
            {
                return CompleteTaskFailure(error, nameof(PrepareModPkg));
            }
        }
    }
}
