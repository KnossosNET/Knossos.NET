using Knossos.NET;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.ModProperties;
using Knossos.NET.Classes.Mods;
using Knossos.NET.ViewModels.Templates.Mods;
using System.Collections;
using System.Reflection;
using Knet = Knossos.NET.Knossos;

static partial class Program
{
    private static ModDependency VersionRequirement(string id, string? version, params string[] packages) =>
        new() { id = id, version = version, packages = packages.ToList() };

    static void DependencyResolutionChecks()
    {
        Check(SemanticVersion.SatisfiesDependency("[1.0,2.0)", "1.0.0") &&
            !SemanticVersion.SatisfiesDependency("[1.0,2.0)", "2.0.0"), "intervals support short versions and respect open and closed bounds");
        Check(SemanticVersion.SatisfiesDependency(">= 1.0.2, <=1.1.0", "1.1.0") &&
            !SemanticVersion.SatisfiesDependency(">= 1.0.2 <=1.1.0", "1.0.1"), "comparison lists enforce all bounds, including <= metadata");
        Check(SemanticVersion.SatisfiesDependency("1.0 - 2.0", "1.5.0") &&
            SemanticVersion.SatisfiesDependency("(,2.0]", "1.5.0") &&
            SemanticVersion.SatisfiesDependency("[1.5]", "1.5.0") &&
            SemanticVersion.SatisfiesDependency("==1.5.0", "1.5.0"), "hyphen, upper-only, and exact ranges match the intended versions");
        Check(!SemanticVersion.SatisfiesDependency("garbage", "0.0.0") &&
            !SemanticVersion.SatisfiesDependency(">=bogus", "2.0.0") &&
            !SemanticVersion.SatisfiesDependency(">=1.0.0 || <2.0.0", "1.5.0") &&
            !SemanticVersion.SatisfiesDependency(">=1.0.0,", "1.5.0") &&
            !SemanticVersion.SatisfiesDependency("0.0.0", "unknown") &&
            SemanticVersion.SatisfiesDependency(null, "legacy label"), "malformed requirements cannot become 0.0.0 or silently match");
        Check(SemanticVersion.GetLowerBound("<=2.0.0 & >=1.0.0 & ~1.7.2") == "1.7.2" &&
            SemanticVersion.GetLowerBound("<=2.0.0") == null, "compression can use the strongest actual lower bound");
        Check(SemanticVersion.Compare("24.0.0-RC10", "24.0.0-rc2") > 0 &&
            SemanticVersion.Compare("24.0.0-99999999999999999999", "24.0.0-100000000000000000000") < 0 &&
            SemanticVersion.Compare("24.0.0-999", "24.0.0-alpha") < 0 &&
            SemanticVersion.Compare("24.0.0", "24.0.0+RC10") > 0, "FSO prereleases sort naturally, including long numeric labels and legacy + suffixes");

        Check(SemanticVersion.Compare("24.0.0-RC2hotfix10", "24.0.0-rc2hotfix2") > 0 &&
            SemanticVersion.Compare("24.0.0-RC.10", "24.0.0-rc10") == 0,
            "prerelease labels split into successive text and number runs");
        Check(!SemanticVersion.SatisfiesDependency("~4.6.1", "4.6.1-rc1") &&
            SemanticVersion.SatisfiesDependency("~4.6.1", "4.6.2-rc1") &&
            !SemanticVersion.SatisfiesDependency("~1.0.2 & >=1.5.0", "1.5.0"),
            "tilde ranges respect prerelease precedence and remain on their original minor line");
        Check(SemanticVersion.SatisfiesDependency("1.0.0-2.0.0", "1.0.0-2.0.0") &&
            !SemanticVersion.SatisfiesDependency("1.0.0-2.0.0", "1.5.0"),
            "a compact hyphen belongs to a literal release label");
        Check(!SemanticVersion.SatisfiesDependency("0.0.0", new SemanticVersion("invalid")) &&
            SemanticVersion.SastifiesDependency(">=1.0.0", "2.0.0") &&
            SemanticVersion.SastifiesDependency(">=1.0.0", new SemanticVersion("2.0.0")),
            "typed matching rejects malformed versions and the original method name still forwards both overloads");

        var upper = VersionRequirement("assets", "<=1.1.0", "upper");
        var lower = VersionRequirement("assets", ">=1.0.2", "lower");
        var tilde = VersionRequirement("assets", "~1.0.1", "tilde");
        var any = VersionRequirement("assets", null, "any");
        var root = Make("root", "1.0.0", Pkg("limits", "required", upper, lower),
            Pkg("extras", "required", tilde, any));
        var merged = root.GetModDependencyList(filterDependencies: true)!.Single();
        Check(merged.packages!.ToHashSet().SetEquals(new[] { "upper", "lower", "tilde", "any" }) &&
            SemanticVersion.SatisfiesDependency(merged.version, "1.0.2") &&
            !SemanticVersion.SatisfiesDependency(merged.version, "1.0.1") &&
            !SemanticVersion.SatisfiesDependency(merged.version, "1.1.0") &&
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

        CheckCardDependencyStatus();
        CheckInstalledBuildResolution();
        CheckPlannerBuildSnapshot();

        var wide = Make("wide", "1.0.0", Pkg("core", "required",
            Enumerable.Range(0, 260).Select(i => VersionRequirement("wide-" + i, null)).ToArray()));
        catalog.Available.AddRange(Enumerable.Range(0, 260).Select(i => Make("wide-" + i, "1.0.0", Pkg("core", "required"))));
        Resolve(catalog, wide, new(), false, out plan);
        Check(plan.Errors.Count == 0 && plan.Nodes.Count == 261, "valid dependency graphs can exceed the old 256-pass limit");
    }

    private static void CheckCardDependencyStatus()
    {
        const string sharedId = "card-split-assets";
        var root = Make("card-dependency-root", "1.0.0",
            Pkg("graphics", "required", VersionRequirement(sharedId, ">=1.0.0", "textures")),
            Pkg("sound", "required", VersionRequirement(sharedId, ">=1.0.0", "voices")));
        root.installed = true;
        var newest = Make(sharedId, "1.0.2", Pkg("textures", "required"));
        var older = Make(sharedId, "1.0.1", Pkg("voices", "required"));
        var card = new ModCardViewModel(root);
        Knet.AddMod(newest);
        Knet.AddMod(older);
        try
        {
            Check(root.GetMissingDependenciesList().Count == 0 &&
                root.GetMissingDependenciesList(filterdeps: true).Single().packages!.SequenceEqual(["voices"]),
                "split packages satisfy the raw declarations but leave one missing package on the grouped release");
            Pump(card.CheckDependencyActiveVersion());
            Check(Equals(card.BorderColor, KnUtils.GetResourceColor("FuturisticModMissingDependencies")) &&
                !Equals(card.BorderColor, KnUtils.GetResourceColor("FuturisticBorder")),
                "the mod card flags packages split across independently compatible releases");

            root.packages[0].dependencies![0].version = "~1.0.2";
            root.packages[1].dependencies![0].version = "<=1.0.1";
            Pump(card.CheckDependencyActiveVersion());
            Check(Equals(card.BorderColor, KnUtils.GetResourceColor("FuturisticBorder")),
                "a direct version conflict with both sides installed is not reported by the card as a missing dependency");

            UnregisterDependencyFixture(newest);
            Pump(card.CheckDependencyActiveVersion());
            Check(Equals(card.BorderColor, KnUtils.GetResourceColor("FuturisticModMissingDependencies")) &&
                root.GetMissingDependenciesList(filterdeps: true).Single().version == "~1.0.2",
                "the card flags only the absent side when conflicting requirements are no longer both installed");
        }
        finally
        {
            UnregisterDependencyFixture(newest);
            UnregisterDependencyFixture(older);
        }
    }

    private static void CheckInstalledBuildResolution()
    {
        const string engineId = "test-engine-ranking";
        var stable = new FsoBuild(Path.GetFullPath("test-fso.exe")) { id = engineId, version = "23.0.0", stability = FsoStability.Stable };
        var rc = new FsoBuild(Path.GetFullPath("test-fso.exe")) { id = engineId, version = "24.0.0-RC2", stability = FsoStability.RC };
        stable.executables.Add(new FsoFile("test-fso.exe", stable.folderPath, FsoExecType.Release, default, default) { isValid = true });
        rc.executables.Add(new FsoFile("test-fso.exe", rc.folderPath, FsoExecType.Release, default, default) { isValid = true });
        var support = Make("test-engine-support", "1.0.0", Pkg("core", "required", VersionRequirement(engineId, ">23.0.0")));
        var root = Make("test-engine-root", "1.0.0", Pkg("core", "required", VersionRequirement(engineId, ">=23.0.0"),
            VersionRequirement(support.id, null)));
        var resolveBuild = typeof(Mod).GetMethod("ResolveInstalledBuild", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Knet.AddBuild(rc);
        Knet.AddBuild(stable);
        Knet.AddMod(support);
        try
        {
            Check(VersionRequirement(engineId, ">=23.0.0").SelectBuild() == stable &&
                VersionRequirement(engineId, ">23.0.0").SelectBuild() == rc,
                "engine compatibility keeps the stable build preference ahead of a newer RC and falls back as needed");
            Check(ReferenceEquals(resolveBuild.Invoke(root, null), rc),
                "executable availability resolves transitive engine requirements when multiple direct builds qualify");
            Knet.RemoveBuild(rc);
            Check(ReferenceEquals(resolveBuild.Invoke(root, null), stable),
                "a single remaining direct build is available through the legacy fallback after a build is removed");
        }
        finally
        {
            Knet.RemoveBuild(rc);
            Knet.RemoveBuild(stable);
            UnregisterDependencyFixture(support);
        }
    }

    private static void CheckPlannerBuildSnapshot()
    {
        const string id = "test-build-snapshot";
        var platform = KnUtils.IsWindows ? "windows" : KnUtils.IsLinux ? "linux" : "macosx";
        var arch = KnUtils.CpuArch == "X64" ? "X86_64" : KnUtils.CpuArch == "Arm64" ? "ARM64" : "X86";
        Mod Engine(string version)
        {
            var package = Pkg("platform", "required");
            package.environment = platform + " && " + arch;
            var build = Make(id, version, package);
            build.type = ModType.engine;
            build.installed = true;
            build.stability = "stable";
            return build;
        }
        var catalog = new Catalog();
        catalog.Installed.AddRange([Engine("1.0.0"), Engine("2.0.0")]);
        var cache = new ModPackagePlanCache();
        var outcomes = new List<string>();
        foreach (var (rootId, constraint) in new[] { ("older-build-root", "<2.0.0"), ("newer-build-root", ">=2.0.0") })
        {
            var root = Make(rootId, "1.0.0", Pkg("core", "required", VersionRequirement(id, constraint)));
            var planner = new ModPackagePlanner(catalog, new Dictionary<string, bool>(), false, _ => { }, cache);
            var task = planner.BuildAsync(root, CancellationToken.None);
            Pump(task);
            outcomes.Add(planner.Nodes.Single(node => node.Engine).Mod.version);
        }
        Check(outcomes.SequenceEqual(["1.0.0", "2.0.0"]) && catalog.InstalledReads == 3 && catalog.VersionReads == 0,
            "different ranges filter the same installed build snapshot independently");
    }

    private static void UnregisterDependencyFixture(Mod mod) =>
        typeof(Knet).GetMethod("UnregisterMod", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [mod]);
}
