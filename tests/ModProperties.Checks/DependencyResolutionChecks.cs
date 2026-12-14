using Knossos.NET.Classes.Fso;
using System.Collections;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.Mods;

static partial class Program
{
    private static ModDependency VersionRequirement(string id, string? version, params string[] packages) =>
        new() { id = id, version = version, packages = packages.ToList() };

    static void DependencyResolutionChecks()
    {
        Check(SemanticVersion.SastifiesDependency("[1.0,2.0)", "1.0.0") &&
            !SemanticVersion.SastifiesDependency("[1.0,2.0)", "2.0.0"), "intervals support short versions and respect open and closed bounds");
        Check(SemanticVersion.SastifiesDependency(">= 1.0.2, <=1.1.0", "1.1.0") &&
            !SemanticVersion.SastifiesDependency(">= 1.0.2 <=1.1.0", "1.0.1"), "comparison lists enforce all bounds, including <= metadata");
        Check(SemanticVersion.SastifiesDependency("1.0 - 2.0", "1.5.0") &&
            SemanticVersion.SastifiesDependency("(,2.0]", "1.5.0") &&
            SemanticVersion.SastifiesDependency("[1.5]", "1.5.0") &&
            SemanticVersion.SastifiesDependency("==1.5.0", "1.5.0"), "hyphen, upper-only, and exact ranges match the intended versions");
        Check(!SemanticVersion.SastifiesDependency("garbage", "0.0.0") &&
            !SemanticVersion.SastifiesDependency(">=bogus", "2.0.0") &&
            !SemanticVersion.SastifiesDependency(">=1.0.0 || <2.0.0", "1.5.0") &&
            !SemanticVersion.SastifiesDependency(">=1.0.0,", "1.5.0") &&
            !SemanticVersion.SastifiesDependency("0.0.0", "unknown") &&
            SemanticVersion.SastifiesDependency(null, "legacy label"), "malformed requirements cannot become 0.0.0 or silently match");
        Check(SemanticVersion.GetLowerBound("<=2.0.0 & >=1.0.0 & ~1.7.2") == "1.7.2" &&
            SemanticVersion.GetLowerBound("<=2.0.0") == null, "compression can use the strongest actual lower bound");
        Check(SemanticVersion.Compare("24.0.0-RC10", "24.0.0-rc2") > 0 &&
            SemanticVersion.Compare("24.0.0-99999999999999999999", "24.0.0-100000000000000000000") < 0 &&
            SemanticVersion.Compare("24.0.0-999", "24.0.0-alpha") < 0 &&
            SemanticVersion.Compare("24.0.0", "24.0.0+RC10") > 0, "FSO prereleases sort naturally, including long numeric labels and legacy + suffixes");

        var upper = VersionRequirement("assets", "<=1.1.0", "upper");
        var lower = VersionRequirement("assets", ">=1.0.2", "lower");
        var tilde = VersionRequirement("assets", "~1.0.1", "tilde");
        var any = VersionRequirement("assets", null, "any");
        var root = Make("root", "1.0.0", Pkg("limits", "required", upper, lower),
            Pkg("extras", "required", tilde, any));
        var merged = root.GetModDependencyList(filterDependencies: true)!.Single();
        Check(merged.packages!.ToHashSet().SetEquals(new[] { "upper", "lower", "tilde", "any" }) &&
            SemanticVersion.SastifiesDependency(merged.version, "1.0.2") &&
            !SemanticVersion.SastifiesDependency(merged.version, "1.0.1") &&
            !SemanticVersion.SastifiesDependency(merged.version, "1.1.0") &&
            upper.packages!.SequenceEqual(new[] { "upper" }), "range intersection keeps every bound and package without mutating declarations");

        root.packages.Clear();
        root.packages.Add(Pkg("contradiction", "required", VersionRequirement("assets", "<=1.0.1"), VersionRequirement("assets", "~1.0.2")));
        Check(root.GetModDependencyList(filterDependencies: true)!.Count == 2, "disjoint requirements remain visible to the existing launch conflict prompt");
        root.packages.Clear();
        root.packages.Add(Pkg("exact", "required", VersionRequirement("assets", "==1.0.3", "exact"), tilde, lower));
        Check(root.GetModDependencyList(filterDependencies: true)!.Single().packages!.Count == 3,
            "a compatible exact pin retains packages named by wider declarations");

        var catalog = new Catalog();
        var campaign = Make("campaign", "1.0.0", Pkg("core", "required", VersionRequirement("branch-a", null),
            VersionRequirement("branch-b", null), VersionRequirement("shared", null)));
        var branchA = Make("branch-a", "1.0.0", Pkg("core", "required", VersionRequirement("shared", ">=1.0.1", "textures")));
        var branchB = Make("branch-b", "1.0.0", Pkg("core", "required", VersionRequirement("shared", "<=1.0.2", "voices")));
        var sharedNewest = Make("shared", "2.0.0", Pkg("core", "required"), Pkg("textures", "optional"), Pkg("voices", "optional"));
        var sharedIncomplete = Make("shared", "1.0.2", Pkg("core", "required"), Pkg("textures", "optional"));
        var sharedGood = Make("shared", "1.0.1", Pkg("core", "required"), Pkg("textures", "optional"),
            Pkg("voices", "optional", VersionRequirement("audio", null)));
        var audio = Make("audio", "1.0.0", Pkg("core", "required"));
        catalog.Available.AddRange([campaign, branchA, branchB, sharedNewest, sharedIncomplete, sharedGood, audio]);

        Resolve(catalog, campaign, new(), false, out var plan);
        var shared = plan.Nodes.Single(n => n.Mod.id == "shared");
        Check(plan.Errors.Count == 0 && shared.Mod.version == "1.0.1" &&
            shared.Packages.Where(p => p.IsRequired).Select(p => p.Name).ToHashSet().SetEquals(new[] { "core", "textures", "voices" }) &&
            shared.Dependencies.Single().Node.Mod.id == "audio", "diamond dependencies choose one release that contains all requested packages");

        var graphType = typeof(Mod).Assembly.GetType("Knossos.NET.Classes.Mods.InstalledDependencyGraph")!;
        var resolveInstalled = graphType.GetMethod("Resolve")!;
        List<Mod> InstalledMods(string id) => catalog.Available.Where(mod => mod.id == id).ToList();
        List<FsoBuild> InstalledBuilds(string id) => [];
        var installed = (IDictionary?)resolveInstalled.Invoke(null,
            [campaign, false, (Func<string, List<Mod>>)InstalledMods, (Func<string, List<FsoBuild>>)InstalledBuilds]);
        Mod? SelectedMod(string id)
        {
            var entry = installed?[id];
            return entry?.GetType().GetProperty("Mod")!.GetValue(entry) as Mod;
        }
        Check(SelectedMod("shared")?.version == shared.Mod.version && SelectedMod("audio") == audio,
            "installed resolution picks the same compatible release and follows its packages");

        var releaseRoot = Make("releases", "1.0.0", Pkg("core", "required", VersionRequirement("choice", null)));
        var releaseNewest = Make("choice", "2.0.0", Pkg("core", "required", VersionRequirement("rejected", null), VersionRequirement("absent", null)));
        var releaseOlder = Make("choice", "1.0.0", Pkg("core", "required", VersionRequirement("good", null)));
        catalog.Available.AddRange([releaseRoot, releaseNewest, releaseOlder,
            Make("rejected", "1.0.0", Pkg("core", "required")), Make("good", "1.0.0", Pkg("core", "required"))]);
        Resolve(catalog, releaseRoot, new(), false, out plan);
        Check(plan.Errors.Count == 0 && plan.Nodes.Single(n => n.Mod.id == "choice").Mod.version == "1.0.0" &&
            !plan.Nodes.Any(n => n.Mod.id == "rejected") && plan.Nodes.Any(n => n.Mod.id == "good"),
            "backtracking replaces an incompatible release and its exclusive branches");

        var delayed = Make("delayed", "1.0.0", Pkg("core", "required", VersionRequirement("shared", null),
            VersionRequirement("intermediate", null)));
        var intermediary = Make("intermediate", "1.0.0", Pkg("core", "required", VersionRequirement("branch-b", null)));
        catalog.Available.AddRange([delayed, intermediary]);
        Resolve(catalog, delayed, new(), false, out plan);
        Check(plan.Errors.Count == 0 && plan.Nodes.Single(n => n.Mod.id == "shared").Mod.version == "1.0.1",
            "a requirement discovered after a release is selected can force it to be reconsidered");

        var developer = Make("developer-constraints", "1.0.0", Pkg("active", "required", lower), Pkg("inactive", "optional", upper));
        developer.devMode = true;
        developer.packages[1].isEnabled = false;
        developer.modSettings.customDependencies = [tilde];
        Check(developer.GetDependency("assets") == tilde && developer.GetDependency("assets", overrideSettings: true) == lower,
            "custom dependency overrides and disabled developer packages retain their behavior");

        sharedGood.packages.RemoveAll(p => p.name == "voices");
        Resolve(catalog, campaign, new(), false, out plan);
        Check(plan.Errors.Count == 1 && plan.Errors[0].Contains("shared") &&
            plan.Errors[0].Contains("branch-a") && plan.Errors[0].Contains("branch-b") && plan.Errors[0].Contains("voices"),
            "an unsatisfied shared requirement describes both branches and the required package");

        const string engineId = "test-engine-ranking";
        var stable = new FsoBuild(Path.GetFullPath("test-fso.exe")) { id = engineId, version = "23.0.0", stability = FsoStability.Stable };
        var rc = new FsoBuild(Path.GetFullPath("test-fso.exe")) { id = engineId, version = "24.0.0-RC2", stability = FsoStability.RC };
        Knossos.NET.Knossos.AddBuild(rc);
        Knossos.NET.Knossos.AddBuild(stable);
        try
        {
            Check(VersionRequirement(engineId, ">=23.0.0").SelectBuild() == stable &&
                VersionRequirement(engineId, ">23.0.0").SelectBuild() == rc,
                "engine compatibility keeps the stable build preference ahead of a newer RC and falls back as needed");
        }
        finally
        {
            Knossos.NET.Knossos.RemoveBuild(rc);
            Knossos.NET.Knossos.RemoveBuild(stable);
        }

        var wide = Make("wide", "1.0.0", Pkg("core", "required",
            Enumerable.Range(0, 260).Select(i => VersionRequirement("wide-" + i, null)).ToArray()));
        catalog.Available.AddRange(Enumerable.Range(0, 260).Select(i => Make("wide-" + i, "1.0.0", Pkg("core", "required"))));
        Resolve(catalog, wide, new(), false, out plan);
        Check(plan.Errors.Count == 0 && plan.Nodes.Count == 261, "valid dependency graphs can exceed the old 256-pass limit");
    }
}
