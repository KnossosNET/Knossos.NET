using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes;
using Knossos.NET.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

namespace Knossos.NET.ViewModels
{
    public partial class DevDlcPackagesViewModel : ViewModelBase
    {
        public sealed record TargetChoice(Mod Mod, string Label)
        {
            public override string ToString() => Label;
        }

        private readonly DevModEditorViewModel editor;
        private readonly Mod dlc;
        private readonly ModPackage? core;
        private bool refreshing;
        internal bool HasCore => core != null;
        internal ObservableCollection<string> TargetIds { get; } = new();
        [ObservableProperty]
        private IReadOnlyList<TargetChoice> addableTargets = Array.Empty<TargetChoice>();
        [ObservableProperty]
        private IReadOnlyList<TargetChoice> testTargets = Array.Empty<TargetChoice>();
        [ObservableProperty]
        private TargetChoice? targetToAdd;
        [ObservableProperty]
        private TargetChoice? selectedTestTarget;
        internal Mod? TestTarget => SelectedTestTarget?.Mod;
        [ObservableProperty]
        private bool packAsVp;
        [ObservableProperty]
        private bool targetSaveFailed;

        public DevDlcPackagesViewModel(DevModEditorViewModel editor)
        {
            this.editor = editor;
            dlc = editor.ActiveVersion;
            core = DeveloperDlc.GetCore(dlc);
            packAsVp = core?.isVp == true;
            foreach (var dep in core?.dependencies ?? Array.Empty<ModDependency>())
                TargetIds.Add(dep.id);
            RefreshTargets();
        }

        internal void RefreshTargets()
        {
            var candidates = Knossos.GetInstalledModList(null)
                .Where(mod => DeveloperDlc.IsInTargetRoot(dlc, mod) && Directory.Exists(mod.fullPath))
                .OrderBy(mod => mod.title, StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(mod => mod, Comparer<Mod>.Create(Mod.CompareVersion))
                .ToArray();
            refreshing = true;
            try
            {
                AddableTargets = candidates.Where(mod => !TargetIds.Contains(mod.id)).DistinctBy(mod => mod.id)
                    .Select(mod => new TargetChoice(mod, $"{mod.title} [{mod.id}]")).ToArray();
                TestTargets = HasCore ? candidates.Where(mod => TargetIds.Count == 0 || TargetIds.Contains(mod.id))
                    .Select(mod => new TargetChoice(mod, $"{mod.title} {mod.version} [{mod.id}]")).ToArray()
                    : Array.Empty<TargetChoice>();
                SelectedTestTarget = TestTargets.FirstOrDefault(option => option.Mod.id == dlc.modSettings.DlcTestTarget &&
                    option.Mod.version == dlc.modSettings.DlcTestTargetVersion)
                    ?? (TestTargets.Count == 1 ? TestTargets[0] : null);
                OnPropertyChanged(nameof(SelectedTestTarget));
            }
            finally
            {
                refreshing = false;
            }
        }

        partial void OnSelectedTestTargetChanged(TargetChoice? value)
        {
            if (refreshing || editor.IsDisposed || !ReferenceEquals(editor.ActiveVersion, dlc)) return;
            dlc.modSettings.DlcTestTarget = value?.Mod.id;
            dlc.modSettings.DlcTestTargetVersion = value?.Mod.version;
            dlc.modSettings.SetInitialFilePath(dlc.fullPath);
            TargetSaveFailed = !dlc.modSettings.TrySave();
            editor.RefreshLaunchActions();
        }

        internal void ChooseTestTarget(TargetChoice target)
        {
            if (!refreshing && TestTargets.Contains(target))
                SelectedTestTarget = target;
        }

        partial void OnPackAsVpChanged(bool value) => QueueSave();

        internal void AddTarget()
        {
            if (TargetToAdd is not { Mod: { } target } || TargetIds.Contains(target.id)) return;
            TargetIds.Add(target.id);
            TargetToAdd = null;
            UpdateTargets();
        }

        internal void RemoveTarget(string id)
        {
            if (TargetIds.Remove(id)) UpdateTargets();
        }

        private void UpdateTargets()
        {
            RefreshTargets();
            editor.RefreshLaunchActions();
            QueueSave();
        }

        private void QueueSave()
        {
            if (core != null) editor.QueueMetadataSave(dlc, ApplyPackage);
        }

        private void ApplyPackage()
        {
            if (core == null) return;
            core.isVp = PackAsVp;
            core.dependencies = TargetIds.Select(id => new ModDependency { id = id, packages = new() }).ToArray();
        }

        internal void OpenCoreFolder() => KnUtils.OpenFolder(Path.Combine(dlc.fullPath, DeveloperDlc.Core));
    }
}
