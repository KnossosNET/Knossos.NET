using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.ModProperties;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.Classes.Tasks;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.Templates.Fso;
using Knossos.NET.Views;
using static Knossos.NET.ViewModels.ModPropertiesViewModel;

namespace Knossos.NET.Classes.Launcher;

/// <summary>
/// Runs validated links on the UI thread. Route new actions through the existing
/// dialogs, package installers, and launch flow so their checks also apply to links.
/// </summary>
internal static class LauncherLinkHandler
{
    internal static async Task HandleAsync(LauncherLink link)
    {
        if (MainViewModel.Instance?.TrayLibraryReload is { } reload) await reload;
        await Knossos.WaitForInitialLibraryScanAsync();
        if (!LauncherActivation.LinkHandlingEnabled) return;

        switch (link.Action)
        {
            case LauncherLinkAction.Focus:
                return; // App has already brought the launcher to the foreground.
            case LauncherLinkAction.ConfigurePxo:
                if (MainViewModel.Instance is { PxoView: { } pxo } main &&
                    await pxo.SaveCredentialsFromLinkAsync(link.PxoLogin!, link.PxoPassword!))
                {
                    main.SelectedMenuItem = main.MenuItems?.FirstOrDefault(item => item.vm == pxo)
                        ?? main.SelectedMenuItem;
                }
                return;
            case LauncherLinkAction.Install:
                await InstallAsync(link.Id!, link.Version);
                return;
            case LauncherLinkAction.Play:
                await PlayAsync(link);
                return;
            default:
                await OpenPropertiesAsync(link.Id!, link.Version, link.Action switch
                {
                    LauncherLinkAction.Information => MenuPageEntry.Information,
                    LauncherLinkAction.Versions => MenuPageEntry.Versions,
                    LauncherLinkAction.Dlc => MenuPageEntry.DLC,
                    LauncherLinkAction.Options => MenuPageEntry.Options,
                    LauncherLinkAction.Files => MenuPageEntry.Files,
                    LauncherLinkAction.IngameSettings => MenuPageEntry.IngameSettings,
                    LauncherLinkAction.TouchUi => MenuPageEntry.TouchUI,
                    _ => throw new InvalidOperationException("The link action has no handler.")
                });
                return;
        }
    }

    private static async Task OpenPropertiesAsync(string id, string? version, MenuPageEntry page)
    {
        if (page == MenuPageEntry.TouchUI && !KnUtils.IsAndroid)
        {
            Notify("Touch UI is available on Android.", "Touch UI unavailable");
            return;
        }

        var installed = Latest(Knossos.GetInstalledModList(id), mod => mod.version, version);
        if (installed != null)
        {
            await ShowPropertiesAsync(installed, page);
            return;
        }

        var published = await FindPublishedModAsync(id, version);
        if (!LauncherActivation.LinkHandlingEnabled) return;
        if (published != null && page is MenuPageEntry.Information or MenuPageEntry.Versions or MenuPageEntry.DLC)
            await ShowPropertiesAsync(published, page);
        else
            await OfferInstallationAsync("Mod", id, version, published != null,
                () => ShowPropertiesAsync(published!, MenuPageEntry.Versions));
    }

    private static async Task ShowPropertiesAsync(Mod mod, MenuPageEntry page)
    {
        if (!LauncherActivation.LinkHandlingEnabled) return;
        if (page == MenuPageEntry.Versions && mod.modSource == ModSource.local && !mod.devMode)
        {
            Notify($"{mod} is installed locally. There are no Nebula packages for this copy.", "Versions & Packages unavailable");
            return;
        }

        var view = new ModPropertiesView();
        if (GetForLink(mod, view, page) is not { } model)
        {
            Notify($"Finish the current changes for {mod.title} before opening this page.", "Mod Properties is busy");
            return;
        }

        view.DataContext = model;
        await view.ShowDialog<ModPropertiesView?>(KnUtils.GetActiveWindow());
    }

    private static async Task InstallAsync(string id, string? version)
    {
        await Knossos.WaitForInitialCatalogAsync();
        if (!LauncherActivation.LinkHandlingEnabled) return;

        var catalog = await Nebula.GetAllModsWithID(id);
        var published = Latest(catalog.Where(mod => mod.type is ModType.mod or ModType.tc or ModType.engine)
            .Concat(Nebula.GetDlcReleasesWithId(id)), mod => mod.version, version);
        var installedMod = Latest(Knossos.GetInstalledModList(id), mod => mod.version, version);
        var installedBuild = Latest(Knossos.GetInstalledBuildsList(id), build => build.version, version);
        var installedDlc = Latest(Knossos.GetInstalledDlcs(id), mod => mod.version, version);

        if (published?.type == ModType.engine || (published == null && installedBuild != null))
        {
            if (installedBuild != null && (published == null || IsAtLeast(installedBuild.version, published.version)))
                Notify($"{installedBuild} is already installed.", "Engine build installed");
            else
                await OfferBuildInstallationAsync(published!);
        }
        else if (published?.type == ModType.dlc || (published == null && installedDlc != null))
        {
            if (installedDlc != null && (published == null || IsAtLeast(installedDlc.version, published.version)))
                Notify($"{installedDlc} is already installed. It is available in the DLC page of compatible mods.", "DLC installed");
            else
                await OfferDlcDownloadAsync(published!);
        }
        else if (installedMod != null && (published == null || IsAtLeast(installedMod.version, published.version)))
        {
            await ShowPropertiesAsync(installedMod, MenuPageEntry.Versions);
        }
        else if (published != null)
        {
            await ShowPropertiesAsync(published, MenuPageEntry.Versions);
        }
        else
        {
            NotifyMissing("Mod, engine build, or DLC", id, version);
        }
    }

