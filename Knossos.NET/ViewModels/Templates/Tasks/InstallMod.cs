using Avalonia.Threading;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.ModProperties;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Settings;
using Knossos.NET.Classes.Tasks;
using Knossos.NET.Views;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using VP.NET;
using Avalonia.Media;
using System.Text.RegularExpressions;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        public async Task<bool> InstallMod(Mod mod, CancellationTokenSource cancelSource, List<ModPackage>? reinstallPkgs = null, bool? manualCompress = null, bool cleanupOldVersions = false, bool cleanInstall = false, bool allowHardlinks = true, bool reinstallCurrentVersion = false, Action<string>? reportError = null, bool preserveExisting = false, IReadOnlyDictionary<string, bool>? packageActivation = null, IReadOnlyCollection<string>? authorizedRemovals = null, string? libraryPath = null, Mod? settingsSource = null)
        {
            string? modPath = null;
            string? staging = null;
            string? backup = null;
            var published = false;
            var createdModDirectory = false;
            Mod? installed = null;
            Dictionary<string, bool>? developerActivation = null;
            ModReinstallBackup? reinstallBackup = null;
            using var ownedCancellation = cancelSource == null ? new CancellationTokenSource() : null;
            var cancellation = cancelSource ?? ownedCancellation!;
            var installToken = cancellation.Token;
            var isDlc = mod.type == ModType.dlc;
            Mod? FindInstalled() => isDlc ? Knossos.GetInstalledDlc(mod.id, mod.version) : Knossos.GetInstalledMod(mod.id, mod.version);
            var stageRepairFiles = cleanInstall && reinstallPkgs != null && !reinstallCurrentVersion;
            var removals = authorizedRemovals?.ToHashSet() ?? new HashSet<string>();
            var requestedPackages = mod.packages.Where(p => p.isSelected).Select(p => p.name).ToHashSet();
            bool CancelInstallation()
            {
                CompleteTaskCancellation();
                try
                {
                    if (modPath != null && createdModDirectory)
                        Directory.Delete(modPath, true);
                }
                catch { }

                return false;
            }

            bool GetActivation(ModPackage package) => preserveExisting
                ? requestedPackages.Contains(package.name) || package.isEnabled
                : packageActivation?.GetValueOrDefault(package.name, package.isEnabled) ?? package.isEnabled;

            try
            {
                if (installToken.IsCancellationRequested) return CancelInstallation();
                if (!TaskIsSet)
                {
                    TaskIsSet = true;
                    cancellationTokenSource = cancellation;
                    CancelButtonVisible = true;
                    Name = "Downloading " + mod.ToString();
                    ShowProgressText = false;
                    bool compressMod = false;

                    if (isDlc)
                    {
                        compressMod = Knossos.globalSettings.modCompression switch
                        {
                            CompressionSettings.Always => true,
                            CompressionSettings.ModSupport => manualCompress ?? true,
                            CompressionSettings.Manual => manualCompress ?? false,
                            _ => false
                        };
                    }
                    else if (!mod.devMode)
                    {
                        compressMod = manualCompress ?? false;
                        //Todo add mod fso version checking
                        if (!mod.devMode && Knossos.globalSettings.modCompression == CompressionSettings.Always)
                        {
                            compressMod = true;
                        }
                        if (!mod.devMode && Knossos.globalSettings.modCompression == CompressionSettings.ModSupport)
                        {
                            try
                            {
                                var fso = mod.GetDependency("FSO");
                                if (fso != null && (fso.version == null || SemanticVersion.Compare(SemanticVersion.GetLowerBound(fso.version) ?? "0.0.0", VPCompression.MinimumFSOVersion) > 0))
                                    compressMod = true;
                            }
                            catch (Exception ex)
                            {
                                Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.InstallMod()", ex);
                            }
                        }
                    }

                    /*
                        Check if its installed, even on install task it could have been installed by another task that was in the queue
                    */
                    installed = FindInstalled();
                    var registered = installed;
                    if (installed != null && (!reinstallCurrentVersion || ReferenceEquals(mod, registered)))
                    {
                        // Keep the request and registered object independent of the staged files.
                        mod = ModPackageCatalog.Copy(mod);
                        foreach (var package in mod.packages) package.isSelected = requestedPackages.Contains(package.name);
                    }
                    installed?.ReLoadJson();
                    if (isDlc)
                    {
                        if (installed?.devMode == true)
                            throw new InvalidOperationException("This DLC version is already present as a developer project.");
                        if (DeveloperDlc.GetCore(mod) is not { status: "required", files: not null } core)
                            throw new InvalidOperationException("The DLC release has an invalid core package.");
                        if (mod.devMode) core.folder = DeveloperDlc.Core;
                    }
                    if (preserveExisting) mod.packages.RemoveAll(p => !p.isSelected);
                    if (installed != null)
                    {
                        installed.modSettings.Load(installed.fullPath);
                        mod.modSettings = installed.modSettings;
                        mod.devMode = installed.devMode;
                        Name = "Modify " + mod.ToString();
                        compressMod = installed.modSettings.isCompressed;
                    }

                    Info = "Starting";

                    /*
                        -Parse all files we need to download
                        -Determine mod folder path and rootpack
                        -Add all "ModFile" to a new list for easy access
                        -Create all folders
                        -Create the download token on the root of the mod.
                        -Set all the data needed here, number of tasks, etc for the progress bar and info
                        -Main progress max value is calculated as follows: ( Number of files to download * 2 ) + 1
                         (Download, Decompression, Download banner/tile images)
                        -+1 task if we have to compress
                        -If the mod is installeds there is no need to download the baners and title image again so -2 to max tasks
                        -If devmode and file is a vp it needs to be decompressed +1 to max tasks
                    */

                    //Reject mod metadata with traversal sequences in path-component fields. Without this guard a
                    //malicious Nebula response (id="..\\..\\..", version="../etc"...) would poison modPath itself,
                    //causing the IsSubPath checks on file.dest / file.filename below to validate against the poisoned base.
                    if (!KnUtils.IsSafePathComponent(mod.id) ||
                        !KnUtils.IsSafePathComponent(mod.version) ||
                        (mod.parent != null && !KnUtils.IsSafePathComponent(mod.parent)))
                    {
                        throw new InvalidDataException("The mod manifest contains an invalid ID, version, or parent.");
                    }
                    foreach (var pkg in mod.packages)
                    {
                        if (pkg.folder != null && !KnUtils.IsSafePathComponent(pkg.folder))
                        {
                            throw new InvalidDataException($"Invalid package folder in the mod manifest: '{pkg.folder}'.");
                        }
                    }

                    List<ModFile> files = new List<ModFile>();
                    string modFolder = mod.id + "-" + mod.version;
                    string rootPack = string.Empty;
                    if (isDlc)
                    {
                        rootPack = DeveloperDlc.DirectoryName;
                    }
                    else if (mod.type == ModType.tc && mod.parent == null)
                    {
                        rootPack = mod.id;
                    }
                    else
                    {
                        if (mod.type == ModType.mod && mod.parent != null)
                        {
                            rootPack = mod.parent;
                        }
                        else
                        {
                            throw new InvalidDataException($"Could not determine the parent of {mod}.");
                        }
                    }

                    var targetLibrary = installed == null
                        ? libraryPath ?? Knossos.GetDefaultModLibrary(mod)
                        : Knossos.GetLibraryForPath(installed.fullPath);
                    if (targetLibrary == null || !Knossos.GetLibraryPaths().Contains(targetLibrary, Knossos.LibraryPathComparer) ||
                        !Directory.Exists(targetLibrary))
                    {
                        throw new IOException($"The library '{targetLibrary}' is unavailable. Check its connection or choose an available library.");
                    }
                    var destination = installed == null
                        ? Path.Combine(targetLibrary, rootPack, modFolder)
                        : Path.TrimEndingDirectorySeparator(installed.fullPath);
                    modPath = destination;
                    if (!Knossos.IsPathInLibrary(targetLibrary, destination))
                        throw new IOException($"The installation path '{destination}' is outside the selected library.");
                    if (installed == null && (Directory.Exists(destination) || File.Exists(destination)))
                        throw new IOException($"The installation path '{destination}' already exists.");

                    if (reinstallCurrentVersion)
                    {
                        if (installed == null || installed.devMode || mod.devMode) throw new InvalidOperationException("Clean reinstall is only available for installed normal mods.");
                        // Preserve packages added after the user's plan was prepared, including during a queued wait.
                        foreach (var pkg in installed.packages.Where(p => !removals.Contains(p.name)))
                        {
                            var requested = mod.packages.FirstOrDefault(p => p.name == pkg.name);
                            if (requested != null) requested.isSelected = true;
                            else { pkg.isSelected = true; mod.packages.Add(pkg); }
                        }
                        reinstallBackup = new ModReinstallBackup(targetLibrary, modPath, installed.fullPath);
                        reinstallPkgs = mod.packages.Where(p => p.isSelected).ToList();
                    }

                    bool ShouldInstall(ModPackage package) => (package.isSelected || mod.devMode) &&
                        (installed == null || !installed.packages.Any(p => p.name == package.name) ||
                         reinstallPkgs?.Any(p => p.name == package.name) == true);
                    bool ShouldRemove(ModPackage package) => removals.Contains(package.name) &&
                        mod.packages.Any(request => request.name == package.name);
                    bool HasMetadataUpdate() => installed != null && !preserveExisting && Mod.IsMetaUpdate(mod, installed);

                    if (installToken.IsCancellationRequested) return CancelInstallation();
                    ModLibraryMove.TreeSnapshot? installedFiles = null;
                    if (installed != null && !reinstallCurrentVersion)
                    {
                        var changesActivation = installed.devMode && installed.packages.Any(p => GetActivation(p) != p.isEnabled);
                        var removesPackages = !installed.devMode && installed.packages.Any(ShouldRemove);
                        if (!changesActivation && !removesPackages && !HasMetadataUpdate() && !mod.packages.Any(ShouldInstall))
                        {
                            Info = string.Empty;
                            CompleteTaskSuccess();
                            return true;
                        }

                        if (Knossos.LibraryPathComparer.Equals(destination, targetLibrary))
                            throw new IOException("The installed mod needs its own folder within the library to update its packages.");
                        Info = "Preparing installed files";
                        staging = Path.Combine(Path.GetDirectoryName(destination)!, ModLibraryMove.TemporaryDirectoryPrefix + Guid.NewGuid().ToString("N"));
                        modPath = Path.Combine(staging, "replacement");
                        installedFiles = await Task.Run(() => ModLibraryMove.CopyTree(destination, modPath, installToken, preferHardlinks: allowHardlinks));
                        if (installToken.IsCancellationRequested) return CancelInstallation();

                        installed = new Mod(modPath + Path.DirectorySeparatorChar, Path.GetFileName(destination));
                        if (installed.id != mod.id || installed.version != mod.version)
                            throw new IOException("The installed mod manifest does not match the requested version.");
                        if (isDlc && installed.devMode)
                            throw new InvalidOperationException("This DLC version is already present as a developer project.");
                        mod.devMode = installed.devMode;
                        mod.modSettings = installed.modSettings;
                        compressMod = installed.modSettings.isCompressed;
                    }

                    if (installed is { devMode: true }) developerActivation = installed.packages.ToDictionary(p => p.name, p => p.isEnabled);
                    bool metaUpdate = HasMetadataUpdate();
                    var catalogPackages = metaUpdate ? mod.packages.ToArray() : Array.Empty<ModPackage>();
                    if (staging != null && installed is { devMode: false })
                    {
                        foreach (var package in installed.packages.Where(ShouldRemove).ToArray())
                        {
                            var removal = new TaskItemViewModel();
                            removal.ShowMsg("Deleting pkg: " + package.name, null, Brushes.Red);
                            await Dispatcher.UIThread.InvokeAsync(() => TaskList.Add(removal));
                            foreach (var file in package.filelist ?? Array.Empty<ModFilelist>())
                            {
                                if (installToken.IsCancellationRequested) return CancelInstallation();
                                if (file.filename != null && KnUtils.IsSubPath(modPath, file.filename))
                                {
                                    var path = Path.Combine(modPath, file.filename);
                                    if (File.Exists(path)) File.Delete(path);
                                }
                            }
                            installed.packages.Remove(package);
                            mod.packages.RemoveAll(p => p.name == package.name);
                        }
                    }

                    int vPExtractionNeeded = 0;
                    mod.packages.RemoveAll(p => !ShouldInstall(p));
                    for (int i = mod.packages.Count - 1; i >= 0; i--)
                    {
                        var package = mod.packages[i];
                        if (package.files == null) continue;
                        if (mod.devMode)
                        {
                            foreach (var file in package.files)
                            {
                                file.dest = package.folder + Path.DirectorySeparatorChar + file.dest;
                                if (package.isVp) vPExtractionNeeded++;
                            }
                        }
                        files.AddRange(package.files);
                    }

                    Directory.CreateDirectory(modPath);
                    createdModDirectory = installed == null;
                    if (isDlc && mod.devMode)
                        Directory.CreateDirectory(Path.Combine(modPath, DeveloperDlc.Core, "data"));

                    foreach (var file in files)
                    {
                        if (file.dest != null && file.dest.Trim() != string.Empty)
                        {
                            if (!KnUtils.IsSubPath(modPath, file.dest))
                            {
                                Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.InstallMod()", $"Unsafe dest path in mod '{mod.id}': {file.dest}");
                                throw new InvalidOperationException("Unsafe installation destination: " + file.dest);
                            }
                            Directory.CreateDirectory(modPath + Path.DirectorySeparatorChar + file.dest);
                        }
                    }

                    ProgressBarMin = 0;
                    ProgressCurrent = 0;
                    ProgressBarMax = installed == null ? (files.Count * 2) + 1 : (files.Count * 2);
                    ProgressBarMax += vPExtractionNeeded;
                    if (compressMod)
                    {
                        ProgressBarMax += 1;
                    }
                    Info = "Tasks: 0/" + ProgressBarMax;

                    /* Do not create the token on mod updates */
                    if (installed == null)
                    {
                        try
                        {
                            File.Create(modPath + Path.DirectorySeparatorChar + "knossos_net_download.token").Close();
                        }
                        catch { }
                    }

                    if (installToken.IsCancellationRequested) return CancelInstallation();

                    //Do not load old versions if it is a clean install
                    var oldVersions = cleanInstall ? new List<Mod>() : isDlc
                        ? Knossos.GetInstalledDlcs(mod.id).Where(dlc => !dlc.devMode).ToList()
                        : Knossos.GetInstalledModList(mod.id);
                    if (reinstallCurrentVersion) oldVersions.RemoveAll(m => m.version == mod.version);
                    //Reload checksum data, because by default it is unloaded after parsing
                    foreach (var oldVer in oldVersions)
                    {
                        oldVer.ReLoadJson();
                    }
                    /*
                        -Use parallel to process this new list, the max parallelism is the max number of concurrent downloads
                        -Always check canceltask before executing something
                        -Download File -> Verify Checksum -> Extract file
                        -Increase main progress when: 
                         File starts to download, File finishes downloading, Decompression starts, Decompression ends, Image download completed
                    */
                    mod.fullPath = modPath + Path.DirectorySeparatorChar;
                    var isolateArchives = staging != null || stageRepairFiles;
                    var downloads = Parallel.ForEachAsync(files, new ParallelOptions
                    {
                        MaxDegreeOfParallelism = Knossos.globalSettings.maxConcurrentSubtasks,
                        CancellationToken = installToken
                    }, async (file, token) =>
                    {
                        using var workerCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                        if (token.IsCancellationRequested) return;

                        bool copiedFromOldVersion = false;

                        if (oldVersions.Any())
                        {
                            //Search for files in old versions
                            var copyTask = new TaskItemViewModel();
                            await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, copyTask));
                            copiedFromOldVersion = await copyTask.TryToCopyFilesFromOldVersions(mod, oldVersions, file, mod.packages.FirstOrDefault(p => p.files != null && p.files.Contains(file)), compressMod, allowHardlinks, workerCancellation);
                            if (token.IsCancellationRequested) return;
                            if (!copiedFromOldVersion)
                            {
                                await Dispatcher.UIThread.InvokeAsync(() => TaskList.Remove(copyTask));
                            }
                            else
                            {
                                await Dispatcher.UIThread.InvokeAsync(() => AdvanceTaskProgress(2));
                            }
                        }

                        if (!copiedFromOldVersion)
                        {
                            if (file.dest == null)
                            {
                                file.dest = string.Empty;
                            }
                            if (string.IsNullOrEmpty(file.filename) || !KnUtils.IsSubPath(modPath, file.filename))
                            {
                                throw new InvalidDataException($"Invalid archive name in the mod manifest: '{file.filename}'.");
                            }
                            var downloadRoot = isolateArchives ? Path.Combine(staging ?? modPath, ".archive-" + Guid.NewGuid().ToString("N")) : modPath;
                            var streamedFolder = Path.Combine(downloadRoot, ".extract-" + Guid.NewGuid().ToString("N"));
                            Directory.CreateDirectory(downloadRoot);
                            try
                            {
                                if (!KnUtils.IsSubPath(downloadRoot, file.dest)) throw new IOException("Invalid package destination.");
                                var destination = Path.Combine(downloadRoot, file.dest);
                                InstalledModFile.CreateUnlinkedDirectory(downloadRoot, destination);
                                var fileFullPath = InstalledModFile.Resolve(downloadRoot, file.filename);
                                var fileTask = new TaskItemViewModel();
                                await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, fileTask));
                                var result = await fileTask.DownloadNebulaArchive(file, fileFullPath, streamedFolder, workerCancellation);

                                if (token.IsCancellationRequested) return;

                                if (result.HasValue && result.Value)
                                {
                                    await Dispatcher.UIThread.InvokeAsync(AdvanceTaskProgress);
                                }
                                else
                                {
                                    throw new IOException(file.filename + ": " + fileTask.Info);
                                }

                                //Checksum
                                if (!fileTask.ExtractedWhileDownloading && file.checksum is { Length: >= 2 })
                                {
                                    if (file.checksum[0].Equals("sha256", StringComparison.OrdinalIgnoreCase))
                                    {
                                        var hash = await KnUtils.TryComputeFileSha256Async(fileFullPath, token);
                                        if (hash == null || token.IsCancellationRequested) return;
                                        var hashValue = Convert.ToHexString(hash);
                                        if (!hashValue.Equals(file.checksum[1], StringComparison.OrdinalIgnoreCase))
                                        {
                                            Log.Add(Log.LogSeverity.Error, nameof(InstallMod), $"Checksum mismatch for {file.filename}: expected {file.checksum[1]}, received {hashValue}.");
                                            fileTask.CompleteTaskFailure("The downloaded archive failed its checksum check.");
                                            throw new IOException(file.filename + ": " + fileTask.Info);
                                        }
                                        fileTask.Info = " Checksum OK!";
                                        await Dispatcher.UIThread.InvokeAsync(() => TaskList.Remove(fileTask));
                                    }
                                    else
                                    {
                                        Log.Add(Log.LogSeverity.Warning, "TaskItemViewModel.InstallMod()", "Cryptographic methods besides sha256 are not supported, skipping checksum check :" + file.checksum[0]);
                                    }
                                }

                                if (token.IsCancellationRequested) return;

                                if (fileTask.ExtractedWhileDownloading)
                                {
                                    if (!InstalledModFile.PublishFiles(streamedFolder, destination, token)) return;
                                    Directory.Delete(streamedFolder, recursive: true);
                                    await Dispatcher.UIThread.InvokeAsync(() => TaskList.Remove(fileTask));
                                }
                                else
                                {
                                    var extracted = await ExtractChildArchiveAsync(fileFullPath, file.filename, destination, workerCancellation);
                                    if (!extracted || token.IsCancellationRequested) return;
                                    File.Delete(fileFullPath);
                                }
                                if (isolateArchives && !InstalledModFile.PublishFiles(downloadRoot, modPath, token, removeCompressedAlternates: stageRepairFiles)) return;
                            }
                            finally
                            {
                                if (isolateArchives) Directory.Delete(downloadRoot, recursive: true);
                                else if (Directory.Exists(streamedFolder)) Directory.Delete(streamedFolder, recursive: true);
                            }
                            await Dispatcher.UIThread.InvokeAsync(AdvanceTaskProgress);
                        }

                    });
                    if (!await WaitForTaskCompletionAsync(downloads, installToken)) return CancelInstallation();
                    files.Clear();

                    //Unload the checksum data we loaded for old versions
                    if (!isDlc)
                        foreach (var oldVer in oldVersions)
                            oldVer.ClearUnusedData();

                    /*
                        -Delete the download token.
                        -Download tile and banner images, update those file names on json, increase progress
                        -Add folder name and full path to the modJson before creating the fsobuild
                        -Set modJson installed to true before saving json
                        -Serialize json to folder
                        -Create the FsoBuild object and add it to the main list
                        -Return the same FsoObject so it can be updated on the FsoBuildView
                        -Compress Mod if we had to
                    */

                    if (installToken.IsCancellationRequested) return CancelInstallation();

                    //Download Tile image
                    if ((installed == null || metaUpdate) && Uri.TryCreate(mod.tile, UriKind.Absolute, out var tileUri))
                    {
                        InstalledModFile.CreateUnlinkedDirectory(modPath, Path.Combine(modPath, "kn_images"));
                        var imagePath = Path.Combine("kn_images", Path.GetFileName(tileUri.LocalPath));
                        using (var fs = await KnUtils.GetRemoteResourceStream(tileUri.OriginalString))
                        {
                            var tileTask = new TaskItemViewModel();
                            await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, tileTask));
                            tileTask.ShowMsg("Getting tile image", null);
                            if (fs != null)
                            {
                                var installedImage = Path.Combine(modPath, imagePath);
                                File.Delete(installedImage);
                                using (var destImg = new FileStream(installedImage, FileMode.CreateNew, FileAccess.Write))
                                {
                                    await fs.CopyToAsync(destImg);
                                    fs.Close();
                                    destImg.Close();
                                }
                                if (installed != null) installed.tile = imagePath;
                            }
                        }
                        mod.tile = imagePath;
                    }

                    if (installToken.IsCancellationRequested) return CancelInstallation();

                    //Download Banner
                    if ((installed == null || metaUpdate) && Uri.TryCreate(mod.banner, UriKind.Absolute, out var bannerUri))
                    {
                        InstalledModFile.CreateUnlinkedDirectory(modPath, Path.Combine(modPath, "kn_images"));
                        var imagePath = Path.Combine("kn_images", Path.GetFileName(bannerUri.LocalPath));
                        using (var fs = await KnUtils.GetRemoteResourceStream(bannerUri.OriginalString))
                        {
                            var bannerTask = new TaskItemViewModel();
                            await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, bannerTask));
                            bannerTask.ShowMsg("Getting banner image", null);
                            if (fs != null)
                            {
                                var installedImage = Path.Combine(modPath, imagePath);
                                File.Delete(installedImage);
                                using (var destImg = new FileStream(installedImage, FileMode.CreateNew, FileAccess.Write))
                                {
                                    await fs.CopyToAsync(destImg);
                                    fs.Close();
                                    destImg.Close();
                                }
                                if (installed != null) installed.banner = imagePath;
                            }
                        }
                        mod.banner = imagePath;
                    }

                    if (installToken.IsCancellationRequested) return CancelInstallation();

                    //Download Screenshots
                    if (mod.screenshots != null && mod.screenshots.Any() && installed == null)
                    {
                        Directory.CreateDirectory(modPath + Path.DirectorySeparatorChar + "kn_images");
                        var scList = new List<string>();
                        foreach (var sc in mod.screenshots)
                        {
                            if (installToken.IsCancellationRequested) return CancelInstallation();
                            var uri = new Uri(sc);
                            using (var fs = await KnUtils.GetRemoteResourceStream(sc))
                            {
                                var scTask = new TaskItemViewModel();
                                await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, scTask));
                                scTask.ShowMsg("Getting screenshot #" + scList.Count() + " image", null);
                                if (fs != null)
                                {
                                    using (var destImg = new FileStream(modPath + Path.DirectorySeparatorChar + "kn_images" + Path.DirectorySeparatorChar + Path.GetFileName(uri.LocalPath), FileMode.Create, FileAccess.Write))
                                    {
                                        await fs.CopyToAsync(destImg);
                                        fs.Close();
                                        destImg.Close();
                                    }
                                }
                            }
                            scList.Add("kn_images" + Path.DirectorySeparatorChar + Path.GetFileName(uri.LocalPath));
                        }
                        mod.screenshots = scList.ToArray();
                    }

                    if (installToken.IsCancellationRequested) return CancelInstallation();
                    ++ProgressCurrent;
                    Info = "Tasks: " + ProgressCurrent + "/" + ProgressBarMax;
                    mod.fullPath = modPath + Path.DirectorySeparatorChar;
                    mod.folderName = Path.GetFileName(destination);
                    mod.installed = true;
                    mod.inNebula = true;

                    if (installed == null)
                    {
                        //mark all pkgs as enabled
                        mod.packages?.ForEach(pkg => pkg.isEnabled = true);
                        if (!mod.TrySaveJson())
                            throw new IOException("Could not write the installed release metadata.");
                    }
                    else
                    {
                        if (metaUpdate)
                        {
                            installed.lastUpdate = mod.lastUpdate;
                            installed.firstRelease = mod.firstRelease;
                            installed.releaseThread = mod.releaseThread;
                            installed.title = mod.title;
                            installed.description = mod.description;
                            installed.modFlag = mod.modFlag;
                            installed.videos = mod.videos;
                            foreach (var pkg in installed.packages)
                            {
                                var other = catalogPackages.FirstOrDefault(p => p.name == pkg.name);
                                if (other != null) pkg.dependencies = other.dependencies;
                            }
                        }
                        if (reinstallCurrentVersion)
                        {
                            installed.packages = mod.packages;
                        }
                        else if (reinstallPkgs == null)
                        {
                            installed.packages.AddRange(mod.packages);
                        }
                        //mark all pkgs as enabled
                        foreach (var pkg in installed.packages)
                        {
                            pkg.isEnabled = developerActivation?.GetValueOrDefault(pkg.name, true) ?? true;
                            if (installed.devMode) pkg.isEnabled = GetActivation(pkg);
                        }
                        if (!installed.TrySaveJson())
                            throw new IOException("Could not write the installed release metadata.");
                        mod.ClearUnusedData();
                    }

                    mod.modSettings.SetInitialFilePath(mod.fullPath);

                    async Task CompressInstalledFilesAsync()
                    {
                        installToken.ThrowIfCancellationRequested();
                        var cpTask = new TaskItemViewModel();
                        await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, cpTask));
                        var compressionSucceeded = await cpTask.CompressMod(mod, cancellation, true);
                        installToken.ThrowIfCancellationRequested();
                        if (!compressionSucceeded && (isDlc || staging != null || reinstallCurrentVersion || stageRepairFiles))
                            throw new IOException("Compression did not complete. " + cpTask.Info);
                        ProgressCurrent++;
                        Info = "Tasks: " + ProgressCurrent + "/" + ProgressBarMax;
                    }

                    if (compressMod && !isDlc) await CompressInstalledFilesAsync();

                    //ExtractVPs if needed
                    if (mod.devMode)
                    {
                        var vpFiles = Directory.GetFiles(modPath, "*", new EnumerationOptions
                        {
                            RecurseSubdirectories = true,
                            AttributesToSkip = FileAttributes.ReparsePoint
                        }).Where(file => Regex.IsMatch(file.ToLowerInvariant(), @"^.+\.(vp|vpc)$"));
                        var extraction = Parallel.ForEachAsync(vpFiles, new ParallelOptions
                        {
                            MaxDegreeOfParallelism = Knossos.globalSettings.maxConcurrentSubtasks,
                            CancellationToken = installToken
                        }, async (vp, token) =>
                        {
                            if (token.IsCancellationRequested) return;
                            var extractTask = new TaskItemViewModel();
                            await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, extractTask));
                            var extractResult = await extractTask.ExtractVP(new FileInfo(vp), cancellation, staging);
                            if (extractResult)
                            {
                                await Dispatcher.UIThread.InvokeAsync(() => TaskList.Remove(extractTask));
                            }
                            else if (!token.IsCancellationRequested)
                            {
                                if (staging != null) throw new IOException(Path.GetFileName(vp) + ": " + extractTask.Info);
                            }
                            if (token.IsCancellationRequested) return;
                            await Dispatcher.UIThread.InvokeAsync(AdvanceTaskProgress);
                        });
                        if (!await WaitForTaskCompletionAsync(extraction, installToken)) return CancelInstallation();
                    }

                    // Developer DLCs need their loose files extracted before compression.
                    if (compressMod && isDlc) await CompressInstalledFilesAsync();

                    installToken.ThrowIfCancellationRequested();
                    if (installed == null && !isDlc && settingsSource != null && settingsSource.id == mod.id &&
                        settingsSource.type == mod.type && settingsSource.version != mod.version)
                    {
                        Info = "Copying settings from " + settingsSource.version;
                        var source = Knossos.GetInstalledMod(settingsSource.id, settingsSource.version) ?? settingsSource;
                        var enabledDlcs = DeveloperDlc.GetEnabledForLaunch(source);
                        var settings = source.modSettings.Copy();
                        settings.isCompressed = mod.modSettings.isCompressed;
                        settings.EnabledDlcs = enabledDlcs.Length == 0 ? null : enabledDlcs.ToDictionary(dlc => dlc.id, dlc => dlc.version);
                        settings.SetInitialFilePath(mod.fullPath);
                        if (!settings.TrySave())
                            throw new IOException("Could not save the settings copied from version " + source.version + ".");
                        mod.modSettings = settings;

                        foreach (var dlc in DeveloperDlc.GetIncompatibleSelectedDlcs(mod, enabledDlcs))
                            Log.Add(Log.LogSeverity.Information, nameof(InstallMod), $"{dlc.id} {dlc.version} is incompatible with {mod.id} {mod.version}.");
                    }

                    if (installToken.IsCancellationRequested) return CancelInstallation();
                    try
                    {
                        File.Delete(mod.fullPath + Path.DirectorySeparatorChar + "knossos_net_download.token");
                    }
                    catch { }

                    if (staging != null)
                    {
                        Info = "Finishing package changes";
                        var changedPath = await Task.Run(() => installedFiles!.FindChangedPath(installToken));
                        if (installToken.IsCancellationRequested) return CancelInstallation();
                        if (changedPath != null)
                            throw new IOException($"'{changedPath}' changed during installation. Try again after closing any applications using it.");
                        if (!ReferenceEquals(registered, FindInstalled()) ||
                            !Knossos.LibraryPathComparer.Equals(Knossos.GetLibraryForPath(destination), targetLibrary))
                            throw new IOException("The installed mod or its library changed during installation. Try again.");

                        var previousFolder = Path.Combine(staging, "previous-installation");
                        Directory.Move(destination, previousFolder);
                        backup = previousFolder;
                        try
                        {
                            Directory.Move(modPath, destination);
                            published = true;
                        }
                        catch
                        {
                            try { Directory.Move(backup, destination); }
                            catch (Exception ex)
                            {
                                throw new IOException($"Could not restore the installed mod. The previous installation is at '{backup}'.", ex);
                            }
                            throw;
                        }

                        mod.fullPath = destination + Path.DirectorySeparatorChar;
                        registered!.ReLoadJson();
                        registered.modSettings.Load(registered.fullPath);
                        mod.modSettings = registered.modSettings;
                        CancelButtonVisible = false;
                    }

                    if (metaUpdate)
                    {
                        var message = new TaskItemViewModel();
                        message.ShowMsg("Metadata was updated", null);
                        await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, message));
                    }

                    //Remove Mod card, unmark update available, re-run dependencies checks
                    if (isDlc && installed == null)
                    {
                        Knossos.AddMod(mod);
                        if (mod.devMode)
                            await Dispatcher.UIThread.InvokeAsync(() => DeveloperModsViewModel.Instance?.AddMod(mod), DispatcherPriority.Background);
                    }
                    else if (installed == null)
                    {
                        MainViewModel.Instance?.NebulaModsView?.RemoveMod(mod.id);
                        Knossos.AddMod(mod);
                        await Dispatcher.UIThread.InvokeAsync(() => MainViewModel.Instance?.AddInstalledMod(mod), DispatcherPriority.Background);
                        //We cant determine if the version we are installing is the newer one at this point, but this will determine if it is newer than anything was was installed previously, what is good enoght
                        var newer = Knossos.GetInstalledModList(mod.id)?.MaxBy(x => new SemanticVersion(x.version));
                        if (newer == mod)
                        {
                            await Dispatcher.UIThread.InvokeAsync(() => MainViewModel.Instance?.MarkAsUpdateAvailable(mod.id, false), DispatcherPriority.Background);
                        }
                        if (mod.devMode)
                        {
                            await Dispatcher.UIThread.InvokeAsync(() => MainViewModel.Instance!.AddDevMod(mod), DispatcherPriority.Background);
                            //Reload version editor if needed
                            DeveloperModsViewModel.Instance?.UpdateVersionManager(mod.id);
                        }
                        MainViewModel.Instance?.RunModStatusChecks();
                    }

                    // Clean old versions
                    if (cleanupOldVersions && !isDlc)
                    {
                        try
                        {
                            var versions = Knossos.GetInstalledModList(mod.id);
                            if (versions != null)
                            {
                                versions.Remove(mod);
                                if (versions.Any())
                                {
                                    foreach (var version in versions.ToList())
                                    {
                                        //Check if it is inferior to the one we just installed
                                        if (SemanticVersion.Compare(mod.version, version.version) >= 1)
                                        {
                                            bool inUse = ModInstallOperation.IsVersionPending(version.id, version.version);
                                            string inUseMods = inUse ? "a pending installation, " : "";
                                            foreach (var m in Knossos.GetInstalledModList(null))
                                            {
                                                if (m != null && m.id != mod.id)
                                                {
                                                    var deps = m.GetModDependencyList();
                                                    if (deps != null)
                                                    {
                                                        foreach (var dep in deps)
                                                        {
                                                            var depMod = dep.SelectMod();
                                                            if (depMod == version)
                                                            {
                                                                inUse = true;
                                                                inUseMods += m + ", ";
                                                            }
                                                        }
                                                    }
                                                }
                                            }
                                            if (inUse)
                                            {
                                                Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.InstallMod()", "Cleanup: " + version + " is in use by these mods: " + inUseMods + ". Skipping.");
                                            }
                                            else
                                            {
                                                //Safe to delete
                                                Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.InstallMod()", "Cleanup: " + version + " is not in use, deleting...");
                                                var msgtask = new TaskItemViewModel();
                                                msgtask.ShowMsg("Cleanup: Deleting " + version.version, null);
                                                await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, msgtask));
                                                //Remove the mod version from Knossos and physical files
                                                await Task.Run(() => Knossos.RemoveMod(version));
                                                //Remove mod version from UI mod versions list
                                                await Dispatcher.UIThread.InvokeAsync(() => MainViewModel.Instance?.RemoveInstalledModVersion(version));
                                                //If the dev editor is open and loaded this mod id, reset it
                                                await Dispatcher.UIThread.InvokeAsync(() => DeveloperModsViewModel.Instance?.ResetModEditor(mod.id));
                                            }
                                        }
                                        else
                                        {
                                            Log.Add(Log.LogSeverity.Information, "TaskItemViewModel.InstallMod()", "Cleanup: " + version + " is newer than " + mod + ". Skipping.");
                                        }
                                    }
                                    MainViewModel.Instance?.RunModStatusChecks();
                                }
                                else
                                {
                                    //Nothing to cleanup
                                    var msgtask = new TaskItemViewModel();
                                    msgtask.ShowMsg("Cleanup: Nothing to cleanup.", null);
                                    await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, msgtask));
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            var msgtask = new TaskItemViewModel();
                            msgtask.ShowMsg("Cleanup: An error has ocurred, check logs.", null);
                            await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, msgtask));
                            Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.InstallMod()", ex);
                        }
                    }

                    // The task runner holds the queue slot through cleanup.

                    reinstallBackup?.Commit();
                    if (Knossos.inSingleTCMode && mod.id == CustomLauncher.ModID && mod.type == ModType.tc)
                        await Knossos.RefreshCustomLauncherAsync(refreshCatalog: true).ConfigureAwait(false);
                    Info = string.Empty;
                    CompleteTaskSuccess();

                    CancelButtonVisible = false;

                    return true;
                }
                else
                {
                    throw new Exception("The task is already set, it cant be changed or re-assigned.");
                }
            }
            catch (OperationCanceledException) when (installToken.IsCancellationRequested)
            {
                return CancelInstallation();
            }
            catch (Exception ex)
            {
                var message = TaskError.Describe(ex);
                CompleteTaskFailure(message);
                Log.Add(Log.LogSeverity.Error, nameof(InstallMod), ex.ToString());
                try
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (reportError != null) reportError(mod + ": " + message);
                        else MessageBox.Notify(KnUtils.GetActiveWindow(), message, "Mod installation failed");
                    });
                }
                finally
                {
                    // Updates may reuse existing files. Only delete a directory created by this install.
                    if (modPath != null && createdModDirectory)
                        await Task.Run(() => ModLibraryMove.CleanTemporaryDirectory(modPath));
                }
                return false;
            }
            finally
            {
                try
                {
                    if (reinstallBackup != null)
                    {
                        reinstallBackup.Dispose();
                        installed?.ReLoadJson();
                        if (installed != null) installed.modSettings.Load(installed.fullPath);
                    }
                }
                finally
                {
                    if (staging != null && (published || backup == null || !Directory.Exists(backup)))
                        ModLibraryMove.CleanTemporaryDirectory(staging);
                    if (ReferenceEquals(cancellationTokenSource, cancellation)) cancellationTokenSource = null;

                }
            }
        }
    }
}
