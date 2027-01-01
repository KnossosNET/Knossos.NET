using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.Classes.Tasks;
using Knossos.NET.ViewModels.Templates.Fso;
using Knossos.NET.Views;
using Knossos.NET.Views.Windows;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels
{
    public partial class FsoBuildsViewModel : ViewModelBase
    {
        public static FsoBuildsViewModel? Instance;
        private static readonly string NightlyDateLimit = DateTime.Today.AddMonths(-5).ToString("yyyy-MM-dd");
        private readonly List<Mod> unloadedNightlies = new();
        private HashSet<string> editableIds = new(StringComparer.Ordinal);
        private CancellationTokenSource? wineScan;

        internal ObservableCollection<FsoBuildItemViewModel> StableItems { get; } = new();
        internal ObservableCollection<FsoBuildItemViewModel> RcItems { get; } = new();
        internal ObservableCollection<FsoBuildItemViewModel> NightlyItems { get; } = new();
        internal ObservableCollection<FsoBuildItemViewModel> CustomItems { get; } = new();
        internal bool CanShowWine => KnUtils.IsLinux;
        private static bool CanAddExternalBuild => !KnUtils.IsAndroid && !KnUtils.IsBrowser;
        internal bool ShowBrowseExternalBuild => IsCustom && CanAddExternalBuild;
        internal bool CanClearUnavailableDefault => Knossos.globalSettings.DefaultEngine != null && !Items.Any(item => item.IsGlobalDefault);

        [ObservableProperty] private FsoStability selectedChannel;
        [ObservableProperty] private bool showIncompatible;
        [ObservableProperty] private bool includeWine;
        [ObservableProperty] private bool isCheckingWine;
        [ObservableProperty] private bool hasUnverifiedWine;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanLoadNightlies))]
        private bool allNightliesLoaded;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsEmpty))]
        private IReadOnlyList<FsoBuildItemViewModel> visibleItems = Array.Empty<FsoBuildItemViewModel>();

        internal bool IsEmpty => VisibleItems.Count == 0;
        internal bool IsStable => SelectedChannel == FsoStability.Stable;
        internal bool IsRc => SelectedChannel == FsoStability.RC;
        internal bool IsNightly => SelectedChannel == FsoStability.Nightly;
        internal bool IsCustom => SelectedChannel == FsoStability.Custom;
        internal bool CanLoadNightlies => IsNightly && !AllNightliesLoaded;

        public FsoBuildsViewModel()
        {
            Instance = this;
            LoadExternalBuilds();
        }

        private ObservableCollection<FsoBuildItemViewModel> GetItems(FsoStability channel) => channel switch
        {
            FsoStability.Stable => StableItems,
            FsoStability.RC => RcItems,
            FsoStability.Nightly => NightlyItems,
            _ => CustomItems
        };

        private IEnumerable<FsoBuildItemViewModel> Items => StableItems.Concat(RcItems).Concat(NightlyItems).Concat(CustomItems);

        [RelayCommand]
        private void SelectChannel(FsoStability channel) => SelectedChannel = channel;

        partial void OnSelectedChannelChanged(FsoStability value)
        {
            OnPropertyChanged(nameof(IsStable));
            OnPropertyChanged(nameof(IsRc));
            OnPropertyChanged(nameof(IsNightly));
            OnPropertyChanged(nameof(IsCustom));
            OnPropertyChanged(nameof(ShowBrowseExternalBuild));
            OnPropertyChanged(nameof(CanLoadNightlies));
            RefreshVisibleItems();
            _ = VerifyWineReleasesAsync();
        }

        partial void OnShowIncompatibleChanged(bool value)
        {
            RefreshVisibleItems();
            _ = VerifyWineReleasesAsync();
        }

        partial void OnIncludeWineChanged(bool value)
        {
            RefreshVisibleItems();
            _ = VerifyWineReleasesAsync();
        }

        private async Task VerifyWineReleasesAsync()
        {
            wineScan?.Cancel();
            wineScan = null;
            IsCheckingWine = false;
            HasUnverifiedWine = false;
            if (!CanShowWine || !IncludeWine || ShowIncompatible) return;
            var candidates = GetItems(SelectedChannel)
                .Where(item => item.IsWineCandidate && !item.IsNativeCompatible && !item.HasWriteAccess).ToArray();
            if (candidates.Length == 0) return;

            using var scan = new CancellationTokenSource();
            wineScan = scan;
            IsCheckingWine = true;
            try
            {
                // V2 lists Windows package environments. The full manifest identifies the FRED executable.
                foreach (var batch in candidates.Chunk(4))
                {
                    scan.Token.ThrowIfCancellationRequested();
                    var results = await Task.WhenAll(batch.Select(item => item.VerifyWineAsync(scan.Token)));
                    scan.Token.ThrowIfCancellationRequested();
                    HasUnverifiedWine |= results.Contains(false);
                    RefreshVisibleItems();
                }
            }
            catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!scan.IsCancellationRequested) HasUnverifiedWine = true;
                Log.Add(Log.LogSeverity.Warning, nameof(VerifyWineReleasesAsync), ex);
            }
            finally
            {
                if (ReferenceEquals(wineScan, scan))
                {
                    wineScan = null;
                    IsCheckingWine = false;
                }
            }
        }

        internal void RefreshVisibleItems()
        {
            var items = GetItems(SelectedChannel).Where(item =>
                item.IsDownloading || item.HasWriteAccess || item.IsNativeCompatible || item.IsExternal || item.IsGlobalDefault ||
                ShowIncompatible || IncludeWine && item.IsWineCompatible).ToArray();
            if (!VisibleItems.SequenceEqual(items)) VisibleItems = items;
            OnPropertyChanged(nameof(CanClearUnavailableDefault));
        }

        internal void SetDeveloperAccess(IEnumerable<string>? ids)
        {
            editableIds = new HashSet<string>(ids ?? Array.Empty<string>(), StringComparer.Ordinal);
            foreach (var item in Items) item.HasWriteAccess = editableIds.Contains(item.Build.id);
            RefreshVisibleItems();
        }

        internal void RemovePrivateReleases()
        {
            foreach (var item in Items.Where(item => !item.IsInstalled && item.Build.modData?.isPrivate == true).ToArray())
                GetItems(item.Build.stability).Remove(item);
            SetDeveloperAccess(null);
        }

        public void ClearView()
        {
            StableItems.Clear();
            RcItems.Clear();
            NightlyItems.Clear();
            CustomItems.Clear();
            unloadedNightlies.Clear();
            AllNightliesLoaded = false;
            RefreshVisibleItems();
            _ = VerifyWineReleasesAsync();
        }

        public async Task<bool> InstallDependencyAsync(Mod mod, Action<string>? reportError = null, ModInstallOperation? operation = null)
        {
            if (!Dispatcher.UIThread.CheckAccess())
                return await Dispatcher.UIThread.InvokeAsync(() => InstallDependencyAsync(mod, reportError, operation));

            var item = FindRelease(mod);
            if (item == null)
            {
                // This release is also the manifest passed to the installer.
                item = AddBuild(new FsoBuild(mod), clearUnusedData: false);
                RefreshVisibleItems();
            }
            return await item.DownloadBuildExternalAsync(mod, reportError: reportError, operation: operation);
        }

        private FsoBuildItemViewModel? FindRelease(Mod mod) =>
            GetItems(FsoBuild.GetFsoStability(mod.stability, mod.id)).FirstOrDefault(item => item.CompareIdAndVersionToMod(mod));

        internal void SetInstalledRelease(Mod mod)
        {
            FindRelease(mod)?.SetCatalogRelease(mod);
            RefreshVisibleItems();
        }

        public void UpdateBuildUI(FsoBuild build)
        {
            var items = GetItems(build.stability);
            var previous = items.FirstOrDefault(item => item.Build.id == build.id && item.Build.version == build.version);
            if (previous?.IsDownloading == true) return;
            if (previous != null) items.Remove(previous);
            AddBuildToUi(build);
        }

        public void AddBuildToUi(FsoBuild build)
        {
            AddBuild(build);
            RefreshVisibleItems();
        }

        private FsoBuildItemViewModel AddBuild(FsoBuild build, bool clearUnusedData = true)
        {
            var items = GetItems(build.stability);
            var item = new FsoBuildItemViewModel(build) { HasWriteAccess = editableIds.Contains(build.id) };
            var next = items.FirstOrDefault(existing => string.CompareOrdinal(existing.Date, build.date) < 0);
            items.Insert(next == null ? items.Count : items.IndexOf(next), item);
            if (clearUnusedData && build.modData is { isPrivate: false, devMode: false } data) data.ClearUnusedData();
            return item;
        }

        public void BulkLoadNebulaBuilds(List<Mod> releases)
        {
            var retained = Items.Where(item => item.IsInstalled || item.IsDownloading).ToArray();
            var byVersion = retained.Where(item => !item.IsExternal).GroupBy(item => (item.Build.id, item.Build.version))
                .ToDictionary(group => group.Key, group => group.First());
            unloadedNightlies.Clear();

            foreach (var items in new[] { StableItems, RcItems, NightlyItems, CustomItems })
                items.Clear();

            foreach (var item in retained) GetItems(item.Build.stability).Add(item);

            foreach (var mod in releases)
            {
                if (byVersion.TryGetValue((mod.id, mod.version), out var existing))
                {
                    existing.SetCatalogRelease(mod);
                    continue;
                }

                if (mod.id == "FSO" && mod.version == "3.8.0-2") continue;

                var build = new FsoBuild(mod);
                if (build.stability == FsoStability.Nightly && !AllNightliesLoaded &&
                    string.CompareOrdinal(NightlyDateLimit, mod.lastUpdate) >= 0)
                {
                    unloadedNightlies.Add(mod);
                    continue;
                }

                GetItems(build.stability).Add(new FsoBuildItemViewModel(build) { HasWriteAccess = editableIds.Contains(build.id) });
            }

            foreach (var items in new[] { StableItems, RcItems, NightlyItems, CustomItems })
            {
                var ordered = items.OrderByDescending(item => item.Date, StringComparer.Ordinal).ToArray();
                items.Clear();
                foreach (var item in ordered) items.Add(item);
            }

            RefreshVisibleItems();
            _ = VerifyWineReleasesAsync();
        }

        public async Task DeleteBuild(FsoBuild build, FsoBuildItemViewModel? item, bool runModstatusChecks = true)
        {
            if (build.directExec != null) return;
            try
            {
                Directory.Delete(build.folderPath, true);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var items = GetItems(build.stability);
                    item ??= items.FirstOrDefault(candidate => candidate.Build.id == build.id && candidate.Build.version == build.version);
                    if (item != null) items.Remove(item);
                    Knossos.RemoveBuild(build);
                    if (Knossos.globalSettings.DefaultEngine?.Matches(build) == true)
                        ClearGlobalDefault();
                    DeveloperModsViewModel.Instance?.UpdateListedFsoBuildVersionsInEditor();
                    if (runModstatusChecks) MainViewModel.Instance?.RunModStatusChecks();
                    RefreshVisibleItems();
                });

                var release = await Nebula.GetModData(build.id, build.version).ConfigureAwait(false);
                if (release != null)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (Knossos.GetInstalledBuild(build.id, build.version) == null && FindRelease(release) == null)
                            AddBuildToUi(new FsoBuild(release));
                    });
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, nameof(DeleteBuild), ex);
                await Dispatcher.UIThread.InvokeAsync(() => MessageBox.Notify(KnUtils.GetActiveWindow(), ex.Message, "Unable to delete engine build"));
            }
        }

        [RelayCommand]
        private async Task AddUserBuild()
        {
            var dialog = new AddUserBuildView();
            dialog.DataContext = new AddUserBuildViewModel(dialog);
            await dialog.ShowDialog<AddUserBuildView>(KnUtils.GetActiveWindow());
        }

        internal void LoadExternalBuilds()
        {
            foreach (var item in CustomItems.Where(item => item.IsExternal).ToArray()) CustomItems.Remove(item);
            if (CanAddExternalBuild && Knossos.globalSettings.ExternalEngineExecutables is { } paths)
            {
                foreach (var path in paths.Distinct(Knossos.LibraryPathComparer))
                    if (path != null && Path.IsPathFullyQualified(path)) AddBuild(new FsoBuild(path));
            }
            RefreshVisibleItems();
        }

        [RelayCommand]
        private async Task BrowseExternalBuildAsync()
        {
            try
            {
                if (!CanAddExternalBuild || await FsoExecutablePicker.BrowseAsync() is not { } path) return;
                if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
                {
                    MessageBox.Notify(KnUtils.GetActiveWindow(), "Select an executable file that exists on this device.", "Executable unavailable");
                    return;
                }

                path = Path.GetFullPath(path);
                var settings = Knossos.globalSettings;
                var paths = settings.ExternalEngineExecutables ?? [];
                if (paths.Contains(path, Knossos.LibraryPathComparer)) return;
                var build = new FsoBuild(path);
                if (SaveEnginePreferences(settings.DefaultEngine, [.. paths, path])) AddBuildToUi(build);
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, nameof(BrowseExternalBuildAsync), ex);
                MessageBox.Notify(KnUtils.GetActiveWindow(), ex.Message, "Unable to select an executable");
            }
        }

        internal void RemoveExternalBuild(FsoBuildItemViewModel item)
        {
            var settings = Knossos.globalSettings;
            if (item.Build.directExec is not { } path || settings.ExternalEngineExecutables is not { } paths) return;
            var selection = item.IsGlobalDefault ? null : settings.DefaultEngine;
            if (!SaveEnginePreferences(selection, paths.Where(p => !Knossos.LibraryPathComparer.Equals(p, path)).ToArray())) return;
            CustomItems.Remove(item);
            RefreshDefaultSelection();
        }

        internal void ToggleGlobalDefault(FsoBuildItemViewModel item)
        {
            if (!item.CanToggleGlobalDefault || item.IsBusy) return;
            if (item.IsGlobalDefault) ClearGlobalDefault();
            else SetGlobalDefault(DefaultEngineSelection.FromBuild(item.Build));
        }

        [RelayCommand]
        private void ClearGlobalDefault() => SetGlobalDefault(null);

        private void SetGlobalDefault(DefaultEngineSelection? selection)
        {
            if (SaveEnginePreferences(selection, Knossos.globalSettings.ExternalEngineExecutables)) RefreshDefaultSelection();
        }

        private static bool SaveEnginePreferences(DefaultEngineSelection? selection, string[]? externalExecutables)
        {
            if (Knossos.globalSettings.TrySaveEnginePreferences(selection, externalExecutables)) return true;
            MessageBox.Notify(KnUtils.GetActiveWindow(), "Knossos could not save your engine preferences.", "Unable to save engine preferences");
            return false;
        }

        private void RefreshDefaultSelection()
        {
            foreach (var item in Items) item.RefreshDefaultSelection();
            RefreshVisibleItems();
            MainViewModel.Instance?.RunModStatusChecks();
        }

        [RelayCommand]
        private void LoadAllNightlies()
        {
            if (AllNightliesLoaded) return;
            AllNightliesLoaded = true;
            foreach (var mod in unloadedNightlies)
                if (FindRelease(mod) == null) AddBuild(new FsoBuild(mod));
            unloadedNightlies.Clear();
            RefreshVisibleItems();
            _ = VerifyWineReleasesAsync();
        }

        [RelayCommand]
        private async Task CleanNightlies()
        {
            var builds = Knossos.GetInstalledBuildsList("FSO", FsoStability.Nightly)
                .Where(build => !ModInstallOperation.IsVersionPending(build.id, build.version)).ToArray();
            if (builds.Length == 0)
            {
                MessageBox.Notify(KnUtils.GetActiveWindow(), "There are no installed FSO nightlies available to delete.", "Clean installed nightlies");
                return;
            }

            var answer = await MessageBox.Show(KnUtils.GetActiveWindow(),
                "You are about to delete these nightly builds.\n\n" + string.Join("\n", builds.Select(build => build.ToString())),
                "Clean installed nightlies", MessageBox.MessageBoxButtons.ContinueCancel);
            if (answer != MessageBox.MessageBoxResult.Continue) return;

            foreach (var build in builds)
            {
                if (ModInstallOperation.IsVersionPending(build.id, build.version)) continue;
                TaskViewModel.Instance?.AddMessageTask("Deleting " + build);
                await DeleteBuild(build, null, false);
            }
            MainViewModel.Instance?.RunModStatusChecks();
        }
    }
}
