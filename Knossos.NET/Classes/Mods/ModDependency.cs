using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.NebulaApi;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.Mods
{
    public class ModDependency
    {
        public string id { get; set; } = string.Empty;
        public string? version { get; set; }
        public List<string>? packages { get; set; }

        // Retain the declarations behind a merged requirement for conflict diagnostics.
        [JsonIgnore]
        internal IReadOnlyList<ModDependency>? Declarations { get; init; }

        [JsonIgnore]
        public ModDependency? originalDependency;

        public Mod? SelectMod() => SelectMod(null);

        internal Mod? SelectMod(IEnumerable<Mod>? installed)
        {
            if (id == "FSO") return null;

            var candidates = MatchingMods(installed ?? Knossos.GetInstalledModList(id)).ToList();
            // A lower installed version may already have every required package. Return the
            // newest version as a repair candidate when none of them has all the packages.
            return candidates.FirstOrDefault(HasRequiredPackages) ?? candidates.FirstOrDefault();
        }

        internal bool HasRequiredPackages(Mod mod) =>
            packages == null || packages.All(mod.IsPackageInstalled);

        internal IEnumerable<Mod> MatchingMods(IEnumerable<Mod> mods) =>
            MatchingVersions(mods.Where(mod => mod.id == id && mod.type != ModType.engine), mod => mod.version)
                .OrderByDescending(candidate => candidate.Version).Select(candidate => candidate.Release);

        /// <summary>Ranks matching Nebula releases with the established FSO stability preference.</summary>
        internal IEnumerable<Mod> MatchingNebulaMods(IEnumerable<Mod> mods) =>
            MatchingVersions(mods.Where(mod => mod.id == id), mod => mod.version)
                .OrderBy(candidate => candidate.Release.type == ModType.engine
                    ? FsoBuild.GetFsoStability(candidate.Release.stability, candidate.Release.id) : FsoStability.Stable)
                .ThenByDescending(candidate => candidate.Version).Select(candidate => candidate.Release);

        public async Task<Mod?> SelectModNebula(List<Mod>? mods = null) =>
            MatchingNebulaMods(mods ?? await Nebula.GetAllModsWithID(id)).FirstOrDefault();

        internal IEnumerable<FsoBuild> MatchingBuilds(IEnumerable<FsoBuild> builds, bool onlyWithValidExecutable) =>
            MatchingVersions(builds.Where(build => build.id == id && (!onlyWithValidExecutable || build.IsValidBuild())), build => build.version)
                .OrderBy(candidate => candidate.Release.stability).ThenByDescending(candidate => candidate.Version)
                .Select(candidate => candidate.Release);

        private IEnumerable<(T Release, SemanticVersion Version)> MatchingVersions<T>(IEnumerable<T> releases, Func<T, string> versionOf)
        {
            var constraint = ModVersionConstraint.Parse(version);
            foreach (var release in releases)
                if (constraint.TryMatch(versionOf(release), out var parsed))
                    yield return (release, parsed);
        }

        public FsoBuild? SelectBuild(bool onlyWithValidExecutable = false) =>
            MatchingBuilds(Knossos.GetInstalledBuildsList(id), onlyWithValidExecutable).FirstOrDefault();

        public override string ToString() => id + " " + version;
    }
}
