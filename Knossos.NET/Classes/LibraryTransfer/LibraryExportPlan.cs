using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Knossos.NET.Classes.LibraryTransfer;

internal sealed record LibraryExportItem(Mod Mod, bool Primary, bool IncludeSettings);

internal sealed record LibraryExportInventory(IReadOnlyList<Mod> Mods, IReadOnlyList<FsoBuild> Builds, IReadOnlyList<Mod> Dlcs)
{
    internal static LibraryExportInventory Capture() =>
        new(Knossos.GetInstalledModList(null), Knossos.GetInstalledBuildsList(), Knossos.GetInstalledDlcs());

    internal IEnumerable<Mod> Versions => Mods.Concat(Dlcs)
        .Concat(Builds.Where(build => build.isInstalled).Select(build => build.modData).OfType<Mod>())
        .Where(mod => mod.type is (ModType.mod or ModType.tc or ModType.engine or ModType.dlc) &&
            !string.IsNullOrWhiteSpace(mod.fullPath) && !LibraryTransferPolicy.IsRetail(mod))
        .DistinctBy(mod => (mod.type, mod.id, mod.version));
}

internal sealed record LibraryExportPlan(IReadOnlyList<LibraryExportItem> Items, IReadOnlyList<TransferRelationship> Relationships,
    IReadOnlyList<string> Warnings)
{
    internal static LibraryExportPlan Create(IReadOnlyList<Mod> versions, bool dependencies, bool engines, bool dlcs, bool settings,
        LibraryExportInventory? inventory = null, CancellationToken token = default)
    {
        var items = new List<LibraryExportItem>();
        var indexes = new Dictionary<(ModType?, string, string), int>();
        var relationships = new HashSet<TransferRelationship>();
        var warnings = new HashSet<string>();
        var selected = versions.Where(mod => !LibraryTransferPolicy.IsRetail(mod)).ToHashSet();
        if (versions.Any(LibraryTransferPolicy.IsRetail)) warnings.Add(LibraryTransferPolicy.RetailContentBlocked);
        var resolveDependencies = dependencies || engines;
        var modsById = resolveDependencies ? inventory?.Mods.GroupBy(mod => mod.id).ToDictionary(group => group.Key, group => group.ToList()) : null;
        var buildsById = resolveDependencies ? inventory?.Builds.GroupBy(build => build.id).ToDictionary(group => group.Key, group => group.ToList()) : null;

        foreach (var version in versions.Where(selected.Contains)) Add(version, primary: true);
        foreach (var version in versions.Where(selected.Contains))
        {
            token.ThrowIfCancellationRequested();
            var owner = Add(version);
            if (settings && version.modSettings.customBuildExec != null)
                warnings.Add($"{version}: the custom executable path is specific to this computer and will be omitted.");
            if (version.type is not (ModType.mod or ModType.tc)) continue;

            if (resolveDependencies)
            {
                var seen = new HashSet<(Mod Source, int Owner)>();
                var customBuild = settings && version.modSettings.customBuildId != null && version.modSettings.customBuildExec == null;
                var resolved = InstalledDependencyGraph.ResolveWithSettings(version, customBuild, FindMods, FindBuilds, IgnoreSettings, token);
                AddDependencies(version, owner);
                if (customBuild)
                {
                    var build = FindBuilds(version.modSettings.customBuildId!)
                        .FirstOrDefault(candidate => candidate.version == version.modSettings.customBuildVersion);
                    if (build?.modData is { } data) LinkDependency(owner, data, engines);
                    else if (engines) warnings.Add($"{version}: the configured engine build is unavailable.");
                }

                void AddDependencies(Mod source, int sourceIndex)
                {
                    if (!seen.Add((source, sourceIndex))) return;
                    foreach (var requirement in source.GetModDependencyList(IgnoreSettings(source), true) ?? [])
                    {
                        token.ThrowIfCancellationRequested();
                        if (customBuild && requirement.id == "FSO") continue;
                        var choice = resolved?.GetValueOrDefault(requirement.id);
                        var mod = choice?.Mod ?? (resolved == null ? requirement.SelectMod(FindMods(requirement.id)) : null);
                        var build = choice?.Build ?? (resolved == null && mod == null
                            ? requirement.MatchingBuilds(FindBuilds(requirement.id), onlyWithValidExecutable: true).FirstOrDefault() : null);
                        if (mod != null)
                        {
                            if (dependencies && !requirement.HasRequiredPackages(mod))
                                warnings.Add($"{source}: {requirement.id} is missing required packages.");
                            var index = LibraryTransferPolicy.IsRetail(mod) ? sourceIndex : LinkDependency(sourceIndex, mod, dependencies);
                            AddDependencies(mod, index);
                        }
                        else if (build?.modData is { } data) LinkDependency(sourceIndex, data, engines);
                        else if (engines || (requirement.id != "FSO" && build == null))
                            warnings.Add($"{source}: {requirement} is unavailable for export.");
                    }
                }
            }
            if (dlcs)
            {
                foreach (var dlc in DeveloperDlc.GetEnabledDlcs(version, inventory?.Dlcs))
                    relationships.Add(new(owner, Add(dlc), TransferRelationshipKind.EnabledDlc));
            }
        }

        return new(items, relationships.ToArray(), warnings.ToArray());

        bool IgnoreSettings(Mod mod) => !settings || !selected.Contains(mod);

        List<Mod> FindMods(string id) => modsById == null ? Knossos.GetInstalledModList(id) : modsById.GetValueOrDefault(id) ?? [];

        List<FsoBuild> FindBuilds(string id) => buildsById == null ? Knossos.GetInstalledBuildsList(id) : buildsById.GetValueOrDefault(id) ?? [];

        int LinkDependency(int owner, Mod mod, bool include)
        {
            if (!include && !indexes.ContainsKey((mod.type, mod.id, mod.version))) return owner;
            var index = Add(mod);
            if (index != owner) relationships.Add(new(owner, index, TransferRelationshipKind.Dependency));
            return index;
        }

        int Add(Mod mod, bool primary = false)
        {
            var key = (mod.type, mod.id, mod.version);
            if (indexes.TryGetValue(key, out var index)) return index;
            indexes.Add(key, items.Count);
            items.Add(new(mod, primary, primary && settings && mod.type != ModType.engine));
            return items.Count - 1;
        }
    }

    internal static IReadOnlyList<Mod> GetVersions(Mod active, bool developerOnly)
    {
        IEnumerable<Mod> versions = active.type switch
        {
            ModType.dlc => Knossos.GetInstalledDlcs(active.id),
            ModType.engine => Knossos.GetInstalledBuildsList(active.id).Select(build => build.modData).OfType<Mod>(),
            _ => Knossos.GetInstalledModList(active.id)
        };
        return versions.Append(active).Where(mod => !LibraryTransferPolicy.IsRetail(mod) && (!developerOnly || mod.devMode) && Directory.Exists(mod.fullPath))
            .DistinctBy(mod => mod.version).OrderBy(mod => mod, Comparer<Mod>.Create(Mod.CompareVersionNewerToOlder)).ToArray();
    }
}
