using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Views;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels
{ 
    /// <summary>
    /// Add user build view model
    /// This is on FsoBuilds tab -> Custom builds
    /// </summary>
    public partial class AddUserBuildViewModel : ViewModelBase
    {
        [ObservableProperty]
        internal string scanResults = string.Empty;
        [ObservableProperty]
        internal string release = string.Empty;
        [ObservableProperty]
        internal string debugFile = string.Empty;
        [ObservableProperty]
        internal string fred2 = string.Empty;
        [ObservableProperty]
        internal string fred2Debug = string.Empty;
        [ObservableProperty]
        internal string qtFred = string.Empty;
        [ObservableProperty]
        internal string qtFredDebug = string.Empty;
        [ObservableProperty]
        internal string buildVersion = string.Empty;
        [ObservableProperty]
        internal string buildName = string.Empty;
        [ObservableProperty]
        internal bool stage2 = false;
        [ObservableProperty]
        internal bool x86 = false;
        [ObservableProperty]
        internal bool x64 = false;
        [ObservableProperty]
        internal bool aVX = false;
        [ObservableProperty]
        internal bool aVX2 = false;
        [ObservableProperty]
        internal bool arm32 = false;
        [ObservableProperty]
        internal bool arm64 = false;
        [ObservableProperty]
        internal bool riscv32 = false;
        [ObservableProperty]
        internal bool riscv64 = false;
        [ObservableProperty]
        internal int copyProgress = 0;
        [ObservableProperty]
        internal bool isCopying;

        [ObservableProperty]
        internal string buildNewPath = string.Empty;
        [ObservableProperty]
        internal string? selectedLibrary;

        internal IReadOnlyList<string> LibraryPaths { get; } = Knossos.GetLibraryPaths();
        internal bool ShowLibrarySelector => LibraryPaths.Count > 1;

        [ObservableProperty]
        internal bool collapseData = false;
        [ObservableProperty]
        internal bool collapseArch = false;
        [ObservableProperty]
        internal bool collapseExecs = false;

        private string buildId = string.Empty;
        private string? folderPath = null;
        private KnossosWindow? window = null;
        private CancellationTokenSource? copyCancellation;
        private Window? Owner => (window == null ? null : TopLevel.GetTopLevel(window) as Window) ?? KnUtils.GetActiveWindow();

        public AddUserBuildViewModel() => SelectedLibrary = LibraryPaths.FirstOrDefault();

        public AddUserBuildViewModel(KnossosWindow window) : this()
        {
            this.window = window;
        }

        partial void OnSelectedLibraryChanged(string? value) => UpdateBuildNewPath();

        private void UpdateBuildNewPath() =>
            BuildNewPath = SelectedLibrary != null && buildId.Length > 0
                ? Path.Combine(SelectedLibrary, "bin", buildId)
                : string.Empty;

        internal async void OpenFolderCommand()
        {
            try
            {
                if (await OpenDir() is { } sourceFolder)
                {
                    Stage2 = false;
                    Release = DebugFile = Fred2 = Fred2Debug = QtFred = QtFredDebug = BuildVersion = string.Empty;
                    X86 = X64 = AVX = AVX2 = Arm32 = Arm64 = Riscv32 = Riscv64 = false;
                    CollapseData = CollapseArch = CollapseExecs = false;
                    folderPath = sourceFolder;
                    ScanResults = "Folder:\n" + folderPath;
                    List<string> execs;
                    if (KnUtils.IsWindows)
                    {
                        execs=Directory.GetFiles(folderPath, "*.exe", SearchOption.AllDirectories).ToList();
                    }
                    else if (KnUtils.IsMacOS)
                    {
                        execs=Directory.GetDirectories(folderPath, "*.app", SearchOption.AllDirectories).ToList();
                    }
                    else
                    {
                        execs = Directory.GetFiles(folderPath, "*.AppImage", SearchOption.AllDirectories).ToList();
                        var fileList = Directory.GetFiles(folderPath, "*.*", SearchOption.AllDirectories);
                        var filesNoExt = fileList.Where(path => Path.GetExtension(path).Length == 0 )?.ToList();
                        if(filesNoExt != null && filesNoExt.Any())
                            execs.AddRange(filesNoExt);
                    }
                    ScanResults += "\nDetected Executables: " + execs.Count();
                    foreach (string exe in execs)
                    {
                        var file = new FileInfo(exe);
                        if (file != null)
                        {
                            if (file.Name.ToLower().Contains("debug") || file.Name.ToLower().Contains("fastdbg"))
                            {
                                if (file.Name.ToLower().Contains("fs2_open"))
                                {
                                    DebugFile = Path.GetRelativePath(folderPath, exe);
                                    if (BuildVersion == string.Empty)
                                    {
                                        ParseVersion(file.Name);
                                    }
                                    ParseArch(file.Name);
                                }
                                else
                                {
                                    if (file.Name.ToLower().Contains("fred2_open"))
                                    {
                                        Fred2Debug = Path.GetRelativePath(folderPath, exe);
                                        if (BuildVersion == string.Empty)
                                        {
                                            ParseVersion(file.Name);
                                        }
                                        ParseArch(file.Name);
                                    }
                                    else
                                    {
                                        if (file.Name.ToLower().Contains("qtfred"))
                                        {
                                            QtFredDebug = Path.GetRelativePath(folderPath, exe);
                                        }
                                    }
                                }
                            }
                            else
                            {
                                if (file.Name.ToLower().Contains("fs2_open"))
                                {
                                    Release = Path.GetRelativePath(folderPath, exe);
                                    if (BuildVersion == string.Empty)
                                    {
                                        ParseVersion(file.Name);
                                    }
                                    ParseArch(file.Name);
                                }
                                else
                                {
                                    if (file.Name.ToLower().Contains("fred2_open"))
                                    {
                                        Fred2 = Path.GetRelativePath(folderPath, exe);
                                        if (BuildVersion == string.Empty)
                                        {
                                            ParseVersion(file.Name);
                                        }
                                        ParseArch(file.Name);
                                    }
                                    else
                                    {
                                        if (file.Name.ToLower().Contains("qtfred"))
                                        {
                                            QtFred = Path.GetRelativePath(folderPath, exe);
                                        }
                                    }
                                }
                            }
                        }
                    }
                    Stage2 = true;
                    buildId = "user_build_" + KnUtils.GetTimestamp(DateTime.Now) + "_" + Guid.NewGuid().ToString("N")[..8];
                    UpdateBuildNewPath();
                }
            }catch(Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "AddUserBuildViewModel.OpenFolderCommand()", ex);
                MessageBox.Notify(Owner, ex.Message, "Unable to scan the selected folder");
            }
        }

        private void ParseArch(string filename)
        {
            filename = Path.GetFileName(filename).ToLowerInvariant();
            if (filename.Contains("x64") || filename.Contains("x86_64"))
            {
                X64 = true;
            }
            else if (filename.Contains("x86"))
            {
                X86 = true;
            }
            if (filename.ToLower().Contains("avx2"))
            {
                AVX2 = true;
            }else if (filename.ToLower().Contains("avx"))
            {
                AVX = true;
            }
            if (filename.ToLower().Contains("arm32"))
            {
                Arm32 = true;
            }
            if (filename.ToLower().Contains("arm64"))
            {
                Arm64 = true;
            }
            if (filename.ToLower().Contains("riscv64"))
            {
                Riscv64 = true;
            }
            if (filename.ToLower().Contains("riscv32"))
            {
                Riscv32 = true;
            }
        }

        private void ParseVersion(string filename)
        {
            var parts = filename.Split('_');
            if (parts.Length > 5)
            {
                BuildVersion = parts[2] + "."+ parts[3] + "." + parts[4];
            }
        }

        private async Task<string?> OpenDir()
        {
            FolderPickerOpenOptions options = new FolderPickerOpenOptions();
            options.AllowMultiple = false;
            options.Title = "Select the folder containing the FSO execs files";

            var topmostWindow = (window == null ? null : TopLevel.GetTopLevel(window)) ?? KnUtils.GetTopLevel();

            var result = await topmostWindow.StorageProvider.OpenFolderPickerAsync(options);
            if (result != null && result.Count > 0)
                return result[0].TryGetLocalPath();
            else
                return null;
        }

        internal async void ChangeReleaseCommand()
        {
            var file = await GetPath(folderPath);
            if(file != null)
            {
                Release = file;
                if (BuildVersion == string.Empty)
                {
                    ParseVersion(file);
                }
                ParseArch(file);
            }
        }
        internal async void ChangeDebugCommand()
        {
            var file = await GetPath(folderPath);
            if (file != null)
            {
                DebugFile = file;
                if (BuildVersion == string.Empty)
                {
                    ParseVersion(file);
                }
                ParseArch(file);
            }
        }
        internal async void ChangeFred2Command()
        {
            var file = await GetPath(folderPath);
            if (file != null)
            {
                Fred2 = file;
                if (BuildVersion == string.Empty)
                {
                    ParseVersion(file);
                }
                ParseArch(file);
            }
        }
        internal async void ChangeFred2DebugCommand()
        {
            var file = await GetPath(folderPath);
            if (file != null)
            {
                Fred2Debug = file;
                if (BuildVersion == string.Empty)
                {
                    ParseVersion(file);
                }
                ParseArch(file);
            }
        }
        internal async void ChangeQtFredCommand()
        {
            var file = await GetPath(folderPath);
            if (file != null)
            {
                QtFred = file;
            }
        }
        internal async void ChangeQtFredDebugCommand()
        {
            var file = await GetPath(folderPath);
            if (file != null)
            {
                QtFredDebug = file;
            }
        }

        public async Task<string?> GetPath(string? folderRoot)
        {
            if(folderRoot != null)
            {
                FilePickerOpenOptions options = new FilePickerOpenOptions();
                options.AllowMultiple = false;
                options.Title = "Select the executable file";
                var topmostWindow = (window == null ? null : TopLevel.GetTopLevel(window)) ?? KnUtils.GetTopLevel();
                options.SuggestedStartLocation = await topmostWindow.StorageProvider.TryGetFolderFromPathAsync(folderRoot);

                var result = await topmostWindow.StorageProvider.OpenFilePickerAsync(options);

                if (result is { Count: > 0 } && result[0].TryGetLocalPath() is { } path)
                {
                    var relative = Path.GetRelativePath(folderRoot, path);
                    if (KnUtils.IsSubPath(folderRoot, relative)) return relative;
                    MessageBox.Notify(Owner, "Select an executable inside the source folder.", "Executable outside the source folder");
                }
            }
            return null;
        }

        internal async void AddCommand()
        {
            if (IsCopying || folderPath is not { } source || !Verify()) return;

            var library = SelectedLibrary;
            var destination = BuildNewPath;
            if (library == null || !Knossos.GetLibraryPaths().Contains(library, Knossos.LibraryPathComparer) ||
                !Directory.Exists(library))
            {
                MessageBox.Notify(Owner, "Choose an available library before importing this build.", "Library unavailable");
                return;
            }

            if (!Knossos.IsPathInLibrary(library, destination) ||
                KnUtils.IsSubPath(source, Path.GetRelativePath(source, destination)))
            {
                MessageBox.Notify(Owner, "The destination must be inside the selected library and outside the source folder.", "Invalid import destination");
                return;
            }

            var os = KnUtils.IsWindows ? FsoExecEnvironment.Windows :
                KnUtils.IsLinux ? FsoExecEnvironment.Linux :
                KnUtils.IsMacOS ? FsoExecEnvironment.MacOSX : FsoExecEnvironment.Android;
            var architecture = X64 ? (AVX2 ? FsoExecArch.x64_avx2 : AVX ? FsoExecArch.x64_avx : FsoExecArch.x64) :
                X86 ? (AVX2 ? FsoExecArch.x86_avx2 : AVX ? FsoExecArch.x86_avx : FsoExecArch.x86) :
                Arm64 ? FsoExecArch.arm64 : Arm32 ? FsoExecArch.arm32 :
                Riscv64 ? FsoExecArch.riscv64 : FsoExecArch.riscv32;
            var environment = FsoBuild.GetEnviromentString(architecture, os);
            var properties = FsoBuild.FillProperties(environment);
            var executables = new (string File, string? Label)[]
            {
                (Release, null),
                (DebugFile, "FastDebug"),
                (Fred2, "FRED2"),
                (Fred2Debug, "Fred FastDebug"),
                (QtFred, "QTFred"),
                (QtFredDebug, "QTFred FastDebug")
            }.Where(entry => !string.IsNullOrEmpty(entry.File)).Select(entry => new ModExecutable
            {
                file = FsoBuild.GetRealExeName(source, entry.File),
                label = entry.Label,
                properties = properties
            }).ToList();

            if (executables.Any(executable => executable.file is not { } path ||
                !KnUtils.IsSubPath(source, path) || !File.Exists(Path.Combine(source, path))))
            {
                MessageBox.Notify(Owner, "Each selected executable must exist inside the source folder.", "Executable unavailable");
                return;
            }

            var date = DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var mod = new Mod
            {
                folderName = buildId,
                firstRelease = date,
                lastUpdate = date,
                installed = true,
                id = buildId,
                title = BuildName,
                description = BuildName,
                modSource = ModSource.local,
                type = ModType.engine,
                stability = "stable",
                modFlag = new() { buildId },
                version = BuildVersion,
                packages = new()
                {
                    new ModPackage
                    {
                        name = "user_build",
                        status = "required",
                        folder = buildId,
                        environment = environment,
                        executables = executables
                    }
                }
            };
            if (!await CopyBuildAsync(source, destination, mod)) return;

            var userBuild = new FsoBuild(mod);
            Knossos.AddBuild(userBuild);
            FsoBuildsViewModel.Instance?.AddBuildToUi(userBuild);
            DeveloperModsViewModel.Instance?.UpdateListedFsoBuildVersionsInEditor();
            MainViewModel.Instance?.RunModStatusChecks();
            window?.Close();
        }

        internal void CloseCommand() => window?.Close();

        internal void CancelCopyCommand() => copyCancellation?.Cancel();

        private async Task<bool> CopyBuildAsync(string source, string destination, Mod mod)
        {
            // The payload stays below the library scanner's discovery depth while copying.
            var staging = Path.Combine(Path.GetDirectoryName(destination)!, ".import-" + Guid.NewGuid().ToString("N"));
            var payload = Path.Combine(staging, "build");
            string[] ignoreList = { ".pdb", ".lib", ".exp", ".a", ".map", ".vp", ".vpc" };
            using var cancellation = new CancellationTokenSource();
            copyCancellation = cancellation;
            IsCopying = true;
            CopyProgress = 0;
            try
            {
                if (Directory.Exists(destination) || File.Exists(destination))
                    throw new IOException($"The destination folder '{destination}' already exists.");
                if (!await KnUtils.CopyDirectoryAsync(source, payload, true, cancellation, copyCallback, ignoreList))
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    throw new IOException("Unable to copy the build files.");
                }
                cancellation.Token.ThrowIfCancellationRequested();
                if (mod.packages[0].executables!.Any(executable => !File.Exists(Path.Combine(payload, executable.file!))))
                    throw new IOException("A selected executable was excluded from the copy.");
                mod.fullPath = payload;
                if (!mod.TrySaveJson()) throw new IOException("Unable to save the build manifest.");
                cancellation.Token.ThrowIfCancellationRequested();
                Directory.Move(payload, destination);
                mod.fullPath = destination + Path.DirectorySeparatorChar;
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, nameof(CopyBuildAsync), ex);
                MessageBox.Notify(Owner, ex.Message, "Import failed");
                return false;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(staging))
                        Directory.Delete(staging, recursive: true);
                }
                catch (Exception ex)
                {
                    Log.Add(Log.LogSeverity.Warning, nameof(CopyBuildAsync), ex);
                }
                copyCancellation = null;
                IsCopying = false;
            }
        }

        private bool Verify()
        { 
            if (new[] { X86, X64, Arm32, Arm64, Riscv32, Riscv64 }.Count(selected => selected) != 1 ||
                ((AVX || AVX2) && !X86 && !X64))
            {
                MessageBox.Notify(Owner, "Choose one CPU architecture. AVX and AVX2 apply to x86 and x64 builds.", "Invalid architecture");
                return false;
            }
            if(Release == string.Empty && DebugFile == string.Empty && Fred2 == string.Empty && Fred2Debug == string.Empty && QtFred == string.Empty && QtFredDebug == string.Empty)
            {
                MessageBox.Notify(Owner, "Select at least one executable.", "Executable required");
                return false;
            }
            try
            {
                new SemanticVersion(BuildVersion);
            }
            catch 
            {
                MessageBox.Notify(Owner, "Enter a semantic version for the build.", "Invalid build version");
                return false;
            }
            if(BuildName.Trim() == string.Empty)
            {
                MessageBox.Notify(Owner, "Enter a name for the build.", "Build name required");
                return false;
            }
            return true;
        }

        private void copyCallback(string filename)
        {
            Dispatcher.UIThread.Post(() => { if (IsCopying) CopyProgress++; });
        }
    }
}
