using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.Classes.Tasks;
using Knossos.NET.ViewModels.Fso;
using Knossos.NET.ViewModels.Templates.Tasks;
using Knossos.NET.Views;
using Knossos.NET.Views.Fso;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels.Templates.Fso
{
    public partial class FsoBuildItemViewModel : ViewModelBase
    {
        public FsoBuild build;
        internal FsoBuild Build => build;
        internal string Title => build.directExec is { } path ? Path.GetFileName(path) : build.ToString();
        internal string? Date => IsExternal ? null : build.date;
        internal bool IsInstalled => build.isInstalled;
        internal bool IsExternal => build.directExec != null;
        internal string InstallLabel => IsExternal ? "External executable" : "Installed";
        internal bool IsDevMode => build.devMode;
        internal bool CanInstall => !IsInstalled &&
            (IsNativeCompatible || IsWineCompatible || IsWineCandidate || HasWriteAccess || CompatibilityUnknown);
        internal bool CanModify => IsInstalled && !IsDevMode && build.modData is { modSource: not ModSource.local };
        internal bool CanDelete => IsInstalled && !IsDevMode;
        internal string DeleteAction => IsExternal ? "Remove" : "Delete";
        internal bool IsGlobalDefault => Knossos.globalSettings.DefaultEngine?.Matches(build) == true;
        internal bool CanToggleGlobalDefault => IsGlobalDefault || IsInstalled && HasReleaseExecutable;
        internal string GlobalDefaultAction => IsGlobalDefault ? "Clear default" : "Set as default";
        private bool HasReleaseExecutable => File.Exists(build.GetExecutablePath(build.GetExecutable(FsoExecType.Release)));

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanInstall))]
        private bool hasWriteAccess;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsBusy))]
        private bool isDownloading;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsBusy))]
        private bool isPreparing;
        [ObservableProperty] private TaskItemViewModel? activeTask;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasStatus))]
        private string? status;
        [ObservableProperty] private string platforms = string.Empty;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsNativeCompatible), nameof(IsIncompatible))]
        private string compatibility = string.Empty;
        [ObservableProperty] private string executableTypes = string.Empty;

        internal bool IsBusy => IsPreparing || IsDownloading;
        internal bool HasStatus => !string.IsNullOrWhiteSpace(Status);
        internal bool IsNativeCompatible { get; private set; }
        internal bool IsWineCompatible { get; private set; }
        internal bool IsWineCandidate { get; private set; }
        private bool CompatibilityUnknown { get; set; }
        internal bool IsIncompatible => !IsNativeCompatible && !IsWineCompatible && !IsWineCandidate && !CompatibilityUnknown;

        private Mod? catalogRelease;
        private readonly Dictionary<ModInstallOperation, TaskItemViewModel?> operations = new();

        public FsoBuildItemViewModel(FsoBuild build)
        {
            this.build = build;
            RefreshBuild();
        }

        internal void SetCatalogRelease(Mod release)
        {
            catalogRelease = release;
            if (IsInstalled && build.modData is { } installed) installed.inNebula = true;
            RefreshBuild();
        }

        private void RefreshBuild()
        {
            if (build.directExec is { } path)
            {
                IsNativeCompatible = File.Exists(path);
                Platforms = path;
                Compatibility = IsNativeCompatible ? "File available" : "File missing";
                return;
            }

            var published = catalogRelease?.CatalogCompatibility ?? build.modData?.CatalogCompatibility;
            var packages = build.modData?.packages;
            var availablePackages = catalogRelease?.packages is { Count: > 0 } available ? available : packages;
            var platformNames = (published ?? availablePackages?.Select(package => package.environment).OfType<string>().ToArray() ?? Array.Empty<string>())
                .Select(BuildPlatform.Parse).OfType<BuildPlatform>()
                .Concat(build.executables.Where(exe => exe.env != FsoExecEnvironment.Unknown).Select(exe => new BuildPlatform(exe.env, exe.arch)))
                .Distinct().Select(platform => platform.ToString()).Order(StringComparer.Ordinal).ToArray();

            var catalogPlatforms = published?.Select(BuildPlatform.Parse).ToArray();
            IsWineCandidate = false;
            if (IsInstalled)
            {
                IsNativeCompatible = build.executables.Any(exe => exe.isValid && !exe.useWine);
                IsWineCompatible = build.executables.Any(exe => exe.isValid && exe.useWine);
                CompatibilityUnknown = false;
            }
            else if (packages is { Count: > 0 })
            {
                IsNativeCompatible = packages.Any(package => FsoBuild.IsEnviromentStringValidInstall(package.environment));
                IsWineCompatible = packages.Any(BuildPlatform.IsWinePackage);
                CompatibilityUnknown = false;
            }
            else
            {
                IsNativeCompatible = catalogPlatforms?.Any(platform => platform is { IsNative: true }) == true;
                IsWineCompatible = false;
                IsWineCandidate = catalogPlatforms?.Any(platform => platform is { CanUseWine: true }) == true;
                CompatibilityUnknown = catalogPlatforms is not { Length: > 0 } || catalogPlatforms.Any(platform => platform == null);
            }

            Platforms = platformNames.Length == 0 ? "Platforms not listed" : string.Join("  ·  ", platformNames);
            RefreshCompatibilityLabel();
            ExecutableTypes = string.Join("  ·  ", build.executables.Where(exe => exe.isValid)
                .Select(exe => exe.useWine ? $"{exe.type} (Wine)" : exe.type.ToString()).Distinct());

            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Date));
            OnPropertyChanged(nameof(IsInstalled));
            OnPropertyChanged(nameof(IsDevMode));
            OnPropertyChanged(nameof(CanModify));
            OnPropertyChanged(nameof(CanDelete));
            RefreshDefaultSelection();
        }

        internal void RefreshDefaultSelection()
        {
            OnPropertyChanged(nameof(IsGlobalDefault));
            OnPropertyChanged(nameof(CanToggleGlobalDefault));
            OnPropertyChanged(nameof(GlobalDefaultAction));
        }

        [RelayCommand]
        private void ToggleGlobalDefault() => FsoBuildsViewModel.Instance?.ToggleGlobalDefault(this);

        private void RefreshCompatibilityLabel()
        {
            Compatibility = IsNativeCompatible ? "Compatible" :
                IsWineCompatible ? "FRED via Wine" :
                IsWineCandidate ? "Possible FRED support via Wine" :
                CompatibilityUnknown ? "Compatibility unknown" : "Incompatible";
            OnPropertyChanged(nameof(CanInstall));
        }

        public bool CompareIdAndVersionToMod(Mod mod) => mod.id == build.id && mod.version == build.version;

        internal async Task<bool> VerifyWineAsync(CancellationToken token)
        {
            var current = build;
            if (IsBusy) return true;
            var release = await Nebula.GetBuildManifestForWineAsync(current.id, current.version, token);
            if (!ReferenceEquals(build, current) || IsBusy || token.IsCancellationRequested) return true;
            if (release == null) return false;
            IsWineCandidate = false;
            IsNativeCompatible = release.packages.Any(package => FsoBuild.IsEnviromentStringValidInstall(package.environment));
            IsWineCompatible = release.packages.Any(BuildPlatform.IsWinePackage);
            CompatibilityUnknown = false;
            RefreshCompatibilityLabel();
            return true;
        }

        private void ApplyManifest(Mod release)
        {
            release.fullDataLoaded = true;
            release.CatalogCompatibility ??= build.modData?.CatalogCompatibility;
            build = new FsoBuild(release);
            RefreshBuild();
        }

        [RelayCommand]
        private async Task ViewInfo()
        {
            if (build.directExec is { } path)
            {
                MessageBox.Notify(KnUtils.GetActiveWindow(), path, "External engine executable");
                return;
            }
            var dialog = new BuildInfoView();
            using var info = new BuildInfoViewModel(this);
            dialog.DataContext = info;
            var show = dialog.ShowDialog<BuildInfoView>(KnUtils.GetActiveWindow());
            _ = info.LoadAsync(build.modData, build.id, build.version);
            await show;
        }

        [RelayCommand]
        private async Task DeleteBuild()
        {
            if (!CanDelete || IsBusy || ModInstallOperation.IsVersionPending(build.id, build.version)) return;
            if (IsExternal)
            {
                var remove = await MessageBox.Show(KnUtils.GetActiveWindow(), $"Remove {Title} from Engines? The executable will stay at its current location.",
                    "Remove external executable", MessageBox.MessageBoxButtons.YesNo);
                if (remove == MessageBox.MessageBoxResult.Yes) FsoBuildsViewModel.Instance?.RemoveExternalBuild(this);
                return;
            }
            var answer = await MessageBox.Show(KnUtils.GetActiveWindow(), $"Delete {build} and its installed files?",
                "Delete engine build", MessageBox.MessageBoxButtons.YesNo);
            if (answer == MessageBox.MessageBoxResult.Yes && !ModInstallOperation.IsVersionPending(build.id, build.version) &&
                FsoBuildsViewModel.Instance is { } builds)
                await builds.DeleteBuild(build, this);
        }

        [RelayCommand]
        private void CancelDownload()
        {
            foreach (var operation in operations.Keys.ToArray()) operation.Cancel();
        }

        public async Task<bool> DownloadBuildExternalAsync(Mod mod, bool cleanupOldVersions = false,
            Action<string>? reportError = null, ModInstallOperation? operation = null)
        {
            if (operation == null && (IsInstalled || IsBusy)) return IsInstalled;
            if (operation?.Token.IsCancellationRequested == true) return false;
            using var ownOperation = operation == null ? new ModInstallOperation(_ => { }, new[] { mod }) : null;
            return await RunInstallAsync(mod, operation ?? ownOperation!, cleanupOldVersions: cleanupOldVersions, reportError: reportError);
        }

        public async void DownloadBuildExternal(Mod mod, bool cleanupOldVersions = false)
        {
            await Dispatcher.UIThread.InvokeAsync(() => DownloadBuildExternalAsync(mod, cleanupOldVersions));
        }

        internal void TrackTask(ModInstallOperation operation, TaskItemViewModel task)
        {
            if (operations.ContainsKey(operation))
            {
                operations[operation] = task;
                ActiveTask ??= task;
            }
        }

        private async Task<bool> RunInstallAsync(Mod mod, ModInstallOperation operation,
            List<ModPackage>? changes = null, bool installInDevMode = false, string? libraryPath = null,
            IReadOnlySet<(string Name, string? Folder)>? selectedPackages = null,
            bool cleanupOldVersions = false, Action<string>? reportError = null)
        {
            if (TaskViewModel.Instance is not { } tasks) return false;
            operations.Add(operation, null);
            IsDownloading = true;
            IsPreparing = false;
            Status = null;
            FsoBuildsViewModel.Instance?.RefreshVisibleItems();
            try
            {
                if (changes == null && !await mod.LoadFulLNebulaData())
                {
                    Status = "The build manifest could not be loaded.";
                    reportError?.Invoke(Status);
                    return false;
                }
                if (operation.Token.IsCancellationRequested) return false;

                var result = await tasks.InstallBuild(build, this, mod, changes, cleanupOldVersions, installInDevMode,
                    error => { Status = error; reportError?.Invoke(error); }, operation, libraryPath, selectedPackages);
                if (result == null) return false;

                catalogRelease ??= changes == null ? mod : null;
                build = result;
                RefreshBuild();
                return true;
            }
            finally
            {
                operations.Remove(operation);
                ActiveTask = operations.Values.FirstOrDefault(task => task != null);
                IsDownloading = operations.Count > 0;
                FsoBuildsViewModel.Instance?.RefreshVisibleItems();
            }
        }

        [RelayCommand]
        private Task Install() => ConfigurePackagesAsync(modify: false);

        [RelayCommand]
        private Task ModifyPackages() => ConfigurePackagesAsync(modify: true);

        private async Task ConfigurePackagesAsync(bool modify)
        {
            if (IsBusy || (modify ? !CanModify : !CanInstall)) return;
            IsPreparing = true;
            Status = null;
            bool delete = false;
            try
            {
                var remote = await Nebula.GetModData(build.id, build.version);
                if (!modify && remote == null)
                {
                    Status = "The build manifest could not be loaded from Nebula.";
                    return;
                }

                // Refine the catalog's Wine candidate using the actual executable list.
                if (!modify)
                {
                    ApplyManifest(remote!);
                    if (!CanInstall)
                    {
                        Status = "No packages are compatible with this device.";
                        return;
                    }
                }

                string? library = null;
                if (!modify)
                {
                    var libraries = Knossos.GetLibraryPaths();
                    if (libraries.Count == 0)
                    {
                        Status = "Choose a library in Settings before installing an engine build.";
                        return;
                    }

                    library = libraries[0];
                    var mode = MessageBox.MessageBoxResult.Continue;
                    const string developerPrompt = "Choose a normal installation to select platform packages, or developer mode to install all packages for editing.";
                    if (libraries.Count > 1)
                    {
                        (mode, library) = await MessageBox.ShowWithLibrary(KnUtils.GetActiveWindow(),
                            HasWriteAccess ? developerPrompt : $"Choose where to install {build}. You can review the packages next.",
                            "Install engine build", HasWriteAccess ? MessageBox.MessageBoxButtons.InstallBuildModes : MessageBox.MessageBoxButtons.ContinueCancel,
                            libraries);
                    }
                    else if (HasWriteAccess)
                    {
                        mode = await MessageBox.Show(KnUtils.GetActiveWindow(), developerPrompt, "Engine installation mode",
                            MessageBox.MessageBoxButtons.InstallBuildModes);
                    }

                    if (mode == MessageBox.MessageBoxResult.InstallDeveloper)
                    {
                        using var operation = new ModInstallOperation(_ => { }, new[] { remote! });
                        await RunInstallAsync(remote!, operation, installInDevMode: true, libraryPath: library);
                        return;
                    }
                    if (mode is not (MessageBox.MessageBoxResult.InstallNormal or MessageBox.MessageBoxResult.Continue)) return;
                }

                var local = modify ? new Mod(build.folderPath, build.modData!.folderName, ModType.engine) : null;
                if (local != null && !CompareIdAndVersionToMod(local))
                {
                    Status = "The installed build manifest could not be read.";
                    return;
                }
                var packageView = new BuildPackagesView();
                var selection = new BuildPackagesViewModel(packageView, Title, remote, local);
                if (!modify && !selection.Packages.Any(package => package.CanSelect))
                {
                    Status = "No packages are compatible with this device.";
                    return;
                }
                packageView.DataContext = selection;
                await packageView.ShowDialog<BuildPackagesView>(KnUtils.GetActiveWindow());
                if (!selection.Accepted) return;

                if (local != null)
                {
                    delete = selection.Packages.All(package => !package.IsSelected);
                    if (delete) return;
                    var changes = selection.GetChanges();
                    if (changes.Count == 0) return;

                    using var operation = new ModInstallOperation(_ => { }, new[] { local });
                    await RunInstallAsync(local, operation, changes);
                }
                else if (remote != null)
                {
                    using var operation = new ModInstallOperation(_ => { }, new[] { remote });
                    await RunInstallAsync(remote, operation, libraryPath: library, selectedPackages: selection.GetSelectedPackages());
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, nameof(ConfigurePackagesAsync), ex);
                Status = ex.Message;
            }
            finally
            {
                IsPreparing = false;
                if (delete) await DeleteBuild();
                FsoBuildsViewModel.Instance?.RefreshVisibleItems();
            }
        }
    }
}
