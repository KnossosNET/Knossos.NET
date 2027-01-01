using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Knossos.NET.ViewModels.LibraryTransfer;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.ModProperties;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.TouchUI;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.Classes.Settings;
using Knossos.NET.Classes.Tasks;
using Knossos.NET.ViewModels.Templates.Tasks;
using Knossos.NET.Views;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels
{
    public partial class ModDlcViewModel : ViewModelBase
    {
        private readonly ModPropertiesViewModel owner;
        private readonly ModPackageCatalog catalog;
        private static readonly IComparer<string> VersionOrder = Comparer<string>.Create(DlcVersionConstraint.CompareVersions);
        private Mod? target;
        private ModDlcItem[] entries = Array.Empty<ModDlcItem>();
        private CancellationTokenSource? viewLifetime;
        private ModInstallOperation? activeOperation;
        [ObservableProperty] private string search = string.Empty;
        [ObservableProperty] private IReadOnlyList<ModDlcItem> visibleDlcs = Array.Empty<ModDlcItem>();
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasNotice))]
        private string notice = string.Empty;
        [ObservableProperty] private bool isBusy;
        [ObservableProperty] private TaskItemViewModel? activeTask;
        public IReadOnlyList<DlcTagFilter> Filters { get; }
        public string Title => target?.title ?? string.Empty;
        public string VersionLabel => $"{owner.DlcDisplayName} for version {target?.version}";
        public string SearchPlaceholder => $"Search {owner.DlcDisplayName} by name or tag";
        public string InstallPrompt => $"Install this version of the mod to enable its {owner.DlcDisplayName}.";
        public bool NeedsBaseInstall => target?.installed == false;

        [RelayCommand]
        private Task ImportDlcs() => target != null && !IsBusy && !owner.Versions.IsApplying
            ? LibraryTransferWorkflow.ImportAsync(target, () => owner.BackCommand.Execute(null)) : Task.CompletedTask;
        public bool HasNotice => Notice.Length > 0;
        public string EmptyMessage => entries.Length > 0 ? $"No results for {owner.DlcDisplayName} with these filters."
            : Nebula.IsCatalogAvailable ? $"No compatible {owner.DlcDisplayName} for this version." : "The Nebula catalog is unavailable.";

        internal ModDlcViewModel(ModPropertiesViewModel owner, ModPackageCatalog catalog)
        {
            this.owner = owner;
            this.catalog = catalog;
            Filters = ModTags.DlcPresetFilters.Select(tag => new DlcTagFilter(tag, ApplyFilters)).ToArray();
        }

        internal void Open(Mod active)
        {
            if (target != active)
            {
                Close();
                target = active;
                viewLifetime = new CancellationTokenSource();
                Knossos.DlcsChanged += Refresh;
                Notice = string.Empty;
                OnPropertyChanged(nameof(Title));
                OnPropertyChanged(nameof(NeedsBaseInstall));
            }
            OnPropertyChanged(nameof(VersionLabel));
            OnPropertyChanged(nameof(SearchPlaceholder));
            OnPropertyChanged(nameof(InstallPrompt));
            Refresh();
        }

        internal void Close()
        {
            if (target == null) return;
            Knossos.DlcsChanged -= Refresh;
            viewLifetime?.Cancel();
            viewLifetime?.Dispose();
            viewLifetime = null;
            target = null;
            entries = Array.Empty<ModDlcItem>();
            VisibleDlcs = entries;
        }

        private void Refresh()
        {
            if (target == null || viewLifetime == null) return;
            var inventory = Knossos.GetInstalledDlcs();
            var installed = inventory.Where(dlc => DeveloperDlc.IsInstalledFor(dlc, target)).ToHashSet();
            var blockedVersions = inventory.Where(dlc => dlc.devMode && !installed.Contains(dlc))
                .Select(dlc => (dlc.id, dlc.version)).ToHashSet();
            var localById = installed.ToLookup(dlc => dlc.id, StringComparer.Ordinal);
            var onlineById = Nebula.GetCatalogDlcReleases(target)
                .Where(dlc => !blockedVersions.Contains((dlc.id, dlc.version)))
                .ToLookup(dlc => dlc.id, StringComparer.Ordinal);

            var compatible = onlineById.Select(group => group.Key).Union(localById.Select(group => group.Key))
                .Select(id =>
                {
                    var newestOnline = onlineById[id].MaxBy(dlc => dlc.version, VersionOrder);
                    var local = localById[id];
                    var enabledVersion = target.modSettings.EnabledDlcs?.GetValueOrDefault(id);
                    var active = local.FirstOrDefault(dlc => dlc.version == enabledVersion);
                    return new ModDlcItem(this, target, newestOnline, active ?? local.MaxBy(dlc => dlc.version, VersionOrder),
                        active != null, viewLifetime.Token);
                });
            var incompatible = DeveloperDlc.GetIncompatibleSelectedDlcs(target, inventory)
                .Select(dlc => new ModDlcItem(this, target, null, dlc, false, viewLifetime.Token, incompatible: true));
            entries = compatible.Concat(incompatible)
                .OrderByDescending(row => row.IsIncompatible)
                .ThenBy(row => row.Title, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.Id, StringComparer.Ordinal)
                .ToArray();
            ApplyFilters();
        }

        partial void OnSearchChanged(string value) => ApplyFilters();

        private void ApplyFilters()
        {
            var term = Search.Trim();
            var selected = Filters.Where(filter => filter.Selected).Select(filter => filter.Tag).ToArray();
            VisibleDlcs = entries.Where(dlc =>
                (term.Length == 0 || dlc.Title.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                    ModTags.MatchesTagSearch(dlc.Tags, term)) &&
                (selected.Length == 0 || selected.Any(filter => dlc.Tags.Contains(filter, StringComparer.OrdinalIgnoreCase))))
                .ToArray();
            OnPropertyChanged(nameof(EmptyMessage));
            OnPropertyChanged(nameof(IsEmpty));
        }

        public bool IsEmpty => VisibleDlcs.Count == 0;

        internal void Toggle(ModDlcItem row)
        {
            if (target != row.Target || IsBusy || owner.Versions.IsApplying || !row.CanToggle || row.Installed is not { } installed)
                return;

            var disable = row.IsEnabled || row.IsIncompatible;
            if (disable ? row.Target.modSettings.EnabledDlcs?.GetValueOrDefault(row.Id) != installed.version
                : Knossos.GetInstalledDlc(row.Id, installed.version) != installed || !DeveloperDlc.IsInstalledFor(installed, row.Target))
                return;

            Notice = string.Empty;
            if (SaveSelection(row.Target, row.Id, disable ? null : installed.version) && disable)
                TouchProfiles.ResetDlcChoice(row.Target, row.Id);
            Refresh();
        }

        private bool SaveSelection(Mod mod, string id, string? version)
        {
            if (!Directory.Exists(mod.fullPath))
            {
                Notice = "The installed mod version is unavailable.";
                return false;
            }
            mod.modSettings.SetInitialFilePath(mod.fullPath);
            if (!mod.modSettings.TrySetEnabledDlc(id, version))
            {
                Notice = "Could not save activation settings for " + mod.title + " " + mod.version + ".";
                return false;
            }
            Knossos.NotifyDlcsChanged();
            return true;
        }

        internal async Task DownloadAsync(ModDlcItem row)
        {
            var release = row.Release;
            if (release == null || !row.CanDownload || target != row.Target || IsBusy || owner.Versions.IsApplying) return;
            if (ModInstallOperation.IsVersionPending(release.id, release.version))
            {
                Notice = "This version is already downloading.";
                return;
            }

            IsBusy = true;
            Notice = "Preparing " + row.Title + " " + release.version + "…";
            bool? compress = row.ShowDownloadCompression ? row.CompressDownload : null;
            using var operation = new ModInstallOperation(task => ActiveTask = task, new[] { release });
            activeOperation = operation;
            try
            {
                var installed = Knossos.GetInstalledDlc(release.id, release.version);
                if (installed == null)
                {
                    var manifest = await row.GetDetailsAsync().WaitAsync(operation.Token);
                    if (manifest == null || !DeveloperDlc.MatchesTarget(manifest, row.Target) ||
                        DeveloperDlc.GetCore(manifest) is not { status: "required", files: not null } ||
                        TaskViewModel.Instance is not { } tasks)
                    {
                        Notice = "The compatible release could not be loaded from Nebula.";
                        return;
                    }

                    var install = ModPackageCatalog.Copy(manifest);
                    install.devMode = await catalog.CanDevelopAsync(release.id).WaitAsync(operation.Token);
                    install.packages[0].isSelected = true;
                    var error = string.Empty;
                    var library = Knossos.GetLibraryForPath(row.Target.fullPath);
                    var success = await tasks.InstallModAsync(install, manualCompress: compress, operation: operation, addOnly: true,
                        libraryPath: library, allowHardlinks: !install.devMode,
                        reportError: message => error = message);
                    if (!success)
                    {
                        Notice = operation.Token.IsCancellationRequested ? "Download cancelled." :
                            error.Length > 0 ? error : "The download did not complete.";
                        return;
                    }
                    installed = Knossos.GetInstalledDlc(release.id, release.version);
                }

                if (installed == null || !DeveloperDlc.IsInstalledFor(installed, row.Target))
                {
                    Notice = "The installed copy is unavailable for this version.";
                    return;
                }

                Notice = row.Title + " " + installed.version +
                    (installed.devMode ? " is installed in developer mode." : " is installed.");
                var previous = row.Installed?.version;
                if (row.IsEnabled && Knossos.GetInstalledMod(row.Target.id, row.Target.version) == row.Target
                    && row.Target.modSettings.EnabledDlcs?.GetValueOrDefault(row.Id) == previous)
                    SaveSelection(row.Target, row.Id, installed.version);
            }
            catch (OperationCanceledException) { Notice = "Download cancelled."; }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, nameof(DownloadAsync), ex);
                Notice = "The download did not complete. " + ex.Message;
            }
            finally
            {
                activeOperation = null;
                ActiveTask = null;
                IsBusy = false;
                Refresh();
                Knossos.NotifyDlcsChanged();
            }
        }

        [RelayCommand]
        private void CancelOperation() => activeOperation?.Cancel();

        internal async Task ChangeCompressionAsync(ModDlcItem row)
        {
            if (row.Installed is not { } installed || row.IsCompressed is not bool isCompressed ||
                target != row.Target || IsBusy || owner.Versions.IsApplying || TaskViewModel.Instance is not { } tasks ||
                Knossos.GetInstalledDlc(row.Id, installed.version) != installed) return;

            if (ModInstallOperation.IsVersionPending(row.Id, installed.version))
            {
                Notice = "This version is in use.";
                return;
            }

            IsBusy = true;
            Notice = string.Empty;
            using var operation = new ModInstallOperation(task => ActiveTask = task, new[] { installed });
            activeOperation = operation;
            try
            {
                var success = await tasks.ChangeModCompressionAsync(installed, !isCompressed, operation, onlyIfNeeded: true);
                Notice = success ? installed + (isCompressed ? " was decompressed." : " was compressed.") :
                    operation.Token.IsCancellationRequested || ActiveTask?.IsCancelled == true ? "Conversion cancelled." :
                    ActiveTask?.Detail is { Length: > 0 } error ? error : "The compression change did not complete.";
            }
            finally
            {
                await row.RefreshInstalledInfoAsync();
                activeOperation = null;
                ActiveTask = null;
                IsBusy = false;
            }
        }

        internal async Task DeleteAsync(ModDlcItem row)
        {
            var installed = row.Installed;
            if (installed == null || !row.CanDelete || target != row.Target || IsBusy || owner.Versions.IsApplying) return;
            bool InUseByAnotherVersion() => Knossos.GetInstalledModList(null).Any(mod =>
                mod != row.Target && mod.modSettings.EnabledDlcs?.GetValueOrDefault(row.Id) == installed.version
                    && DeveloperDlc.MatchesTarget(installed, mod));
            if (InUseByAnotherVersion())
            {
                Notice = "Another installed mod version has this download enabled. Disable it there before deleting it.";
                return;
            }
            var answer = await MessageBox.Show(owner.GetDialogOwner(),
                $"Delete the shared download of {row.Title} {installed.version} from the library?",
                "Delete download?", MessageBox.MessageBoxButtons.DeleteCancel);
            if (answer != MessageBox.MessageBoxResult.Delete) return;
            if (target != row.Target || IsBusy || owner.Versions.IsApplying || !row.CanDelete ||
                Knossos.GetInstalledDlc(row.Id, installed.version) != installed) return;
            if (InUseByAnotherVersion() || ModInstallOperation.IsVersionPending(row.Id, installed.version))
            {
                Notice = "This version is in use.";
                return;
            }
            var library = Knossos.GetLibraryForPath(installed.fullPath);
            if (library == null || !Knossos.IsPathInLibrary(library, installed.fullPath) ||
                !Knossos.LibraryPathComparer.Equals(Path.TrimEndingDirectorySeparator(installed.fullPath),
                    DeveloperDlc.GetProjectPath(library, installed.id, installed.version)))
            {
                Notice = "The installed files are outside their library download folder.";
                return;
            }

            var wasEnabled = row.Target.modSettings.EnabledDlcs?.GetValueOrDefault(row.Id) == installed.version;
            if (wasEnabled && !SaveSelection(row.Target, row.Id, null)) return;
            Knossos.RemoveMod(installed);
            if (Knossos.GetInstalledDlc(row.Id, installed.version) != null)
            {
                if (!wasEnabled || SaveSelection(row.Target, row.Id, installed.version))
                    Notice = "Could not delete this version.";
            }
            else
            {
                if (wasEnabled) TouchProfiles.ResetDlcChoice(row.Target, row.Id);
                Notice = row.Title + " " + installed.version + " was deleted.";
            }
            Refresh();
        }

        internal void ShowMedia(ModMediaItemViewModel item, IReadOnlyList<ModMediaItemViewModel> media) =>
            owner.ShowMedia(item, media);
    }

    public sealed partial class DlcTagFilter : ViewModelBase
    {
        private readonly Action apply;
        [ObservableProperty] private bool selected;
        public string Tag { get; }
        internal DlcTagFilter(string tag, Action apply) { Tag = tag; this.apply = apply; }
        partial void OnSelectedChanged(bool value) => apply();
    }

    public partial class ModDlcItem : ViewModelBase
    {
        private readonly ModDlcViewModel page;
        private readonly CancellationToken token;
        private Mod? details;
        private bool tileRequested;
        private int storageRequest;
        [ObservableProperty] private string? tilePath;
        [ObservableProperty] private string description = string.Empty;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasCreators))]
        private string createdBy = string.Empty;
        [ObservableProperty] private string sizeText = "—";
        [ObservableProperty] private bool showDetails;
        [ObservableProperty] private string detailStatus = string.Empty;
        [ObservableProperty] private bool compressDownload;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CompressionLabel))]
        [NotifyCanExecuteChangedFor(nameof(ChangeCompressionCommand))]
        private bool? isCompressed;
        internal Mod Target { get; }
        internal Mod? Release { get; }
        internal Mod? Installed { get; }
        internal string Id => (Release ?? Installed!).id;
        internal string[] Tags { get; }
        public string Title => (Release ?? Installed!).title;
        public string TagText { get; }
        public bool HasTags => Tags.Length > 0;
        public bool HasCreators => CreatedBy.Length > 0;
        public string Version => (CanDownload ? Release! : Installed!).version;
        public string InstalledVersion => Installed == null ? string.Empty : "Installed " + Installed.version;
        public bool ShowInstalledVersion => Installed != null && Version != Installed.version;
        public bool IsEnabled { get; }
        public bool IsIncompatible { get; }
        public bool CanToggle => Installed != null && Target.installed;
        public bool CanDelete => Installed?.devMode == false;
        public bool IsInstalled => Installed != null;
        public string SizeLabel => IsInstalled ? "Size on disk" : "Download size";

        [RelayCommand]
        private Task Export() => Installed != null ? LibraryTransferWorkflow.ExportAsync(Installed) : Task.CompletedTask;
        public bool HasUpdate => Release != null && Installed != null && DlcVersionConstraint.CompareVersions(Release.version, Installed.version) > 0;
        public bool CanDownload => Release != null && (Installed == null || HasUpdate);
        public bool ShowDownloadCompression => CanDownload &&
            Knossos.globalSettings.modCompression is CompressionSettings.Manual or CompressionSettings.ModSupport;
        private bool CanChangeCompression => IsCompressed.HasValue;
        public string CompressionLabel => (IsCompressed == true ? "Decompress" : "Compress") +
            (ShowInstalledVersion ? " " + Installed!.version : string.Empty);
        public string State => IsIncompatible ? "Incompatible" : HasUpdate ? "Update available" : !IsInstalled ? "Not installed" : IsEnabled ? "Enabled" : "Disabled";
        public string DownloadLabel => HasUpdate ? "Update" : "Download";
        public string ToggleLabel => IsEnabled || IsIncompatible ? "Disable" : "Enable";
        public ObservableCollection<ModMediaItemViewModel> Media { get; } = new();

        internal ModDlcItem(ModDlcViewModel page, Mod target, Mod? release, Mod? installed, bool enabled, CancellationToken token, bool incompatible = false)
        {
            this.page = page;
            this.token = token;
            Target = target;
            Release = release;
            Installed = installed;
            IsEnabled = enabled;
            IsIncompatible = incompatible;
            CompressDownload = Knossos.globalSettings.modCompression == CompressionSettings.ModSupport;
            IsCompressed = installed?.modSettings.isCompressed == true ? true : null;
            Tags = ModTags.ParseTags((release ?? installed!).tags).ToArray();
            TagText = string.Join(" · ", Tags);
        }

        internal async Task LoadTileAsync()
        {
            if (tileRequested) return;
            tileRequested = true;
            var source = Installed?.tile != null ? Installed : Release;
            if (source != null)
                TilePath = await ModInformationViewModel.ResolveImageAsync(source.fullPath, source.tile, token);
        }

        internal Task<Mod?> GetDetailsAsync() => CanDownload ? GetPublishedDetailsAsync() : Task.FromResult(Installed);

        private async Task<Mod?> GetPublishedDetailsAsync()
        {
            if (details != null) return details;
            if (Release == null) return null;
            if (!KnUtils.IsSafePathComponent(Id) || !KnUtils.IsSafePathComponent(Release.version)) return null;
            var data = await Nebula.GetModData(Id, Release.version);
            if (data?.type == ModType.dlc && data.id == Id && data.version == Release.version)
                details = data;
            return details;
        }

        private static string FormatCreatorCredit(Mod? mod)
        {
            var names = mod?.owners?
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase);
            var owners = names == null ? string.Empty : string.Join(", ", names);
            return owners.Length > 0 ? "Created by " + owners : string.Empty;
        }

        [RelayCommand]
        private async Task InfoAsync()
        {
            ShowDetails = !ShowDetails;
            if (!ShowDetails) return;
            await RefreshInstalledInfoAsync();
            if (token.IsCancellationRequested || Description.Length > 0) return;
            DetailStatus = "Loading information…";
            var data = await GetDetailsAsync() ?? Installed;
            if (token.IsCancellationRequested) return;
            CreatedBy = FormatCreatorCredit(data);
            DetailStatus = data == null ? "Could not load information. Try again."
                : data.version != Version ? "Showing information for the installed version " + data.version + "." : string.Empty;
            if (data == null) return;
            Description = ModInformationViewModel.FormatDescription(data.description);
            if (!IsInstalled && DeveloperDlc.GetCore(data)?.files is { } archives)
                SizeText = KnUtils.FormatBytes(archives.Sum(file => file.filesize));
            foreach (var screenshot in data.screenshots ?? Array.Empty<string>())
            {
                var item = new ModMediaItemViewModel("Screenshot", null, selected => page.ShowMedia(selected, Media.ToArray()));
                Media.Add(item);
                _ = ModInformationViewModel.LoadMediaAsync(item, data.fullPath, screenshot, token);
            }
            foreach (var video in data.videos ?? Array.Empty<string>())
            {
                var id = ModInformationViewModel.GetYouTubeVideoId(video);
                if (id == null) continue;
                var item = new ModMediaItemViewModel("YouTube video", "https://www.youtube.com/watch?v/" + id,
                    selected => page.ShowMedia(selected, Media.ToArray()));
                Media.Add(item);
                _ = ModInformationViewModel.LoadMediaAsync(item, string.Empty, "https://img.youtube.com/vi/" + id + "/hqdefault.jpg", token);
            }

            if (CreatedBy.Length == 0 && ReferenceEquals(data, Installed) &&
                Release?.version == data.version && CustomLauncher.CanUseNebula)
            {
                var published = await GetPublishedDetailsAsync();
                if (!token.IsCancellationRequested) CreatedBy = FormatCreatorCredit(published);
            }
        }

        internal async Task RefreshInstalledInfoAsync()
        {
            if (Installed is not { } installed || token.IsCancellationRequested) return;
            var request = ++storageRequest;
            SizeText = "Calculating…";
            try
            {
                var (bytes, compressed) = await Task.Run(() =>
                {
                    var usage = InstalledModFile.MeasureStorage(installed, token);
                    var canDecompress = installed.modSettings.isCompressed ||
                        (usage.HasCompressedFiles && InstalledModFile.NeedsCompressionChange(installed, false, token));
                    return (usage.Bytes, canDecompress);
                }, token);
                if (request != storageRequest || token.IsCancellationRequested) return;
                SizeText = KnUtils.FormatBytes(bytes);
                IsCompressed = compressed;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                if (request != storageRequest || token.IsCancellationRequested) return;
                SizeText = "Unavailable";
                Log.Add(Log.LogSeverity.Warning, nameof(RefreshInstalledInfoAsync), ex);
            }
        }

        [RelayCommand] private void Toggle() => page.Toggle(this);
        [RelayCommand] private Task DownloadAsync() => page.DownloadAsync(this);
        [RelayCommand(CanExecute = nameof(CanChangeCompression))]
        private Task ChangeCompressionAsync() => page.ChangeCompressionAsync(this);
        [RelayCommand(CanExecute = nameof(CanDelete))] private Task DeleteAsync() => page.DeleteAsync(this);
    }
}
