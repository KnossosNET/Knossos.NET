using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Tasks;
using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.LibraryTransfer;

internal sealed record LibraryImportSource(string Name, Func<CancellationToken, Task<LibraryImportInput>> Open,
    LibraryTransferManifest Manifest, byte[] Metadata, LibraryArchiveCompression? ExpectedCompression = null)
{
    internal static async Task<LibraryImportSource> ReadAsync(string name, Func<Task<Stream>> open, CancellationToken token)
    {
        var compression = LibraryTransferArchive.CompressionFromName(name)
            ?? throw new InvalidDataException("Choose a .kne, .kne.lz4, or .kne.xz export.");
        return await ReadAsync(async _ => new LibraryImportInput(name, await open(), compression), token);
    }

    internal static Task<LibraryImportSource> ReadRemoteAsync(Uri url, CancellationToken token) =>
        ReadAsync(cancellation => LibraryRemoteArchive.OpenAsync(url, cancellation), token);

    private static async Task<LibraryImportSource> ReadAsync(Func<CancellationToken, Task<LibraryImportInput>> open, CancellationToken token)
    {
        await using var input = await open(token);
        await using var decoder = LibraryTransferArchive.OpenDecoder(input.Stream, input.Compression, token);
        await using var tar = new TarReader(decoder ?? input.Stream, leaveOpen: true);
        var (manifest, bytes) = await LibraryTransferArchive.ReadManifestAsync(tar, token);
        return new(input.Name, open, manifest, bytes, input.Compression);
    }
}

internal sealed record LibraryImportSelection(int Index, string Library, bool Settings);

internal static class LibraryArchiveImport
{
    private const int WindowsPrivilegeNotHeldHResult = unchecked((int)0x80070522);

    private sealed class Cursor(TarReader tar, Stream? decoder, LibraryTransferManifest manifest, CancellationToken token)
    {
        internal TarEntry? Entry { get; private set; }
        internal string? RelativePath { get; private set; }
        internal int Index { get; private set; } = int.MaxValue;

