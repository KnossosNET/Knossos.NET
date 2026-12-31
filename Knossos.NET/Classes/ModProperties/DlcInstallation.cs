using System.Threading;
using System.Threading.Tasks;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;

namespace Knossos.NET.Classes.ModProperties;

internal static class DlcInstallation
{
    // Both DLC entry points install the same required Core archive. A download
    // from a link has no target mod and leaves its activation to the DLC page.
    internal static async Task<Mod?> PrepareAsync(Mod? manifest, ModPackageCatalog catalog, CancellationToken token, Mod? target = null)
    {
        if (manifest is not { type: ModType.dlc }
            || DeveloperDlc.GetCore(manifest) is not { status: "required", files: not null }
            || (target != null && !DeveloperDlc.MatchesTarget(manifest, target)))
            return null;

        var install = ModPackageCatalog.Copy(manifest);
        install.devMode = await catalog.CanDevelopAsync(manifest.id).WaitAsync(token);
        install.packages[0].isSelected = true;
        return install;
    }
}
