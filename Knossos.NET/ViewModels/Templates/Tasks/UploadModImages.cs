using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        private async Task<bool> UploadModImages(Mod mod, CancellationTokenSource? cancelSource = null)
        {
            using var ownedCancellation = cancelSource == null ? new CancellationTokenSource() : null;
            try
            {
                if (!TaskIsSet)
                {
                    TaskIsSet = true;
                    ProgressBarMax = 2;
                    ProgressCurrent = 0;
                    ShowProgressText = false;
                    CancelButtonVisible = false;
                    IsTextTask = false;
                    IsFileDownloadTask = false;
                    Name = "Uploading Mod Images";

                    cancellationTokenSource = cancelSource ?? ownedCancellation!;

                    if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();

                    //Screenshots
                    if (mod.screenshots != null && mod.screenshots.Any())
                    {
                        ProgressBarMax += mod.screenshots.Length;

                        var uploadedScreenshots = new List<string>(mod.screenshots.Length);
                        var i = 1;

                        foreach (var sc in mod.screenshots)
                        {
                            Info = $"Screenshot Image {i} / {mod.screenshots.Length}";
                            ProgressCurrent++;
                            var checksum = await Nebula.UploadImage(mod.fullPath + Path.DirectorySeparatorChar + sc);
                            if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();

                            if (checksum != null)
                            {
                                uploadedScreenshots.Add(checksum);
                            }
                            else
                            {
                                Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.UploadModImages", $"Failed to upload screenshot: {sc}. Upload will be cancelled.");
                                Info = $"Failed to upload screenshot: {sc}";
                                throw new Exception($"Could not upload screenshot '{sc}'.");
                            }
                            i++;
                        }

                        mod.screenshots = uploadedScreenshots.ToArray();
                    }

                    //Tile
                    if (!string.IsNullOrEmpty(mod.tile))
                    {
                        Info = "Tile Image";
                        var checksum = await Nebula.UploadImage(mod.fullPath + Path.DirectorySeparatorChar + mod.tile);
                        if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();

                        if (checksum != null)
                        {
                            mod.tile = checksum;
                        }
                        else
                        {
                            Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.UploadModImages", "Failed to upload tile image.");
                            throw new Exception("Could not upload tile image.");
                        }
                    }
                    ProgressCurrent++;
                    if (!string.IsNullOrEmpty(mod.tileAlt))
                    {
                        // A published URL from an installed release already belongs to the mod.
                        if (Uri.TryCreate(mod.tileAlt, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                        {
                            mod.tileAlt = null;
                        }
                        else
                        {
                            ProgressBarMax++;
                            Info = "Alternate Tile Image";
                            var checksum = await Nebula.UploadImage(Path.Combine(mod.fullPath, mod.tileAlt));
                            if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                            mod.tileAlt = checksum ?? throw new IOException("Could not upload the alternate tile image.");
                            ProgressCurrent++;
                        }
                    }
                    //Banner
                    if (!string.IsNullOrEmpty(mod.banner))
                    {
                        Info = "Banner Image";
                        var checksum = await Nebula.UploadImage(mod.fullPath + Path.DirectorySeparatorChar + mod.banner);
                        if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();

                        if (checksum != null)
                        {
                            mod.banner = checksum;
                        }
                        else
                        {
                            Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.UploadModImages", "Failed to upload banner image.");
                            throw new Exception("Could not upload banner image.");
                        }
                    }
                    ProgressCurrent++;
                    Info = "All images uploaded successfully";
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
                return CompleteTaskFailure(ex, nameof(UploadModImages));
            }
        }
    }
}