    private static async Task OfferDlcDownloadAsync(Mod release)
    {
        var libraries = Knossos.GetLibraryPaths();
        if (libraries.Count == 0)
        {
            Notify("Choose a library in Settings before downloading DLC.", "Library required");
            return;
        }

        var text = $"Download {release}? Once installed, it will be available in the DLC page of compatible mods.";
        var (answer, library) = libraries.Count > 1
            ? await MessageBox.ShowWithLibrary(KnUtils.GetActiveWindow(), text, "Download DLC", MessageBox.MessageBoxButtons.DownloadCancel, libraries)
            : (await MessageBox.Show(KnUtils.GetActiveWindow(), text, "Download DLC", MessageBox.MessageBoxButtons.DownloadCancel), libraries[0]);
        if (answer != MessageBox.MessageBoxResult.Continue || library == null || !LauncherActivation.LinkHandlingEnabled) return;
        if (Knossos.GetInstalledDlc(release.id, release.version) != null || ModInstallOperation.IsVersionPending(release.id, release.version))
        {
            Notify($"{release} is already installed or downloading.", "DLC download");
            return;
        }

        using var operation = new ModInstallOperation(_ => { }, new[] { release });
        try
        {
            var manifest = await Nebula.GetModData(release.id, release.version, operation.Token);
            if (operation.Token.IsCancellationRequested) return;
            var install = manifest?.id == release.id && manifest.version == release.version
                ? await DlcInstallation.PrepareAsync(manifest, new ModPackageCatalog(), operation.Token)
                : null;
            if (install == null || TaskViewModel.Instance is not { } tasks)
            {
                Notify($"The download for {release} could not be prepared.", "DLC download unavailable");
                return;
            }

            if (await tasks.InstallModAsync(install, addOnly: true, operation: operation,
                allowHardlinks: !install.devMode, libraryPath: library))
                Notify($"{release} is available in the DLC page of compatible mods.", "DLC installed");
        }
        catch (OperationCanceledException) when (operation.Token.IsCancellationRequested) { }
    }

    private static async Task PlayAsync(LauncherLink link)
    {
        var id = link.Id!;
        var mod = Latest(Knossos.GetInstalledModList(id), item => item.version, link.Version);
        if (mod == null)
        {
            var published = await FindPublishedModAsync(id, link.Version);
            await OfferInstallationAsync("Mod", id, link.Version, published != null,
                () => ShowPropertiesAsync(published!, MenuPageEntry.Versions));
            return;
        }

        var engineId = link.EngineId;
        var engineVersion = link.EngineVersion;
        if (engineId == null && mod.modSettings.customBuildExec == null && mod.ResolveInstalledBuild() == null)
        {
            engineId = mod.modSettings.customBuildId;
            engineVersion = mod.modSettings.customBuildVersion;
        }

        FsoBuild? build;
        if (engineId != null)
        {
            var candidates = Knossos.GetInstalledBuildsList(engineId)
                .Where(item => engineVersion == null || item.version == engineVersion).ToList();
            build = Latest(candidates.Where(item => HasExecutable(item, link.EngineType)), item => item.version);
            if (build == null && Latest(candidates, item => item.version) is { } incomplete)
            {
                await OfferMissingExecutableAsync(incomplete, link.EngineType);
                return;
            }
            if (build == null)
            {
                var published = await FindPublishedBuildAsync(engineId, engineVersion);
                await OfferInstallationAsync("Engine build", engineId, engineVersion, published != null,
                    () => GetBuildItem(published!).OpenInstallationFromLinkAsync(link.EngineType));
                return;
            }
        }
        else
        {
            build = mod.ResolveInstalledBuild();
            if (build != null && !HasExecutable(build, link.EngineType))
            {
                await OfferMissingExecutableAsync(build, link.EngineType);
                return;
            }
            if (build == null && await OfferRequiredBuildAsync(mod, link.EngineType)) return;
        }

        if (LauncherActivation.LinkHandlingEnabled)
            await Knossos.PlayModAsync(mod, link.EngineType, specifiedBuild: engineId == null ? null : build,
                overrideFsoDependency: link.EngineId != null);
    }

