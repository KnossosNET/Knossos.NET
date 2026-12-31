using Knossos.NET.Classes.FS2Installer;
using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Knossos.NET.Classes.LibraryTransfer;

internal static class LibraryTransferPolicy
{
    internal const string RetailId = "FS2";
    internal const string RetailContentBlocked = "FreeSpace 2 Retail must be installed separately and cannot be transferred.";
    private const string RetailRequired = "Install FreeSpace 2 Retail before importing this item.";

    private static readonly HashSet<string> retailPacks = Fs2RetailFiles.Required
        .Concat(Fs2RetailFiles.Optional.Where(path => Path.GetExtension(path) == ".vp"))
        .SelectMany(path => new[] { path, Path.ChangeExtension(path, ".vpc") })
        .ToHashSet(Fs2RetailFiles.FileNameComparer);

    internal static bool IsRetail(Mod mod) => IsRetail(mod.id, mod.parent, mod.type);

    private static bool IsRetail(string id, string? parent, ModType? type) =>
        type == ModType.tc && RequiresRetail(id) && RequiresRetail(parent);

    internal static bool RequiresRetail(string? parent) => string.Equals(parent, RetailId, StringComparison.OrdinalIgnoreCase);

    internal static bool IsRetailPack(string path) => retailPacks.Contains(Path.GetFileName(path));

    internal static bool HasInstalledRetail()
    {
        foreach (var mod in Knossos.GetInstalledModList(null).Where(mod => mod.installed && IsRetail(mod)))
        {
            try { if (Fs2RetailFiles.HasRootPack(mod.fullPath)) return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Add(Log.LogSeverity.Warning, nameof(HasInstalledRetail), ex);
            }
        }
        return false;
    }

    internal static string? GetImportBlock(TransferItem item, bool retailInstalled)
    {
        if (IsRetail(item.Id, item.Parent, item.Type) || item.Files.Any(file => IsRetailPack(file.Path)))
            return RetailContentBlocked;
        return RequiresRetail(item.Parent) && !retailInstalled ? RetailRequired : null;
    }
}
