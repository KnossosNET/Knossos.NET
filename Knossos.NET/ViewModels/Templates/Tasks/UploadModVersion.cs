using Avalonia.Threading;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Tasks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        public async Task<bool> UploadModVersion(Mod mod, bool isNewMod, bool metaOnly, CancellationTokenSource? cancelSource = null, int parallelCompression = 1, int parallelUploads = 1, List<DevModAdvancedUploadData>? advData = null)
        {
            using var ownedCancellation = cancelSource == null ? new CancellationTokenSource() : null;
            try
            {
                if (!TaskIsSet)
                {
                    TaskIsSet = true;
                    ProgressBarMax = 5;
                    ProgressCurrent = 0;
                    ShowProgressText = false;
                    CancelButtonVisible = true;
                    IsTextTask = false;
                    IsFileDownloadTask = false;
                    Name = "Uploading " + mod.ToString();

                    cancellationTokenSource = cancelSource ?? ownedCancellation!;

                    var cancellation = cancellationTokenSource.Token;
                    // Capture existing local manifests before Advanced upload substitutes packages.
                    var localArchives = advData?.Any(package => !package.Upload) == true
                        ? UploadArchiveSizes.FindLocalArchives(mod) : null;
                    //If we are doing only meta skip to the end
                    if (!metaOnly)
                    {
                        ProgressBarMax += mod.packages.Count() * 2;

                        if (isNewMod)
                        {
                            Info = "Create Mod";
                            if (cancellation.IsCancellationRequested) return CompleteTaskCancellation();
                            var create = new TaskItemViewModel();
                            await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, create));
                            var created = await create.CreateModNebula(mod, cancellationTokenSource);
                            if (!CheckChildResult(created, create, cancellation)) return CompleteTaskCancellation();
                        }

                        ProgressCurrent++;

                        if (cancellation.IsCancellationRequested) return CompleteTaskCancellation();

                        //At this point the mod id exist and we should have write access

                        /*
                            UPLOAD PROCESS:
                            1) Do pre_flight API call, im guessing that if the mod version is already uploaded Nebula will report that here somehow. YES: "duplicated version"
                            2) Upload mod tile image(check if already uploaded), get checksum and import it on modjson.
                            3) Upload banner image and screenshots(check if already uploaded), get checksum and import it on modjson.
                            4) If package = vp create a vp in mod\kn_upload\vps\{ packagename}.vp(No Compression)
                            5) Pack each package folder or VP into kn_upload/{packagename}.tar.xz and verify the archive
                            6) Wipe and re - generate data in package.files and filelist. "files" is for the 7z file we are uploading to nebula. "filelist" is for all files inside the package folder(folder or vp)
                            7) Use multipartuploader to upload all packages(will auto-skip if already uploaded)
                            8) Api Call to "mod/release" with the mod meta(full json)
                        */

                        //Preflight check
                        Info = "PreFlight Check";
                        var preflightTask = new TaskItemViewModel();
                        await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, preflightTask));
                        var preFlightCheck = await preflightTask.PreFlightCheck(mod, cancellationTokenSource);

                        ProgressCurrent++;

                        if (!CheckChildResult(preFlightCheck is "ok" or "duplicated version", preflightTask, cancellation))
                            return CompleteTaskCancellation();
                        if (preFlightCheck == "ok")
                        {
                            //We are good. Im leaving image upload for meta stage
                            Info = "Prepare Packages";
                            Directory.CreateDirectory(mod.fullPath + Path.DirectorySeparatorChar + "kn_upload");
                            var compressionThreads = Knossos.globalSettings.XzCompressionThreads;
                            //Prepare packages, update data on mod
                            var preparation = Parallel.ForEachAsync(mod.packages, new ParallelOptions { MaxDegreeOfParallelism = parallelCompression, CancellationToken = cancellation }, async (pkg, token) =>
                            {
                                if (token.IsCancellationRequested) return;
                                bool skipPkg = false;
                                //We should skip this?
                                if (advData != null)
                                {
                                    var advDataPkg = advData.FirstOrDefault(p => p.packageInNebula != null && p.packageInNebula!.name == pkg.name);
                                    if (advDataPkg != null && !advDataPkg.Upload)
                                    {
                                        var uploadedPkg = advDataPkg.packageInNebula;
                                        if (uploadedPkg != null)
                                        {
                                            pkg.notes = uploadedPkg.notes;
                                            pkg.isVp = uploadedPkg.isVp;
                                            pkg.status = uploadedPkg.status;
                                            pkg.filelist = uploadedPkg.filelist;
                                            pkg.files = uploadedPkg.files?.Select(file => new ModFile
                                            {
                                                filename = file.filename,
                                                dest = file.dest,
                                                checksum = file.checksum,
                                                filesize = file.filesize,
                                                extractedsize = file.extractedsize
                                            }).ToArray();
                                            pkg.dependencies = uploadedPkg.dependencies;
                                            pkg.environment = uploadedPkg.environment;
                                            pkg.executables = uploadedPkg.executables;
                                            pkg.folder = uploadedPkg.folder;
                                            pkg.checkNotes = uploadedPkg.checkNotes;
                                            skipPkg = true;
                                            Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.UploadModVersion()", "Skipping package preparation for :" + pkg.name + ". Data was loaded from Nebula.");
                                        }
                                    }
                                }
                                if (!skipPkg)
                                {
                                    if (mod.type != ModType.mod && mod.type != ModType.tc && mod.type != ModType.dlc)
                                        pkg.isVp = false;
                                    var newTask = new TaskItemViewModel();
                                    await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, newTask));
                                    var prepared = await newTask.PrepareModPkg(pkg, mod.fullPath, compressionThreads, cancellationTokenSource);
                                    if (!CheckChildResult(prepared, newTask, token)) return;
                                }
                                ProgressCurrent++;
                            });
                            if (!await WaitForTaskCompletionAsync(preparation, cancellation)) return CompleteTaskCancellation();

                            Info = "Upload Packages";
                            //Upload Packages
                            var uploads = Parallel.ForEachAsync(mod.packages, new ParallelOptions { MaxDegreeOfParallelism = parallelUploads, CancellationToken = cancellation }, async (pkg, token) =>
                            {
                                if (token.IsCancellationRequested) return;
                                bool skipPkg = false;
                                //We should skip this?
                                if (advData != null)
                                {
                                    var advDataPkg = advData.FirstOrDefault(p => p.packageInNebula != null && p.packageInNebula!.name == pkg.name);
                                    if (advDataPkg != null && !advDataPkg.Upload)
                                    {
                                        var uploadedPkg = advDataPkg.packageInNebula;
                                        if (uploadedPkg != null)
                                        {
                                            skipPkg = true;
                                            Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.UploadModVersion()", "Skipping package upload for :" + pkg.name + ". Used the one in Nebula instead, file hash: " + advDataPkg.CustomHash);
                                        }
                                    }
                                }
                                if (!skipPkg)
                                {
                                    var newTask = new TaskItemViewModel();
                                    await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, newTask));
                                    var uploaded = await newTask.UploadModPkg(pkg, mod.fullPath, cancellationTokenSource);
                                    if (!CheckChildResult(uploaded, newTask, token)) return;
                                }
                                ProgressCurrent++;
                            });
                            if (!await WaitForTaskCompletionAsync(uploads, cancellation)) return CompleteTaskCancellation();
                        }
                        else
                        {
                            if (preFlightCheck == "duplicated version")
                            {
                                ProgressBarMax -= mod.packages.Count() * 2;
                                metaOnly = true;
                            }
                        }
                    }
                    else
                    {
                        ProgressBarMax--;
                    }

                    if (cancellation.IsCancellationRequested) return CompleteTaskCancellation();

                    await UploadArchiveSizes.FillMissingAsync(mod, cancellationTokenSource.Token, localArchives);
                    if (cancellation.IsCancellationRequested) return CompleteTaskCancellation();

                    //Meta Stage
                    Info = "Upload Images";
                    //I need to save the original data for tile, banner and screenshots in order not to override local paths
                    var origTile = mod.tile;
                    var origTileAlt = mod.tileAlt;
                    var origBanner = mod.banner;
                    var origScreenshots = mod.screenshots != null ? mod.screenshots.ToArray() : null;
                    var releaseMetadata = mod;
                    if (mod.type == ModType.dlc)
                    {
                        // The image task replaces paths with checksums. Keep those off the live editor model.
                        releaseMetadata = JsonSerializer.Deserialize<Mod>(JsonSerializer.Serialize(mod))!;
                        releaseMetadata.fullPath = mod.fullPath;
                    }

                    try
                    {
                        var imgs = new TaskItemViewModel();
                        await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, imgs));
                        var uploaded = await imgs.UploadModImages(releaseMetadata, cancellationTokenSource);
                        if (!CheckChildResult(uploaded, imgs, cancellation)) return CompleteTaskCancellation();
                        ProgressCurrent++;

                        Info = "Upload Metadata";
                        var meta = new TaskItemViewModel();
                        await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, meta));
                        var release = await meta.ReleaseMod(releaseMetadata, metaOnly, cancellationTokenSource);
                        if (!CheckChildResult(release == "ok", meta, cancellation)) return CompleteTaskCancellation();
                        ProgressCurrent++;
                    }
                    finally
                    {
                        if (ReferenceEquals(releaseMetadata, mod))
                        {
                            mod.tile = origTile;
                            mod.tileAlt = origTileAlt;
                            mod.banner = origBanner;
                            mod.screenshots = origScreenshots;
                        }
                    }
                    //mark all pkgs as enabled
                    mod.packages?.ForEach(pkg => pkg.isEnabled = true);
                    mod.SaveJson();

                    ProgressCurrent++;

                    if (!metaOnly)
                        Info = "Upload Complete!";
                    else
                        Info = "Metadata Updated!";

                    //Completed
                    mod.inNebula = true;
                    CompleteTaskSuccess();
                    ProgressCurrent = ProgressBarMax;

                    //Delete kn_upload folder?
                    if (Knossos.globalSettings.deleteUploadedFiles && Directory.Exists(mod.fullPath + Path.DirectorySeparatorChar + "kn_upload"))
                    {
                        try
                        {
                            Directory.Delete(mod.fullPath + Path.DirectorySeparatorChar + "kn_upload", true);
                        }
                        catch (Exception ex)
                        {
                            Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.UploadModVersion()", ex);
                        }
                    }

                    //Reload version editor if needed
                    if (!metaOnly)
                        DeveloperModsViewModel.Instance?.UpdateVersionManager(mod.id);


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
                return CompleteTaskFailure(ex, nameof(UploadModVersion));
            }
        }

        private static bool CheckChildResult(bool succeeded, TaskItemViewModel child, CancellationToken token)
        {
            if (token.IsCancellationRequested) return false;
            if (!succeeded) throw new IOException(child.Name + ": " + child.Info);
            return true;
        }
    }
}