        internal async Task AdvanceAsync()
        {
            while ((Entry = await tar.GetNextEntryAsync(cancellationToken: token)) != null)
            {
                var name = Entry.Name.TrimEnd('/');
                var parts = name.Split('/', 4);
                if (parts.Length < 3 || parts[0] != "export") continue;
                var settings = parts is [_, "settings", _] && parts[2].EndsWith(".json", StringComparison.Ordinal);
                var number = settings ? parts[2][..^5] : parts[2];
                if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index >= manifest.Items.Length)
                    continue;
                if (settings ? name != TransferItem.SettingsPath(index) :
                    parts.Length < 4 || !name.StartsWith(manifest.Items[index].ArchivePath(index) + "/", StringComparison.Ordinal))
                    continue;
                Index = index;
                RelativePath = settings ? null : parts[3];
                return;
            }
            // The TAR reader can stop before the compression stream's checksum.
            if (decoder != null) await decoder.CopyToAsync(Stream.Null, token);
            Index = int.MaxValue;
        }
    }

    internal static async Task ImportAsync(LibraryImportSource source, IReadOnlyList<LibraryImportSelection> selections,
        Mod? target, Func<TransferItem, Mod, Task> register, Func<TransferItem, Mod, Task> afterInstall,
        Action<LibraryTransferProgress> progress, Action<TransferItem, Exception> failed, CancellationToken token)
    {
        var items = source.Manifest.Items;
        var retailInstalled = selections.Any(selection => LibraryTransferPolicy.RequiresRetail(items[selection.Index].Parent)) &&
            LibraryTransferPolicy.HasInstalledRetail();
        var installed = new Dictionary<int, Mod>();
        var processed = new HashSet<int>();
        try
        {
            string? reading = "Reading " + source.Name;
            long readBytes = 0;
            progress(new(reading));
            await using var input = await source.Open(token);
            if (source.ExpectedCompression is { } expectedCompression && expectedCompression != input.Compression)
                throw new InvalidDataException("The archive format changed after it was opened.");
            await using var decoder = LibraryTransferArchive.OpenDecoder(input.Stream, input.Compression, token);
            var archive = new TransferProgressStream(decoder ?? input.Stream, count =>
            {
                if (reading != null) progress(new(reading, readBytes += count));
            });
            await using var tar = new TarReader(archive, leaveOpen: true);
            var header = await tar.GetNextEntryAsync(cancellationToken: token);
            if (header?.Name != LibraryTransferManifest.EntryName ||
                !(await LibraryTransferArchive.ReadJsonEntryAsync(header, LibraryTransferManifest.MaxMetadataBytes, token)).AsSpan().SequenceEqual(source.Metadata))
                throw new InvalidDataException("The archive manifest changed after it was opened.");

            var cursor = new Cursor(tar, decoder, source.Manifest, token);
            await cursor.AdvanceAsync();
            foreach (var (selection, position) in selections.OrderBy(entry => entry.Index).Select((entry, index) => (entry, index + 1)))
            {
                token.ThrowIfCancellationRequested();
                var item = items[selection.Index];
                var itemLabel = $"{item.Name} ({position}/{selections.Count})";
                if (cursor.Index < selection.Index)
                {
                    reading = "Skipping unselected content before " + itemLabel;
                    readBytes = 0;
                    progress(new(reading));
                    while (cursor.Index < selection.Index) await cursor.AdvanceAsync();
                }
                reading = null;
                var activity = "Extracting " + itemLabel;
                var totalBytes = item.InstalledSize;
                long extractedBytes = 0;
                progress(new(activity, extractedBytes, totalBytes));
                string? staging = null;
                string? destination = null;
                Exception? problem = null;
                try
                {
                    destination = GetDestination(item, selection.Library, target, retailInstalled);
                    staging = Path.Combine(Path.GetDirectoryName(destination)!, ModLibraryMove.TemporaryDirectoryPrefix + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(staging);
                    var pending = item.Files.ToDictionary(file => file.Path, StringComparer.Ordinal);
                    ModSettings? settings = null;
                    while (cursor.Index == selection.Index)
                    {
                        token.ThrowIfCancellationRequested();
                        if (problem == null)
                        {
                            try
                            {
                                if (cursor.RelativePath == null && selection.Settings && item.HasSettings)
                                {
                                    if (settings != null) throw new InvalidDataException("Duplicate settings entry.");
                                    settings = await ReadSettingsAsync(cursor.Entry!, token);
                                }
                                else if (cursor.RelativePath is { } path && pending.Remove(path, out var file))
                                {
                                    await ExtractAsync(cursor.Entry!, file, staging,
                                        count => progress(new(activity, extractedBytes += count, totalBytes)), token);
                                }
                            }
                            catch (Exception ex) when (!token.IsCancellationRequested) { problem = ex; }
                        }
                        await cursor.AdvanceAsync();
                    }
                    if (problem != null) throw problem;
                    if (pending.Count > 0) throw new InvalidDataException($"Missing archive entry: {pending.Keys.First()}.");
                    if (selection.Settings && item.HasSettings && settings == null)
                        throw new InvalidDataException("The settings entry is missing.");

                    progress(new("Installing " + itemLabel));
                    var mod = await ValidateAndPrepareAsync(item, staging, destination, settings, target, token);
                    token.ThrowIfCancellationRequested();
                    Directory.Move(staging, destination);
                    try
                    {
                        mod.modSettings.Load(mod.fullPath);
                        await register(item, mod);
                    }
                    catch
                    {
                        ModLibraryMove.CleanTemporaryDirectory(destination);
                        throw;
                    }
                    installed.Add(selection.Index, mod);
                    await afterInstall(item, mod);
                }
                catch (Exception ex) when (!token.IsCancellationRequested) { failed(item, ex); }
                finally
                {
                    if (staging != null) ModLibraryMove.CleanTemporaryDirectory(staging);
                }
                processed.Add(selection.Index);
            }

        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            var remaining = selections.Where(selection => !processed.Contains(selection.Index)).ToArray();
            if (remaining.Length == 0) throw;
            foreach (var selection in remaining) failed(items[selection.Index], ex);
        }
        finally
        {
            foreach (var link in source.Manifest.Relationships.Where(link => link.Kind == TransferRelationshipKind.EnabledDlc))
            {
                if (!installed.TryGetValue(link.Owner, out var owner)) continue;
                var entry = items[link.Item];
                var dlc = installed.GetValueOrDefault(link.Item) ?? Knossos.GetInstalledDlc(entry.Id, entry.Version);
                if (dlc != null && DeveloperDlc.IsInstalledFor(dlc, owner) && !owner.modSettings.TrySetEnabledDlc(dlc.id, dlc.version))
                    failed(items[link.Owner], new IOException($"Could not enable {entry.Name}."));
            }
        }
    }

    private static string GetDestination(TransferItem item, string library, Mod? target, bool retailInstalled)
    {
        if (LibraryTransferPolicy.GetImportBlock(item, retailInstalled) is { } blocked) throw new InvalidDataException(blocked);
        if (!item.IsCompatible) throw new InvalidDataException("This engine build is incompatible with the current platform.");
        if (target != null && !item.MatchesDlcTarget(target))
            throw new InvalidDataException("This DLC is incompatible with the selected mod version.");
        if (item.IsInstalled) throw new IOException("This version is already installed.");
        if (!Knossos.GetLibraryPaths().Contains(library, Knossos.LibraryPathComparer) || !Directory.Exists(library))
            throw new IOException($"The selected library is unavailable: {library}.");
        var parent = Path.Combine(library, item.Type switch
        {
            ModType.engine => "bin",
            ModType.dlc => DeveloperDlc.DirectoryName,
            ModType.tc => item.Id,
            _ => item.Parent!
        });
        InstalledModFile.CreateUnlinkedDirectory(library, parent);
        var destination = Path.Combine(parent, item.Id + "-" + item.Version);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException($"The destination already exists: {destination}.");
        return destination;
    }

    private static async Task<ModSettings> ReadSettingsAsync(TarEntry entry, CancellationToken token)
    {
        var settings = JsonSerializer.Deserialize<ModSettings>(await LibraryTransferArchive.ReadJsonEntryAsync(entry,
            LibraryTransferManifest.MaxSettingsBytes, token)) ?? throw new InvalidDataException("Empty mod settings.");
        settings.EnabledDlcs = null;
        if (settings.customBuildExec != null)
        {
            settings.customBuildExec = null;
            settings.customBuildId = null;
            settings.customBuildVersion = null;
        }
        return settings;
    }

    private static async Task ExtractAsync(TarEntry entry, TransferFile file, string staging, Action<int> copied, CancellationToken token)
    {
        var destination = Path.Combine(staging, file.Path);
        switch (file.Kind)
        {
            case TransferFileKind.Directory when entry.EntryType == TarEntryType.Directory:
                Directory.CreateDirectory(destination);
                break;
            case TransferFileKind.File when LibraryTransferArchive.IsRegular(entry) && file.Size == entry.Length:
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write))
                {
                    if (entry.DataStream != null)
                        await entry.DataStream.CopyToAsync(new TransferProgressStream(output, copied), token);
                    if (output.Length != file.Size) throw new EndOfStreamException($"Incomplete file: {file.Path}.");
                }
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(destination, entry.Mode & (UnixFileMode)0x1FF | UnixFileMode.UserRead | UnixFileMode.UserWrite);
                break;
            case TransferFileKind.FileLink or TransferFileKind.DirectoryLink when entry.EntryType == TarEntryType.SymbolicLink &&
                entry.LinkName == LibraryTransferArchive.GetRelativeLink(file):
                // Create links after all files and directories have been written.
                break;
            default:
                throw new InvalidDataException($"The archive entry does not match the manifest: {file.Path}.");
        }
    }

    private static async Task<Mod> ValidateAndPrepareAsync(TransferItem item, string staging, string destination,
        ModSettings? settings, Mod? target, CancellationToken token)
    {
        Mod? mod;
        await using (var input = File.OpenRead(Path.Combine(staging, "mod.json")))
            mod = await JsonSerializer.DeserializeAsync<Mod>(input, cancellationToken: token);
        if (mod == null || mod.id != item.Id || mod.version != item.Version || mod.type != item.Type || mod.parent != item.Parent ||
            mod.devMode != item.Developer || mod.packages == null || mod.packages.Any(package => package == null))
            throw new InvalidDataException("mod.json does not match the export manifest.");
        if (mod.type == ModType.dlc && (DeveloperDlc.GetCore(mod) == null ||
            target != null && !DeveloperDlc.MatchesTarget(mod, target) ||
            mod.devMode && !Directory.Exists(DeveloperDlc.GetContentPath(new Mod { fullPath = staging, devMode = true }))))
            throw new InvalidDataException("The DLC package or target is invalid.");

        foreach (var file in item.Files.Where(file => file.Target != null))
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(staging, file.Path);
            var relative = LibraryTransferArchive.GetRelativeLink(file).Replace('/', Path.DirectorySeparatorChar);
            try
            {
                if (file.Kind == TransferFileKind.DirectoryLink) Directory.CreateSymbolicLink(path, relative);
                else File.CreateSymbolicLink(path, relative);
            }
            catch (IOException ex) when (OperatingSystem.IsWindows() && ex.HResult == WindowsPrivilegeNotHeldHResult)
            {
                throw new IOException(
                    $"Windows requires permission to create the symbolic link '{file.Path}'. Enable Developer Mode in Windows Settings and retry the import.",
                    ex);
            }
        }

        var updateManifest = !mod.installed || item.Type == ModType.engine;
        mod.installed = true;
        mod.fullPath = staging + Path.DirectorySeparatorChar;
        if (item.Type == ModType.engine)
        {
            foreach (var package in mod.packages)
            foreach (var executable in package.executables ?? [])
            {
                if (executable?.file is not { } filename)
                    throw new InvalidDataException("An executable path in mod.json is missing.");
                var relative = LibraryTransferArchive.EnginePath(mod, package, filename);
                if (!LibraryTransferManifest.IsSafeRelativePath(relative))
                    throw new InvalidDataException("An executable path in mod.json is invalid.");
                executable.file = filename.Replace('\\', '/');
                if (executable.file.StartsWith("./", StringComparison.Ordinal)) executable.file = executable.file[2..];
                executable.file = executable.file.Replace('/', Path.DirectorySeparatorChar);
                if (mod.devMode) package.folder = package.folder!.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
                var path = Path.Combine(staging, relative);
                if (!OperatingSystem.IsWindows() && File.Exists(path))
                    File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
            }
            if (!new FsoBuild(mod).IsValidBuild() && !(mod.devMode && item.Executables.Length == 0))
                throw new InvalidDataException("The build has no compatible executable in the archive.");
        }
        if (updateManifest && !mod.TrySaveJson()) throw new IOException("Could not save the installed mod metadata.");

        mod.fullPath = destination + Path.DirectorySeparatorChar;
        mod.folderName = Path.GetFileName(destination);
        mod.modSettings = settings ?? new ModSettings();
        mod.modSettings.isCompressed = item.Compressed;
        if (settings != null || item.Compressed)
        {
            mod.modSettings.SetInitialFilePath(staging);
            if (!mod.modSettings.TrySave()) throw new IOException("Could not save the imported mod settings.");
        }
        else mod.modSettings.SetInitialFilePath(mod.fullPath);
        return mod;
    }
}
