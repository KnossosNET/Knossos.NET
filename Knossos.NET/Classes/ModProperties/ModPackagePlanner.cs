using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.Classes.Settings;
using Knossos.NET.ViewModels;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.ModProperties
{
    /// <summary>Retrieves detached metadata so a pending plan never changes installed mods.</summary>
    public class ModPackageCatalog
    {
        private readonly Dictionary<string, Task<List<Mod>>> versions = new();
        private readonly Dictionary<string, Task<Mod>> details = new();
        public static string Key(Mod mod) => mod.id + "@" + mod.version;
        public static Mod Copy(Mod mod)
        {
            var copy = JsonSerializer.Deserialize<Mod>(JsonSerializer.Serialize(mod))!;
            copy.fullPath = mod.fullPath;
            copy.folderName = mod.folderName;
            copy.modSettings = mod.modSettings;
            copy.fullDataLoaded = mod.fullDataLoaded;
            return copy;
        }
        public virtual void Refresh() { versions.Clear(); details.Clear(); }
        public virtual async Task<List<Mod>> GetVersionsAsync(string id)
        {
            if (!versions.TryGetValue(id, out var task)) versions[id] = task = Nebula.GetAllModsWithID(id);
            try { return await task; }
            catch { versions.Remove(id); throw; }
        }
        public virtual async Task<Mod> GetDetailsAsync(Mod mod)
        {
            var key = Key(mod);
            if (!details.TryGetValue(key, out var task)) details[key] = task = LoadAsync(mod);
            try { return Copy(await task); }
            catch { details.Remove(key); throw; }
        }
        private static async Task<Mod> LoadAsync(Mod source)
        {
            var mod = Copy(source);
            if (!await mod.LoadFulLNebulaData()) throw new InvalidOperationException("Could not load " + mod.title + " " + mod.version + ". Retry when Nebula is available.");
            return mod;
        }
        public virtual List<Mod> GetInstalled(string id)
        {
            var result = Knossos.GetInstalledModList(id);
            foreach (var mod in result) mod.ReLoadJson();
            foreach (var build in Knossos.GetInstalledBuildsList(id).Where(b => b.IsValidBuild() && b.modData != null))
            {
                var mod = Copy(build.modData!);
                mod.installed = true;
                mod.fullPath = build.folderPath;
                result.Add(mod);
            }
            return result.Select(Copy).ToList();
        }
        public virtual Mod? GetInstalledBuild(ModDependency dependency)
        {
            var build = dependency.SelectBuild(true);
            if (build?.modData == null) return null;
            var mod = Copy(build.modData);
            mod.installed = true;
            mod.fullPath = build.folderPath;
            return mod;
        }
        public virtual async Task<bool> CanDevelopAsync(string id) => Nebula.userIsLoggedIn &&
            (!Knossos.inSingleTCMode || CustomLauncher.MenuDisplayNebulaLoginEntry) &&
            (await Nebula.GetEditableModIDs())?.Contains(id) == true;
    }

    public sealed class ModPackagePlanNode
    {
        public Mod Mod { get; }
        public Mod? Installed { get; }
        public List<ModPackageSelectionViewModel> Packages { get; } = new();
        public List<(ModPackagePlanNode Node, string Origin)> Dependencies { get; } = new();
        public bool Engine => Mod.type == ModType.engine;
        public ModPackagePlanNode(Mod mod, Mod? installed) { Mod = mod; Installed = installed; }
        public bool HasChanges => Installed == null || !Engine && (global::Knossos.NET.Classes.Mods.Mod.IsMetaUpdate(Mod, Installed) ||
            Installed.devMode && Packages.Any(p => !p.Installed) || Packages.Any(p =>
                !Installed.devMode && p.Installed != p.IsSelected || Installed.devMode && p.IsSelected !=
                (Installed.packages.FirstOrDefault(x => x.name == p.Name)?.isEnabled ?? false)));
        public Mod ToInstallMod(bool developer)
        {
            var copy = ModPackageCatalog.Copy(Mod);
            copy.devMode = developer;
            for (var i = 0; i < copy.packages.Count; i++)
            {
                var selection = Packages.FirstOrDefault(p => p.Name == copy.packages[i].name);
                // Developer packages are always retained on disk, independently of activation.
                copy.packages[i].isSelected = developer || selection?.IsSelected == true;
            }
            if (Engine) copy.packages.RemoveAll(p => !p.isSelected);
            return copy;
        }
    }

    /// <summary>Read-only metadata snapshots reused for package changes within one version.</summary>
    public sealed class ModPackagePlanCache
    {
        private readonly Dictionary<string, List<Mod>> installed = new();
        private readonly Dictionary<string, Task<Mod>> details = new();
        private readonly Dictionary<string, Mod> localDetails = new();
        private readonly Dictionary<string, Task<List<Mod>>> versions = new();
        private readonly Dictionary<string, Mod?> builds = new();
        public List<Mod> GetInstalled(ModPackageCatalog catalog, string id)
        {
            if (!installed.TryGetValue(id, out var mods)) installed[id] = mods = catalog.GetInstalled(id);
            return mods;
        }
        public Mod? GetInstalledBuild(ModPackageCatalog catalog, ModDependency dependency)
        {
            var key = dependency.id + "@" + dependency.version;
            if (!builds.TryGetValue(key, out var build)) builds[key] = build = catalog.GetInstalledBuild(dependency);
            return build;
        }
        public Task<List<Mod>> GetVersionsAsync(ModPackageCatalog catalog, string id, CancellationToken token)
        {
            if (!versions.TryGetValue(id, out var task)) versions[id] = task = catalog.GetVersionsAsync(id);
            return task.WaitAsync(token);
        }
        public Mod GetLocalDetails(Mod source)
        {
            var key = ModPackageCatalog.Key(source);
            if (!localDetails.TryGetValue(key, out var mod)) localDetails[key] = mod = ModPackageCatalog.Copy(source);
            return mod;
        }
        public async Task<Mod> GetDetailsAsync(ModPackageCatalog catalog, Mod source, CancellationToken token)
        {
            var key = ModPackageCatalog.Key(source);
            if (!details.TryGetValue(key, out var task)) details[key] = task = catalog.GetDetailsAsync(source);
            try { return await task.WaitAsync(token); }
            catch when (task.IsFaulted || task.IsCanceled) { details.Remove(key); throw; }
        }
    }

    /// <summary>Resolves one compatible release per mod ID while following selected packages.</summary>
    public sealed class ModPackagePlanner
    {
        private readonly ModPackageCatalog catalog;
        private readonly IReadOnlyDictionary<string, bool> preferences;
        private readonly Action<ModPackageSelectionViewModel> changed;
        private readonly bool developer;
        private readonly ModPackagePlanCache cache;
        private readonly Dictionary<string, ModPackagePlanNode> nodes = new();
        public List<string> Errors { get; } = new();
        public IReadOnlyCollection<ModPackagePlanNode> Nodes => nodes.Values;
        public ModPackagePlanner(ModPackageCatalog catalog, IReadOnlyDictionary<string, bool> preferences,
            bool developer, Action<ModPackageSelectionViewModel> changed, ModPackagePlanCache? cache = null)
        { this.catalog = catalog; this.preferences = preferences; this.developer = developer; this.changed = changed; this.cache = cache ?? new(); }

        private sealed record Requirement(ModPackagePlanNode Parent, string Package, ModDependency Dependency)
        {
            public string Origin => "Required by " + Parent.Mod.title + " / " + Package;
        }

        private sealed record Decision(string Id, IAsyncEnumerator<Mod?> Candidates)
        {
            public HashSet<string> FailedAlongside { get; } = new(StringComparer.Ordinal);
        }

        private sealed record ResolutionFailure(string Message, HashSet<string> Contributors);

        public async Task<ModPackagePlanNode> BuildAsync(Mod source, CancellationToken token)
        {
            var decisions = new List<Decision>();
            Errors.Clear();
            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    nodes.Clear();
                    var root = await CreateNodeAsync(source, true, token);
                    if (root.Engine)
                    {
                        if (root.Packages.Count == 0) Errors.Add("This build has no packages compatible with your operating system and processor.");
                        return root;
                    }

                    var error = await ResolveAsync(root, decisions, token);
                    if (error == null) return root;

                    // Replay the selected prefix using cached metadata. Any packages and edges
                    // introduced by a rejected release are rebuilt from the remaining choices.
                    while (decisions.Count > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        var last = decisions[^1];
                        if (error.Contributors.Contains(last.Id))
                        {
                            last.FailedAlongside.UnionWith(error.Contributors);
                            if (await last.Candidates.MoveNextAsync()) break;
                            error.Contributors.UnionWith(last.FailedAlongside);
                        }
                        decisions.RemoveAt(decisions.Count - 1);
                        await last.Candidates.DisposeAsync();
                    }
                    if (decisions.Count == 0)
                    {
                        Errors.Add(error.Message);
                        return root;
                    }
                }
            }
            finally
            {
                foreach (var decision in decisions)
                    await decision.Candidates.DisposeAsync();
            }
        }

        private async Task<ResolutionFailure?> ResolveAsync(ModPackagePlanNode root, List<Decision> decisions, CancellationToken token)
        {
            var requirements = new Dictionary<string, List<Requirement>>(StringComparer.Ordinal);
            var skipped = new HashSet<string>(StringComparer.Ordinal);
            var expanded = new HashSet<(ModPackagePlanNode Node, ModPackageSelectionViewModel? Package)>();
            var work = new Queue<ModPackagePlanNode>();
            var pending = new Queue<string>();
            var decisionIndex = 0;
            work.Enqueue(root);

            while (work.Count > 0 || pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                if (work.TryDequeue(out var node))
                {
                    if (node.Mod.modSettings.customDependencies is { } custom)
                    {
                        if (expanded.Add((node, null)))
                            foreach (var dependency in custom)
                                if (Register(new Requirement(node, "custom dependencies", dependency)) is { } error)
                                    return error;
                    }
                    else
                    {
                        foreach (var package in node.Packages)
                            if (package.IsSelected && package.Package.dependencies is { Length: > 0 } dependencies && expanded.Add((node, package)))
                                foreach (var dependency in dependencies)
                                    if (Register(new Requirement(node, package.Name, dependency)) is { } error)
                                        return error;
                    }
                    continue;
                }

                var id = pending.Dequeue();
                var required = requirements[id];
                var combined = ModDependencyRequirements.Combine(required.Select(r => r.Dependency));
                if (!ModVersionConstraint.Parse(combined.version).CanMatch) return Fail(id);

                if (decisionIndex == decisions.Count)
                {
                    var candidates = GetCandidatesAsync(combined, token).GetAsyncEnumerator(token);
                    decisions.Add(new Decision(id, candidates));
                    if (!await candidates.MoveNextAsync())
                    {
                        decisions.RemoveAt(decisions.Count - 1);
                        await candidates.DisposeAsync();
                        return Fail(id);
                    }
                }

                var chosen = decisions[decisionIndex++];
                if (chosen.Candidates.Current is not { } candidate)
                {
                    skipped.Add(id);
                    continue;
                }

                var child = await CreateNodeAsync(candidate, false, token);
                foreach (var requirement in required)
                    if (!Apply(child, requirement)) return Fail(id);
                if (!child.Engine) work.Enqueue(child);
            }

            PublishEdges();
            return null;

            void PublishEdges()
            {
                foreach (var (id, required) in requirements)
                    if (nodes.TryGetValue(id, out var child))
                        foreach (var branch in required.GroupBy(r => r.Parent))
                            branch.Key.Dependencies.Add((child, "Required by " + branch.Key.Mod.title + " / " +
                                string.Join(", ", branch.Select(r => r.Package).Distinct(StringComparer.Ordinal))));
            }

            ResolutionFailure Fail(string id)
            {
                PublishEdges();
                return new ResolutionFailure(DescribeFailure(id, requirements[id]),
                    ModDependencyRequirements.GetContributors(id, requirements, entry => entry.Parent.Mod.id));
            }

            ResolutionFailure? Register(Requirement requirement)
            {
                var id = requirement.Dependency.id;
                if (!requirements.TryGetValue(id, out var demanded))
                {
                    requirements.Add(id, demanded = new List<Requirement>());
                    if (!nodes.ContainsKey(id)) pending.Enqueue(id);
                }
                demanded.Add(requirement);
                if (nodes.TryGetValue(id, out var child) && !Apply(child, requirement))
                    return Fail(id);

                if (skipped.Contains(id) && !ModVersionConstraint.Parse(
                    ModDependencyRequirements.Combine(demanded.Select(r => r.Dependency)).version).CanMatch)
                    return Fail(id);
                return null;
            }

            bool Apply(ModPackagePlanNode child, Requirement requirement)
            {
                if (!SemanticVersion.SastifiesDependency(requirement.Dependency.version, child.Mod.version))
                    return false;
                if (child.Engine || requirement.Dependency.packages is not { } packages) return true;

                foreach (var name in packages)
                {
                    var selected = child.Packages.FirstOrDefault(p => p.Name == name);
                    if (selected == null) return false;
                    var wasSelected = selected.IsSelected;
                    selected.Require(requirement.Origin);
                    if (!wasSelected) work.Enqueue(child);
                }
                return true;
            }
        }

        private static string DescribeFailure(string id, List<Requirement> requirements)
        {
            var details = requirements.Select(r => r.Origin + " (" + (r.Dependency.version ?? "any version") +
                (r.Dependency.packages is { Count: > 0 } packages ? ", packages " + string.Join(", ", packages) : "") + ")")
                .Distinct(StringComparer.Ordinal);
            return "No compatible version is available for " + id + ". " + string.Join("; ", details);
        }

        private async IAsyncEnumerable<Mod?> GetCandidatesAsync(ModDependency dependency, [EnumeratorCancellation] CancellationToken token)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var found = false;
            if (!Knossos.inSingleTCMode)
            {
                foreach (var installed in dependency.MatchingMods(cache.GetInstalled(catalog, dependency.id)))
                {
                    token.ThrowIfCancellationRequested();
                    if (!dependency.HasRequiredPackages(installed) || !seen.Add(installed.version)) continue;
                    found = true;
                    yield return installed;
                }

                if (cache.GetInstalledBuild(catalog, dependency) is { } build && seen.Add(build.version))
                {
                    found = true;
                    yield return build;
                }
                foreach (var installed in dependency.MatchingNebulaMods(cache.GetInstalled(catalog, dependency.id))
                    .Where(mod => mod.type == ModType.engine))
                {
                    token.ThrowIfCancellationRequested();
                    if (!seen.Add(installed.version)) continue;
                    found = true;
                    yield return installed;
                }
            }

            var published = await cache.GetVersionsAsync(catalog, dependency.id, token);
            var engine = dependency.id == "FSO" || published.Any(mod => mod.type == ModType.engine);
            foreach (var candidate in dependency.MatchingNebulaMods(published))
            {
                token.ThrowIfCancellationRequested();
                if (!seen.Add(candidate.version)) continue;
                var metadata = await GetMetadataAsync(candidate, token);
                if (candidate.type == ModType.engine)
                {
                    if (FsoBuild.SelectBestPackage(metadata.packages) == null) continue;
                    found = true;
                    yield return metadata;
                }
                else
                {
                    var installed = cache.GetInstalled(catalog, candidate.id).FirstOrDefault(mod => mod.version == candidate.version);
                    if (dependency.packages?.Any(name =>
                        !metadata.IsPackageInstalled(name) && installed?.IsPackageInstalled(name) != true) == true) continue;
                    found = true;
                    yield return candidate;
                }
            }

            // Some platforms and custom launchers supply their engine outside this plan.
            if (engine && !found)
                yield return null;
        }

        private async Task<ModPackagePlanNode> CreateNodeAsync(Mod source, bool root, CancellationToken token)
        {
            var key = ModPackageCatalog.Key(source);
            var installedVersions = cache.GetInstalled(catalog, source.id);
            var installed = installedVersions.FirstOrDefault(m => m.version == source.version);
            var metadata = await GetMetadataAsync(source, token);
            token.ThrowIfCancellationRequested();
            // Keep installed-only packages, including unpublished developer content.
            if (installed != null)
            {
                var installedOnly = installed.packages.Where(p => metadata.packages.All(x => x.name != p.name)).ToList();
                if (installedOnly.Count > 0)
                {
                    metadata = ModPackageCatalog.Copy(metadata);
                    metadata.packages.AddRange(installedOnly);
                }
            }
            var node = new ModPackagePlanNode(metadata, installed);
            nodes.Add(source.id, node);
            var previous = installedVersions.MaxBy(m => new SemanticVersion(m.version));
            Mod? previousMetadata = null;
            if (installed == null && previous != null)
            {
                try { previousMetadata = await GetMetadataAsync(previous, token); }
                catch (OperationCanceledException) { throw; }
                catch { previousMetadata = previous; }
            }
            var bestPackage = node.Engine ? FsoBuild.SelectBestPackage(metadata.packages) : null;
            foreach (var pkg in metadata.packages.Where(p => !node.Engine || p == bestPackage))
            {
                var current = installed?.packages.FirstOrDefault(p => p.name == pkg.name);
                var selected = installed != null ? current != null && (!installed.devMode || current.isEnabled) : pkg.status != "optional";
                var history = "";
                var color = "#A9B8C8";
                if (installed == null && previous != null && pkg.status != "required")
                {
                    var wasInstalled = previous.packages.Any(p => p.name == pkg.name);
                    var existed = previousMetadata?.packages.Any(p => p.name == pkg.name) == true;
                    selected = wasInstalled || (!existed && pkg.status != "optional");
                    history = wasInstalled ? "Selected in " + previous.version : existed ? "Not installed in " + previous.version : "New package";
                    color = wasInstalled ? "#86D98A" : existed ? "#E0AC72" : "#89C8FF";
                }
                if (preferences.TryGetValue(key + "/" + pkg.name, out var preference)) selected = preference;
                var item = new ModPackageSelectionViewModel(metadata, pkg, installed, installed?.devMode ?? (root && developer), selected, history, color, changed, addOnly: !root);
                if (pkg.status == "required" || (root && developer && installed == null)) item.Require("");
                if (node.Engine) item.Require("Selected automatically for this platform");
                node.Packages.Add(item);
            }
            return node;
        }
        private async Task<Mod> GetMetadataAsync(Mod source, CancellationToken token)
        {
            if (source.modSource == ModSource.local || source.installed && source.type == ModType.engine) return cache.GetLocalDetails(source);
            if (source.installed)
            {
                // Installed JSON contains only downloaded packages. Use published metadata to expose
                // missing options and distinguish a previously skipped package from a newly added one.
                var versions = await cache.GetVersionsAsync(catalog, source.id, token);
                var published = versions.FirstOrDefault(m => m.version == source.version);
                if (published == null) return ModPackageCatalog.Copy(source);
                source = ModPackageCatalog.Copy(published);
                source.installed = false;
            }
            return await cache.GetDetailsAsync(catalog, source, token);
        }
    }
}
