using System;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.Mods;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.Generic;
using Knossos.NET.Views;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using Avalonia.Threading;

namespace Knossos.NET.ViewModels.Templates.Mods
{
    public partial class ModCardViewModel : ViewModelBase, IComparable<ModCardViewModel>
    {
        /* General Mod variables */
        private readonly List<Mod> modVersions = new();
        private Mod? preferredVersion;
        private string? libraryFilter;
        public string ID { get; set; }

        public Mod? ActiveVersion { get; private set; }
        private int ActiveVersionIndex => ActiveVersion == null ? -1 : modVersions.IndexOf(ActiveVersion);
        internal bool MatchesLibraryFilter { get; private set; } = true;

        /* UI Bindings */
        [ObservableProperty]
        internal string? name;
        [ObservableProperty]
        internal string? modVersion;
        [ObservableProperty]
        internal ModArtwork? artwork;
        [ObservableProperty, NotifyPropertyChangedFor(nameof(UseTileActions))]
        internal ModArtwork? alternateArtwork;
        internal bool UseTileActions => KnUtils.IsAndroid && AlternateArtwork != null;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Status))]
        internal bool updateAvailable;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Status))]
        internal bool isDevelopment;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Status))]
        internal bool hasMissingDependencies;
        [ObservableProperty]
        internal IBrush borderColor = KnUtils.GetResourceColor("FuturisticBorder");
        [ObservableProperty]
        internal bool isLocalMod = false;
        [ObservableProperty]
        internal bool isCustomConfig = false;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(UsesGlobalDefaultEngine))]
        private string? globalDefaultEngineHint;
        internal bool UsesGlobalDefaultEngine => GlobalDefaultEngineHint != null;
        [ObservableProperty]
        internal bool isQtFredAvailable = false;
        [ObservableProperty]
        internal bool isQtFredDebugAvailable = false;
        internal ModCardStatus Status =>
            (IsDevelopment ? ModCardStatus.Development : ModCardStatus.None) |
            (UpdateAvailable ? ModCardStatus.UpdateAvailable : ModCardStatus.None) |
            (HasMissingDependencies ? ModCardStatus.MissingDependencies : ModCardStatus.None);

        private static readonly SemaphoreSlim dependencySlots = new(2);
        private int dependencyCheck;

        /* Should only be used by the editor preview */
        public ModCardViewModel()
        {
            Name = "default test string very long";
            ModVersion = "1.0.0";
            ID = "test";
            Artwork = new ModArtwork(string.Empty, "avares://Knossos.NET/Assets/general/NebulaDefault.png");
        }

        public ModCardViewModel(Mod modJson)
        {
            modJson.ClearUnusedData();
            modVersions.Add(modJson);
            ActiveVersion = preferredVersion = modJson;
            Name = modJson.title;
            ModVersion = modJson.version;
            if (modJson.modSource == ModSource.local)
            {
                isLocalMod = true;
            }
            ID = modJson.id;
            IsDevelopment = modJson.devMode && ID != "FS2";
            RefreshArtwork();
            RefreshSpecialIcons();
            FreespaceViewModel.Instance?.SetInstalled(ID, true);
        }

        public void AddModVersion(Mod modJson)
        {
            modJson.ClearUnusedData();
            Log.Add(Log.LogSeverity.Information, "ModCardViewModel.AddModVersion()", "Adding additional version for mod id: " + ID + " -> " + modJson.folderName);
            modVersions.Add(modJson);
            modVersions.Sort((o1, o2) => -SemanticVersion.Compare(o1.version, o2.version));
            if (preferredVersion == null || SemanticVersion.Compare(modJson.version, preferredVersion.version) > 0)
            {
                preferredVersion = modJson;
            }
            UpdateActiveVersion();
        }

        public async Task CheckDependencyActiveVersion()
        {
            var check = Interlocked.Increment(ref dependencyCheck);
            if (ActiveVersion is not { } activeVersion) return;
            var checkMissing = activeVersion.installed && !activeVersion.devMode;

            try
            {
                await dependencySlots.WaitAsync();
                try
                {
                    if (check != Volatile.Read(ref dependencyCheck)) return;
                    var (missing, editors) = await Task.Run(() =>
                    {
                        var global = activeVersion.GlobalDefaultEngine;
                        var missing = checkMissing && activeVersion.GetMissingDependenciesList(filterdeps: true)
                            .Any(dependency => global != null ? !Knossos.IsEngineDependency(dependency.id) :
                                dependency.id != "FSO" || !activeVersion.modSettings.HasBuildOverride);
                        return (missing, activeVersion.IsQtFredAvailable());
                    });
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (check != Volatile.Read(ref dependencyCheck) || ActiveVersion != activeVersion) return;
                        HasMissingDependencies = missing;
                        IsQtFredAvailable = editors[0];
                        IsQtFredDebugAvailable = editors[1];
                    }, DispatcherPriority.Background);
                }
                finally
                {
                    dependencySlots.Release();
                }
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "ModCardViewModel.CheckDependencyActiveVersion()", ex);
            }
        }

        public void SwitchModVersion(int newIndex, bool force = false)
        {
            preferredVersion = modVersions[newIndex];
            UpdateActiveVersion(force);
        }

        internal bool SetLibraryFilter(string? path)
        {
            libraryFilter = path;
            return UpdateActiveVersion();
        }

        private bool UpdateActiveVersion(bool force = false)
        {
            var versionsInLibrary = libraryFilter == null ? modVersions : modVersions.Where(IsInFilteredLibrary).ToList();
            MatchesLibraryFilter = libraryFilter == null || versionsInLibrary.Count > 0;
            var selected = preferredVersion != null && versionsInLibrary.Contains(preferredVersion)
                ? preferredVersion
                : versionsInLibrary.FirstOrDefault() ?? preferredVersion;
            if (selected == null) return false;

            var count = versionsInLibrary.Count;
            ModVersion = count > 1 ? selected.version + " (+" + (count - 1) + ")" : selected.version;
            if (!force && ActiveVersion == selected) return false;

            ActiveVersion = selected;
            Name = selected.title;
            IsLocalMod = selected.modSource == ModSource.local;
            HasMissingDependencies = false;
            IsDevelopment = selected.devMode && ID != "FS2";
            RefreshArtwork();
            _ = CheckDependencyActiveVersion();
            RefreshSpecialIcons();
            return true;
        }

        private bool IsInFilteredLibrary(Mod mod) =>
            Knossos.LibraryPathComparer.Equals(libraryFilter, Knossos.GetLibraryForPath(mod.fullPath));

        /// <summary>
        /// Deletes a mod from the mod versions list and switches the active version to the newerest
        /// </summary>
        /// <param name="mod"></param>
        public void DeleteModVersion(Mod mod)
        {
            try
            {
                modVersions.Remove(mod);
                if (preferredVersion == mod) preferredVersion = modVersions.FirstOrDefault();
                UpdateActiveVersion();
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "ModCardViewModel.DeleteModVersion()", ex);
            }
        }

        /// <summary>
        /// Returns the number of mods in the modVersions list
        /// </summary>
        /// <returns>int</returns>
        public int GetNumberOfModVersions()
        {
            return modVersions.Count();
        }

        public void UpdateIsAvailable(bool value) => UpdateAvailable = value;

        partial void OnUpdateAvailableChanged(bool value) => RefreshBorder();
        partial void OnIsDevelopmentChanged(bool value) => RefreshBorder();
        partial void OnHasMissingDependenciesChanged(bool value) => RefreshBorder();

        private void RefreshBorder()
        {
            var resource = UpdateAvailable ? "FuturisticModUpdate" :
                HasMissingDependencies ? "FuturisticModMissingDependencies" :
                IsDevelopment ? "FuturisticModDevelopment" : "FuturisticBorder";
            BorderColor = KnUtils.GetResourceColor(resource);
        }

        public void RefreshSpecialIcons()
        {
            IsCustomConfig = ActiveVersion?.modSettings.IsDefaultConfig() == false;
            GlobalDefaultEngineHint = ActiveVersion?.GlobalDefaultEngine is { } engine
                ? "Uses the global default engine · " + engine.DisplayName : null;
        }

        /* Button Commands */
        internal void ButtonCommand(object command)
        {
            if (ActiveVersion is not { } activeVersion) return;

            switch ((string)command)
            {
                case "play": Knossos.PlayMod(activeVersion, FsoExecType.Release); break;
                case "playvr": Knossos.PlayMod(activeVersion, FsoExecType.Release, false, 0, true); break;
                case "playvrdebug": Knossos.PlayMod(activeVersion, FsoExecType.Debug, false, 0, true); break;
                case "fred2": Knossos.PlayMod(activeVersion, FsoExecType.Fred2); break;
                case "fred2debug": Knossos.PlayMod(activeVersion, FsoExecType.Fred2Debug); break;
                case "debug": Knossos.PlayMod(activeVersion, FsoExecType.Debug); break;
                case "qtfred": Knossos.PlayMod(activeVersion, FsoExecType.QtFred); break;
                case "qtfreddebug": Knossos.PlayMod(activeVersion, FsoExecType.QtFredDebug); break;
                case "update": ButtonCommandUpdate(); break;
                case "modify": ButtonCommandModify(); break;
                case "delete": ButtonCommandDelete(); break;
                case "details": ButtonCommandDetails(); break;
                case "settings": ButtonCommandSettings(); break;
            }
        }

        public void SelectVersion(string version)
        {
            var index = modVersions.FindIndex(m => m.version == version);
            if (index >= 0) SwitchModVersion(index);
        }

        internal async void ButtonCommandUpdate()
        {
            var dialog = new ModPropertiesView();
            dialog.DataContext = ModPropertiesViewModel.GetOrCreate(modVersions, ActiveVersionIndex, this, dialog, ModPropertiesViewModel.MenuPageEntry.Versions);
            await dialog.ShowDialog<ModPropertiesView?>(MainWindow.instance);
        }

        internal async void ButtonCommandModify()
        {
            var dialog = new ModPropertiesView();
            dialog.DataContext = ModPropertiesViewModel.GetOrCreate(modVersions, ActiveVersionIndex, this, dialog, ModPropertiesViewModel.MenuPageEntry.Versions);
            await dialog.ShowDialog<ModPropertiesView?>(MainWindow.instance);
        }

        internal async void ButtonCommandDelete()
        {
            if (ActiveVersion is not { } activeVersion) return;

            if (!activeVersion.devMode)
            {
                if (TaskViewModel.Instance!.IsSafeState())
                {
                    var result = await MessageBox.Show(MainWindow.instance, "Delete all installed versions of " + Name + "? To delete a specific version, open Versions & Packages in Mod Properties.", "Delete mod", MessageBox.MessageBoxButtons.OKCancel);
                    if (result == MessageBox.MessageBoxResult.OK)
                    {
                        modVersions[modVersions.Count - 1].installed = false;
                        if (!IsLocalMod)
                        {
                            MainViewModel.Instance?.AddNebulaMod(modVersions[modVersions.Count - 1]);
                        }
                        Knossos.RemoveMod(activeVersion.id);
                        MainViewModel.Instance?.RunModStatusChecks();
                        FreespaceViewModel.Instance?.SetInstalled(ID, false);
                        if (Knossos.globalSettings.hiddenModIds.Remove(activeVersion.id))
                        {
                            Knossos.globalSettings.Save();
                        }
                    }
                }
                else
                {
                    await MessageBox.Show(MainWindow.instance, "You can not delete a mod while other install tasks are running, wait until they finish and try again.", "Tasks are running", MessageBox.MessageBoxButtons.OK);
                }
            }
            else
            {
                await MessageBox.Show(MainWindow.instance, "Dev mode mods can not be delated from the main view, go to the Development section.", "Mod is dev mode", MessageBox.MessageBoxButtons.OK);
            }
        }

        internal async void ButtonCommandDetails()
        {
            var dialog = new ModPropertiesView();
            dialog.DataContext = ModPropertiesViewModel.GetOrCreate(modVersions, ActiveVersionIndex, this, dialog);
            await dialog.ShowDialog<ModPropertiesView?>(MainWindow.instance);
        }

        internal async void ButtonCommandSettings()
        {
            var dialog = new ModPropertiesView();
            dialog.DataContext = ModPropertiesViewModel.GetOrCreate(modVersions, ActiveVersionIndex, this, dialog,
                ModPropertiesViewModel.MenuPageEntry.Options);
            await dialog.ShowDialog<ModPropertiesView?>(MainWindow.instance);
        }

        internal void RefreshArtwork()
        {
            if (ActiveVersion is not { } mod) return;
            Artwork = string.IsNullOrEmpty(mod.tile) ? null : new ModArtwork(mod.fullPath, mod.tile);
            AlternateArtwork = string.IsNullOrEmpty(mod.tileAlt) ? null : new ModArtwork(mod.fullPath, mod.tileAlt);
        }

        public int CompareTo(ModCardViewModel? other)
        {
            if (other == null)
                return -1;
            return Mod.SortMods(ActiveVersion, other.ActiveVersion);
        }
    }
}
