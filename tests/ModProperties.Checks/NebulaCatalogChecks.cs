using System.Reflection;
using System.Text.Json;
using Knossos.NET;
using Knossos.NET.Classes;
using Knossos.NET.Models;
using Knossos.NET.ViewModels;

static partial class Program
{
    static void NebulaCatalogChecks(string output, string? downloadedCatalog)
    {
        const BindingFlags staticInternals = BindingFlags.Static | BindingFlags.NonPublic;
        const BindingFlags instanceInternals = BindingFlags.Instance | BindingFlags.NonPublic;
        var catalogType = typeof(Nebula).Assembly.GetType("Knossos.NET.Models.NebulaCatalog")!;
        var read = catalogType.GetMethod("ReadAsync", staticInternals)!;
        object Read(string path)
        {
            var task = (Task)read.Invoke(null, new object[] { path, CancellationToken.None })!;
            Pump(task);
            return task.GetType().GetProperty("Result")!.GetValue(task)!;
        }
        List<Mod> Releases(object snapshot) =>
            (List<Mod>)catalogType.GetMethod("GetReleases", instanceInternals)!.Invoke(snapshot, new object?[] { null })!;
        List<Mod> Dlcs(object snapshot) =>
            (List<Mod>)catalogType.GetMethod("GetDlcs", instanceInternals)!.Invoke(snapshot, null)!;

        var incompatibleOs = KnUtils.IsWindows ? "linux" : "windows";
        var path = Path.Combine(output, "repo_v2.json");
        File.WriteAllText(path, @"
        {
          ""mods"": [
            {""id"":""Target"",""version"":""4.10.0"",""last_update"":""2026-12-07""},
            {""id"":""Target"",""version"":""4.9.0"",""last_update"":""2026-10-07""},
            {""id"":""OtherTC"",""version"":""1.0.0""}
          ],
          ""engines"": [
            {""id"":""FSO"",""version"":""1.0.0"",""stability"":""stable"",""compatibility"":[""OTHER_OS && x86_64""]},
            {""id"":""FSO"",""version"":""2.0.0"",""stability"":""stable"",""compatibility"":[""OTHER_OS && x86_64"",""""]}
          ],
          ""dlcs"": [
            {""id"":""SampleDlc"",""version"":""1.0.0"",""compatibility"":[""Target && >=4.3.3 && <=4.9.0""]},
            {""id"":""SampleDlc"",""version"":""1.1.0"",""compatibility"":[]}
          ],
          ""data"": [
            {""id"":""Target"",""type"":""mod"",""title"":""Target Title"",""parent"":""FS2"",""tile"":""target.png"",
             ""tags"":""Campaign, voice acting, campaign, multiplayer"",""first_release"":""2026-01-01""},
            {""id"":""OtherTC"",""type"":""tc"",""title"":""Other TC"",""parent"":null,""tags"":""Conversion""},
            {""id"":""FSO"",""type"":""engine"",""title"":""FreeSpace Open""},
            {""id"":""SampleDlc"",""type"":""dlc"",""title"":""Sample DLC"",""parent"":""FS2"",""tags"":""missions, weapons""}
          ],
          ""mirrors"": [
            {""type"":""main"",""url"":""https://files.example/storage""},
            {""type"":""main"",""url"":""https://backup.example/storage""},
            {""type"":""cold"",""url"":""https://files.example/storage/cold""}
          ]
        }".Replace("OTHER_OS", incompatibleOs));
        var catalog = Read(path);
        var mods = Releases(catalog);
        var dlcs = Dlcs(catalog);
        var newest = mods.Single(mod => mod.id == "Target" && mod.version == "4.10.0");
        Check(newest.title == "Target Title" && newest.parent == "FS2" && newest.tile == "target.png"
            && newest.firstRelease == "2026-01-01" && newest.lastUpdate == "2026-12-07"
            && mods.Count(mod => mod.id == "Target") == 2 && mods.All(mod => mod.type != ModType.dlc)
            && dlcs.Count == 2 && dlcs.All(dlc => dlc.tags == "missions, weapons"),
            "V2 joins shared metadata by ID and keeps DLC releases in their own inventory");
        newest.tags = "a local change";
        Check(Releases(catalog).First(mod => mod.id == newest.id).tags == "Campaign, voice acting, campaign, multiplayer",
            "editing a client model cannot mutate the catalog");
        var engines = mods.Where(mod => mod.type == ModType.engine).ToArray();
        var compatible = typeof(Nebula).GetMethod("IsCatalogBuildCompatible", staticInternals)!;
        Check(!(bool)compatible.Invoke(null, new object[] { engines[0] })!
            && (bool)compatible.Invoke(null, new object[] { engines[1] })!,
            "the catalog hides known incompatible builds and retains builds with incomplete platform metadata");

        var savedCatalog = typeof(Nebula).GetField("catalog", staticInternals)!;
        var originalCatalog = savedCatalog.GetValue(null);
        var originalSettings = Knossos.NET.Knossos.globalSettings;
        savedCatalog.SetValue(null, catalog);
        try
        {
            var matching = typeof(Nebula).GetMethod("GetCatalogDlcReleases", staticInternals)!;
            List<Mod> ForTarget(Mod target) => (List<Mod>)matching.Invoke(null, new object[] { target })!;
            Check(ForTarget(newest).Select(mod => mod.version).SequenceEqual(new[] { "1.1.0" })
                && ForTarget(mods.Single(mod => mod.version == "4.9.0")).Count == 2
                && ForTarget(mods.Single(mod => mod.id == "OtherTC")).Count == 0
                && Nebula.GetAllModsWithID(null).Result.All(mod => mod.type != ModType.dlc),
                "DLC lookup applies the parent and the SemVer rules of each release");

            Knossos.NET.Knossos.globalSettings = new GlobalSettings { mirrorBlacklist = new[] { "files.example" } };
            var settings = new GlobalSettingsViewModel();
            typeof(GlobalSettingsViewModel).GetMethod("RefreshNebulaMirrors", instanceInternals)!
                .Invoke(settings, new object[] { true });
            var onlyCold = settings.ColdMirrors.Single();
            var lastMain = settings.MainMirrors.Single(mirror => mirror.Enabled);
            Check(onlyCold.Enabled && !onlyCold.CanToggle && !lastMain.CanToggle,
                "legacy mirror preferences migrate by host and keep an active mirror in each V2 group");
            onlyCold.Enabled = false;
            lastMain.Enabled = false;
            Check(onlyCold.Enabled && lastMain.Enabled, "Settings prevents disabling the last mirror of either type");
        }
        finally
        {
            savedCatalog.SetValue(null, originalCatalog);
            Knossos.NET.Knossos.globalSettings = originalSettings;
        }

        var getTags = catalogType.GetMethod("GetModTags", instanceInternals)!;
        var replaceTags = typeof(ModTags).GetMethod("ReplaceCatalogTags", staticInternals)!;
        var presets = typeof(ModTags).GetProperty("PresetFilters", staticInternals)!;
        var matchesTags = typeof(ModTags).GetMethod("MatchesSearch", staticInternals)!;
        var matchesFilter = typeof(ModTags).GetMethod("MatchesFilter", staticInternals)!;
        replaceTags.Invoke(null, new[] { getTags.Invoke(catalog, null) });
        try
        {
            Check(((IEnumerable<string>)presets.GetValue(null)!).SequenceEqual(Enum.GetNames<ModTags.Filters>())
                && (bool)matchesFilter.Invoke(null, new object[] { "Target", "Multiplayer" })!
                && !(bool)matchesFilter.Invoke(null, new object[] { "Target", "Campaign" })!,
                "only preset filters are offered and matched against catalog tags");
            Check((bool)matchesTags.Invoke(null, new object[] { "Target", "VOICE" })!
                && (bool)matchesTags.Invoke(null, new object[] { "OtherTC", "conversion" })!
                && (bool)matchesTags.Invoke(null, new object[] { "Target", "multi" })!,
                "text search finds custom and preset catalog tags");
        }
        finally
        {
            replaceTags.Invoke(null, new object[] { Array.Empty<(string, string?)>() });
        }

        var selectUrls = catalogType.GetMethod("SelectArchiveUrls", instanceInternals)!;
        var main = "https://files.example/storage/coldish/file.7z";
        var cold = "https://files.example/storage/cold/file.7z";
        var thirdParty = "https://other.example/storage/cold/file.7z";
        var urls = (IEnumerable<string>)selectUrls.Invoke(catalog, new object[]
        {
            new[] { main, cold, thirdParty }, new HashSet<string> { "https://files.example/storage/cold" }
        })!;
        Check(urls.SequenceEqual(new[] { main, thirdParty }),
            "archive mirror preferences use the most specific base path and leave external URLs eligible");
        Check(!((IEnumerable<string>)selectUrls.Invoke(catalog, new object[]
        {
            new[] { cold }, new HashSet<string> { "https://files.example/storage/cold" }
        })!).Any(), "an archive with only a disabled URL has no download candidates");

        File.WriteAllText(path, @"{""mods"":[]}");
        try
        {
            Read(path);
            Check(false, "a legacy-shaped catalog must be rejected");
        }
        catch (JsonException)
        {
            Check(true, "a legacy-shaped catalog is rejected");
        }
        if (downloadedCatalog != null)
        {
            var live = Read(downloadedCatalog);
            Console.WriteLine($"Dev catalog contains {Releases(live).Count} mod and engine releases and {Dlcs(live).Count} DLC releases.");
            Check(Releases(live).Any(mod => mod.type == ModType.engine) && Dlcs(live).Count > 0,
                "the live Dev Nebula export loads through the V2 client parser");
        }
    }
}
