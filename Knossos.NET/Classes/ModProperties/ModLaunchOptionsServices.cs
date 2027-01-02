using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.ModProperties
{
    public enum LaunchOptionsSection { QuickLaunch, EngineOptions, Executable, CommandLine, Flags, Dependencies, QuickHelp }

    public class ModLaunchOptionsServices
    {
        public virtual bool IsAndroid => KnUtils.IsAndroid;
        public virtual bool IsWindows => KnUtils.IsWindows;
        public virtual string LauncherPath => KnUtils.IsAppImage ? KnUtils.AppImagePath ?? "" : Environment.ProcessPath ?? "";
        public virtual List<FsoBuild> GetBuilds() => Knossos.GetInstalledBuildsList();
        public virtual List<Mod> GetMods() => Knossos.GetInstalledModList(null);
        public virtual FsoBuild? Resolve(ModDependency dependency) => dependency.SelectBuild();
        public virtual Task<FlagsJsonV1?> GetFlagsAsync(FsoBuild build, CancellationToken token) => build.GetFlagsV1Async(token, false);
        public virtual string OptionsPath(Mod mod) => Path.Combine(KnUtils.GetFSODataFolderPath(), "data", mod.id + "_settings.ini");
        public virtual void SaveBuildFilters(bool rc, bool nightly, bool custom)
        {
            Knossos.globalSettings.hideBuildRC = rc;
            Knossos.globalSettings.hideBuildNightly = nightly;
            Knossos.globalSettings.hideBuildCustom = custom;
            Knossos.globalSettings.Save();
        }
        public virtual bool IsSectionExpanded(LaunchOptionsSection section) => Knossos.globalSettings.expandedLaunchSections.Contains(section.ToString());
        public virtual void SetSectionExpanded(LaunchOptionsSection section, bool expanded)
        {
            var sections = Knossos.globalSettings.expandedLaunchSections;
            if (expanded) sections.Add(section.ToString()); else sections.Remove(section.ToString());
        }
        public virtual bool IsFlagCategoryExpanded(string category) => Knossos.globalSettings.expandedLaunchFlagCategories.Contains(category);
        public virtual void SetFlagCategoryExpanded(string category, bool expanded)
        {
            var categories = Knossos.globalSettings.expandedLaunchFlagCategories;
            if (expanded) categories.Add(category); else categories.Remove(category);
        }
        public virtual void SaveExpansionPreferences() => Knossos.globalSettings.Save(false);
        public virtual Task<string> CreateShortcutAsync(string title, string command, ModArtwork? artwork)
            => ModDesktopShortcut.CreateAsync(title, command, artwork);
    }
}