    private static async Task<bool> OfferRequiredBuildAsync(Mod mod, FsoExecType type)
    {
        await Knossos.WaitForInitialCatalogAsync();
        if (!LauncherActivation.LinkHandlingEnabled) return true;
        foreach (var dependency in mod.GetModDependencyList(false, true) ?? [])
        {
            var releases = await Nebula.GetAllModsWithID(dependency.id);
            var required = dependency.MatchingNebulaMods(releases.Where(release => release.type == ModType.engine))
                .FirstOrDefault(release => new FsoBuildItemViewModel(new FsoBuild(release)).CanInstall);
            if (required == null) continue;
            await OfferInstallationAsync("Required engine build", required.id, required.version, true,
                () => GetBuildItem(required).OpenInstallationFromLinkAsync(type));
            return true;
        }
        return false;
    }

    private static async Task OfferMissingExecutableAsync(FsoBuild build, FsoExecType type)
    {
        var text = $"{build} has no usable {type} executable installed.";
        if (build.modData is { modSource: not ModSource.local } &&
            await FindPublishedBuildAsync(build.id, build.version, requireInstallable: false) is { } published &&
            GetBuildItem(published, build) is { CanModify: true } item)
        {
            if (LauncherActivation.LinkHandlingEnabled &&
                await ConfirmInstallationAsync(text + " Open the engine package picker?", "Engine executable unavailable") &&
                LauncherActivation.LinkHandlingEnabled)
                await item.OpenInstallationFromLinkAsync(type, modify: true);
        }
        else if (LauncherActivation.LinkHandlingEnabled)
            Notify(text, "Engine executable unavailable");
    }

    private static async Task OfferBuildInstallationAsync(Mod release)
    {
        var item = FsoBuildsViewModel.Instance?.FindRelease(release) ?? new FsoBuildItemViewModel(new FsoBuild(release));
        if (!item.CanInstall)
        {
            Notify($"{release} has no compatible packages for this device.", "Engine build unavailable");
            return;
        }
        if (await ConfirmInstallationAsync($"Open the engine package picker for {release}?", "Install engine build") &&
            LauncherActivation.LinkHandlingEnabled)
            await GetBuildItem(release).OpenInstallationFromLinkAsync();
    }

    private static FsoBuildItemViewModel GetBuildItem(Mod release, FsoBuild? installed = null)
    {
        var engines = FsoBuildsViewModel.Instance;
        if (installed == null) return engines?.GetOrAddCatalogItem(release) ?? new FsoBuildItemViewModel(new FsoBuild(release));
        return engines?.FindRelease(release) is { IsInstalled: true } item ? item : new FsoBuildItemViewModel(installed);
    }

    private static bool HasExecutable(FsoBuild build, FsoExecType type) => Mod.GetAvailableExecutables(build).Contains(type);

    private static async Task<Mod?> FindPublishedModAsync(string id, string? version)
    {
        await Knossos.WaitForInitialCatalogAsync();
        return Latest((await Nebula.GetAllModsWithID(id)).Where(mod => mod.type is ModType.mod or ModType.tc), mod => mod.version, version);
    }

    private static async Task<Mod?> FindPublishedBuildAsync(string id, string? version, bool requireInstallable = true)
    {
        await Knossos.WaitForInitialCatalogAsync();
        var releases = (await Nebula.GetAllModsWithID(id)).Where(mod => mod.type == ModType.engine &&
            (version == null || mod.version == version));
        if (requireInstallable)
            releases = releases.Where(mod => new FsoBuildItemViewModel(new FsoBuild(mod)).CanInstall);
        return Latest(releases, mod => mod.version);
    }

    private static T? Latest<T>(IEnumerable<T> items, Func<T, string> versionOf, string? version = null) where T : class =>
        version != null ? items.FirstOrDefault(item => versionOf(item) == version)
            : items.MaxBy(item => new SemanticVersion(versionOf(item)));

    private static bool IsAtLeast(string installed, string published) => SemanticVersion.Compare(installed, published) >= 0;

    // An accepted offer opens the normal installation flow. The original play
    // request ends here so closing the installer cannot launch anything.
    private static async Task OfferInstallationAsync(string kind, string id, string? version, bool available, Func<Task> open)
    {
        if (!LauncherActivation.LinkHandlingEnabled) return;
        if (!available)
        {
            NotifyMissing(kind, id, version);
            return;
        }
        if (await ConfirmInstallationAsync($"{kind} {Describe(id, version)} is not installed. Open its installation options?",
            $"{kind} not installed") && LauncherActivation.LinkHandlingEnabled)
            await open();
    }

    private static async Task<bool> ConfirmInstallationAsync(string text, string title) =>
        await MessageBox.Show(KnUtils.GetActiveWindow(), text, title, MessageBox.MessageBoxButtons.OpenInstallationCancel)
            == MessageBox.MessageBoxResult.Continue;

    private static string Describe(string id, string? version) => version == null ? $"“{id}”" : $"“{id}” version {version}";

    private static void NotifyMissing(string kind, string id, string? version) =>
        Notify($"{kind} {Describe(id, version)} is not installed. No matching release is available from Nebula for this action.", "Release unavailable");

    private static void Notify(string text, string title) => MessageBox.Notify(KnUtils.GetActiveWindow(), text, title);
}
