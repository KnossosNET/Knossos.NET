using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Knossos.NET.Classes.LibraryTransfer;

internal enum TransferRelationshipKind { Dependency, EnabledDlc }
internal enum TransferFileKind { File, Directory, FileLink, DirectoryLink }

internal sealed record TransferRelationship(int Owner, int Item, TransferRelationshipKind Kind)
{
    internal static TransferRelationship[] Keep(IEnumerable<TransferRelationship> links, IReadOnlyList<int> indexes)
    {
        var mapping = indexes.Select((previous, current) => (previous, current)).ToDictionary(index => index.previous, index => index.current);
        return links.Where(link => mapping.ContainsKey(link.Owner) && mapping.ContainsKey(link.Item))
            .Select(link => new TransferRelationship(mapping[link.Owner], mapping[link.Item], link.Kind)).ToArray();
    }
}
internal sealed record TransferFile(string Path, long Size, TransferFileKind Kind, string? Target = null);
internal sealed record TransferExecutable(FsoExecType Type, FsoExecArch Architecture, FsoExecEnvironment Platform)
{
    internal bool IsCompatible => new FsoFile("", "", Type, Architecture, Platform).isValid;
}

internal sealed record TransferItem(string Id, string Version, string Title, ModType Type, string? Parent,
    bool Primary, bool Developer, bool Compressed, bool HasSettings, TransferExecutable[] Executables,
    ModDependency[]? DlcTargets, TransferFile[] Files)
{
    internal string Name => $"{Title} {Version}";
    internal bool IsCompatible => Type != ModType.engine || (Executables.Length == 0 && Developer) ||
        Executables.Any(executable => executable.IsCompatible);
    internal long InstalledSize => Files.Sum(file => file.Size);

    internal string ArchivePath(int index) => "export/" + (Type switch
    {
        ModType.engine => "builds",
        ModType.dlc => "dlcs",
        _ => Primary ? "mods" : "dependencies"
    }) + "/" + index.ToString(CultureInfo.InvariantCulture);

    internal static string SettingsPath(int index) => $"export/settings/{index.ToString(CultureInfo.InvariantCulture)}.json";

    internal bool MatchesDlcTarget(Mod target) => Type == ModType.dlc && DeveloperDlc.MatchesTarget(new Mod
    {
        parent = Parent,
        packages = [new() { name = DeveloperDlc.Core, dependencies = DlcTargets }]
    }, target);

    internal bool IsInstalled => Type switch
    {
        ModType.engine => Knossos.GetInstalledBuild(Id, Version) != null,
        ModType.dlc => Knossos.GetInstalledDlc(Id, Version) != null,
        _ => Knossos.GetInstalledMod(Id, Version) != null
    };
}

internal sealed record LibraryTransferManifest(int FormatVersion, TransferItem[] Items, TransferRelationship[] Relationships)
{
    internal const int Version = 1;
    internal const string EntryName = "manifest.json";
    internal const int MaxMetadataBytes = 32 * 1024 * 1024;
    internal const int MaxSettingsBytes = 1024 * 1024;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    internal LibraryTransferManifest Keep(IReadOnlyList<int> indexes) =>
        new(FormatVersion, indexes.Select(index => Items[index]).ToArray(), TransferRelationship.Keep(Relationships, indexes));

    internal void Validate()
    {
        if (FormatVersion != Version) throw new InvalidDataException($"Export format version {FormatVersion} is unsupported.");
        if (Items is not { Length: > 0 } || Relationships == null)
            throw new InvalidDataException("The export manifest does not contain any items.");

        foreach (var item in Items)
        {
            if (item == null || !IsSafeName(item.Id) || !IsSafeName(item.Version) || string.IsNullOrWhiteSpace(item.Title) ||
                item.Type is not (ModType.mod or ModType.tc or ModType.dlc or ModType.engine) ||
                (item.Type is ModType.mod or ModType.dlc && !IsSafeName(item.Parent)) ||
                item.Files == null || item.Executables == null || item.Executables.Any(executable => executable == null) ||
                item.DlcTargets?.Any(dependency => dependency == null) == true)
                throw new InvalidDataException("The export contains an invalid item definition.");

            var paths = new Dictionary<string, TransferFile>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in item.Files)
            {
                if (file == null || !IsSafeRelativePath(file.Path) || file.Size < 0 ||
                    file.Kind != TransferFileKind.File && file.Size != 0 || !paths.TryAdd(file.Path, file) ||
                    file.Path.Equals("mod_settings.json", StringComparison.OrdinalIgnoreCase) ||
                    file.Path.Equals("knossos_net_download.token", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"{item.Name} has an invalid file inventory.");
            }

            if (!paths.TryGetValue("mod.json", out var metadata) || metadata.Kind != TransferFileKind.File ||
                metadata.Path != "mod.json" || metadata.Size > MaxMetadataBytes)
                throw new InvalidDataException($"{item.Name} is missing valid mod.json metadata.");

            foreach (var file in item.Files)
            {
                var separator = file.Path.LastIndexOf('/');
                if (separator >= 0 && (!paths.TryGetValue(file.Path[..separator], out var parent) ||
                    parent.Kind != TransferFileKind.Directory || parent.Path != file.Path[..separator]))
                    throw new InvalidDataException($"{item.Name} has an invalid parent for {file.Path}.");
                if (file.Kind is TransferFileKind.FileLink or TransferFileKind.DirectoryLink &&
                    (!IsSafeRelativePath(file.Target) || !paths.TryGetValue(file.Target!, out var target) || target.Path != file.Target ||
                     target.Kind != (file.Kind == TransferFileKind.FileLink ? TransferFileKind.File : TransferFileKind.Directory)))
                    throw new InvalidDataException($"{item.Name} has an invalid link at {file.Path}.");
            }
            try { _ = item.InstalledSize; }
            catch (OverflowException ex) { throw new InvalidDataException($"{item.Name} has an invalid installed size.", ex); }
        }

        if (Relationships.Any(link => link == null || link.Owner < 0 || link.Owner >= Items.Length ||
            link.Item < 0 || link.Item >= Items.Length || link.Owner == link.Item ||
            link.Kind == TransferRelationshipKind.EnabledDlc &&
                (Items[link.Item].Type != ModType.dlc || Items[link.Owner].Type is not (ModType.mod or ModType.tc))))
            throw new InvalidDataException("The export contains an invalid dependency or DLC reference.");
    }

    internal static bool IsSafeRelativePath(string? path) => path != null && path.Split('/').All(IsSafeName);

    private static bool IsSafeName(string? value)
    {
        if (value == null || !KnUtils.IsSafePathComponent(value) || value.Any(character => char.IsControl(character) || "<>:\"|?*".Contains(character)))
            return false;
        var stem = value.Split('.')[0].ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") &&
            !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
              "123456789¹²³".Contains(stem[3]));
    }
}
