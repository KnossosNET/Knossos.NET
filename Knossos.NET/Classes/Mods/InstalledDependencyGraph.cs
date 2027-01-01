using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Knossos.NET.Classes.Mods
{
    internal sealed record InstalledDependency(Mod? Mod, FsoBuild? Build)
    {
        public string Version => Mod?.version ?? Build!.version;
    }

    internal static class InstalledDependencyGraph
    {
        private sealed record Requirement(string ParentId, ModDependency Dependency);

        private sealed record Decision(string Id, IEnumerator<InstalledDependency> Candidates)
        {
            public HashSet<string> FailedAlongside { get; } = new(StringComparer.Ordinal);
        }

        public static void AddFlaggedMods(Mod root, Dictionary<string, InstalledDependency> resolved, List<Mod> mods)
        {
            foreach (var id in root.GetModFlagList())
                if (resolved.GetValueOrDefault(id)?.Mod is { } dependency && !mods.Contains(dependency))
                    mods.Add(dependency);
        }

        public static Dictionary<string, InstalledDependency>? Resolve(Mod root, bool useCustomBuild,
            Func<string, List<Mod>>? getMods = null, Func<string, List<FsoBuild>>? getBuilds = null, bool useGlobalBuild = false) =>
            ResolveWithSettings(root, useCustomBuild, getMods, getBuilds, ignoreSettings: null, token: CancellationToken.None,
                useGlobalBuild: useGlobalBuild);

        internal static Dictionary<string, InstalledDependency>? ResolveWithSettings(Mod root, bool useCustomBuild,
            Func<string, List<Mod>>? getMods, Func<string, List<FsoBuild>>? getBuilds,
            Func<Mod, bool>? ignoreSettings, CancellationToken token, bool useGlobalBuild = false)
        {
            getMods ??= Knossos.GetInstalledModList;
            getBuilds ??= id => Knossos.GetInstalledBuildsList(id);
            var mods = new Dictionary<string, List<Mod>>(StringComparer.Ordinal);
            var builds = new Dictionary<string, List<FsoBuild>>(StringComparer.Ordinal);
            var choices = new List<Decision>();
            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    var selected = TryResolvePath(out var contributors);
                    if (selected != null) return selected;

                    while (choices.Count > 0)
                    {
                        var last = choices[^1];
                        if (contributors.Contains(last.Id))
                        {
                            last.FailedAlongside.UnionWith(contributors);
                            if (last.Candidates.MoveNext()) break;
                            contributors.UnionWith(last.FailedAlongside);
                        }
                        choices.RemoveAt(choices.Count - 1);
                        last.Candidates.Dispose();
                    }
                    if (choices.Count == 0) return null;
                }
            }
            finally
            {
                foreach (var decision in choices)
                    decision.Candidates.Dispose();
            }

            Dictionary<string, InstalledDependency>? TryResolvePath(out HashSet<string> contributors)
            {
                var selected = new Dictionary<string, InstalledDependency>(StringComparer.Ordinal)
                {
                    [root.id] = new(root, null)
                };
                var requirements = new Dictionary<string, List<Requirement>>(StringComparer.Ordinal);
                var pending = new Queue<string>();
                var work = new Queue<Mod>();
                work.Enqueue(root);
                var decisionIndex = 0;

                while (work.Count > 0 || pending.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (work.TryDequeue(out var mod))
                    {
                        if (mod.GetModDependencyList(overrideSettings: ignoreSettings?.Invoke(mod) == true) is not { } dependencies) continue;
                        foreach (var dependency in dependencies)
                        {
                            if (useGlobalBuild ? Knossos.IsEngineDependency(dependency.id) : useCustomBuild && dependency.id == "FSO") continue;
                            if (!requirements.TryGetValue(dependency.id, out var entries))
                            {
                                requirements.Add(dependency.id, entries = new List<Requirement>());
                                if (!selected.ContainsKey(dependency.id)) pending.Enqueue(dependency.id);
                            }
                            entries.Add(new Requirement(mod.id, dependency));

                            if (selected.TryGetValue(dependency.id, out var candidate) &&
                                (!SemanticVersion.SatisfiesDependency(dependency.version, candidate.Version) ||
                                candidate.Mod != null && !dependency.HasRequiredPackages(candidate.Mod)))
                            {
                                contributors = ModDependencyRequirements.GetContributors(dependency.id, requirements, entry => entry.ParentId);
                                return null;
                            }
                        }
                        continue;
                    }

                    var id = pending.Dequeue();
                    if (decisionIndex == choices.Count)
                    {
                        var combined = ModDependencyRequirements.Combine(requirements[id].Select(entry => entry.Dependency));
                        var options = GetCandidates(combined).GetEnumerator();
                        if (!options.MoveNext())
                        {
                            options.Dispose();
                            contributors = ModDependencyRequirements.GetContributors(id, requirements, entry => entry.ParentId);
                            return null;
                        }
                        choices.Add(new Decision(id, options));
                    }

                    var chosen = choices[decisionIndex++].Candidates.Current;
                    selected.Add(id, chosen);
                    if (chosen.Mod != null) work.Enqueue(chosen.Mod);
                }
                contributors = null!;
                selected.Remove(root.id);
                return selected;
            }

            IEnumerable<InstalledDependency> GetCandidates(ModDependency dependency)
            {
                if (dependency.id != "FSO")
                {
                    if (!mods.TryGetValue(dependency.id, out var installed))
                        mods.Add(dependency.id, installed = getMods(dependency.id));
                    foreach (var mod in dependency.MatchingMods(installed))
                        if (dependency.HasRequiredPackages(mod))
                            yield return new InstalledDependency(mod, null);
                }

                if (!builds.TryGetValue(dependency.id, out var engines))
                    builds.Add(dependency.id, engines = getBuilds(dependency.id));
                foreach (var build in dependency.MatchingBuilds(engines, true))
                    yield return new InstalledDependency(null, build);
            }
        }

    }
}
