using Knossos.NET.Classes.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Knossos.NET.Classes.Mods
{
    internal static class ModDependencyRequirements
    {
        public static ModDependency Combine(IEnumerable<ModDependency> dependencies)
        {
            var declarations = dependencies.ToArray();
            if (declarations.Length == 1) return declarations[0];

            var versions = declarations.Select(dep => dep.version).Where(version => version != null).Distinct(StringComparer.Ordinal);
            var version = string.Join(" & ", versions);
            var packages = declarations.SelectMany(dep => dep.packages ?? []).Distinct(StringComparer.Ordinal).ToList();
            return new ModDependency
            {
                id = declarations[0].id,
                version = version.Length == 0 && declarations.All(dep => dep.version == null) ? null : version,
                packages = packages.Count == 0 ? null : packages,
                Declarations = declarations.SelectMany(dep => dep.Declarations ?? [dep]).ToArray()
            };
        }

        // Decisions outside the incoming dependency paths cannot fix a failed requirement.
        public static HashSet<string> GetContributors<T>(string id, Dictionary<string, List<T>> requirements,
            Func<T, string> getParent)
        {
            var contributors = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            pending.Push(id);
            while (pending.TryPop(out var current))
                if (contributors.Add(current) && requirements.TryGetValue(current, out var entries))
                    foreach (var entry in entries)
                        pending.Push(getParent(entry));
            return contributors;
        }

        public static List<ModDependency> ForLaunch(IEnumerable<ModDependency> dependencies)
        {
            var result = new List<ModDependency>();
            foreach (var group in dependencies.GroupBy(dep => dep.id, StringComparer.Ordinal))
            {
                var combined = Combine(group);
                if (ModVersionConstraint.Parse(combined.version).CanMatch)
                {
                    result.Add(combined);
                    continue;
                }

                // Keep the existing Continue/Cancel path when the original requirements conflict.
                foreach (var sameVersion in group.GroupBy(dep => dep.version))
                {
                    var alternative = Combine(sameVersion);
                    if (alternative.version != null || alternative.packages?.Count > 0)
                        result.Add(alternative);
                }
            }
            return result;
        }
    }
}
