using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Tasks;
using LzmaNet;
using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VP.NET;

namespace Knossos.NET.Classes.LibraryTransfer;

internal enum LibraryArchiveCompression { None, Lz4, Xz }

internal static class LibraryTransferArchive
{
    internal const string TarExtension = ".kne";
    internal const string Lz4Extension = ".kne.lz4";
    internal const string XzExtension = ".kne.xz";
    internal const int MaxXzThreads = 8;
    private const string SettingsName = "mod_settings.json";

    private sealed record Payload(TransferFile File, string? Source = null, byte[]? Json = null);
    private sealed record ExportPayload(TransferItem Item, List<Payload> Files, byte[]? Settings);
    private sealed class XzProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    internal static async Task WriteAsync(Stream output, LibraryExportPlan plan, LibraryArchiveCompression compression,
        Action<LibraryTransferProgress> progress, CancellationToken token, int xzThreads = 1,
        Func<CancellationToken, Task>? beginWrite = null)
    {
        var useXz = compression == LibraryArchiveCompression.Xz;
        if (useXz && (xzThreads is < 1 or > MaxXzThreads)) throw new ArgumentOutOfRangeException(nameof(xzThreads));
        var staging = new List<string>();
        try
        {
            var payloads = new List<ExportPayload>();
            foreach (var item in plan.Items)
            {
                progress(new("Preparing " + item.Mod));
                payloads.Add(await PrepareAsync(item, useXz, staging, progress, token));
            }

            var metadata = SerializeManifest(CreateManifest(plan, payloads));
            if (beginWrite != null) await beginWrite(token);

            var totalBytes = metadata.LongLength + payloads.Sum(payload => payload.Item.InstalledSize + (payload.Settings?.LongLength ?? 0));
            long payloadBytes = 0;
            long tarBytes = 0;
            long completedPayloadBytes = 0;
            var queuedPayloads = new Queue<(long Start, long End)>();
            var activity = compression switch
            {
                LibraryArchiveCompression.None => "Writing archive manifest",
                LibraryArchiveCompression.Lz4 => "Compressing archive with LZ4",
                _ => "Compressing archive with XZ"
            };
            progress(new(activity, payloadBytes, totalBytes));

            if (compression == LibraryArchiveCompression.None)
            {
                await WriteTarAsync(TrackTar(output));
                return;
            }

            if (compression == LibraryArchiveCompression.Lz4)
            {
                await using var lz4 = LibraryLz4Stream.OpenEncoder(output, token);
                await WriteTarAsync(TrackTar(lz4));
                activity = "Finishing LZ4 compression";
                progress(new(activity, payloadBytes, totalBytes));
                return;
            }

            await using var xz = new XzCompressStream(output, new XzCompressOptions
            {
                Preset = 6,
                BlockSize = 8 * 1024 * 1024,
                DictionarySize = 8 * 1024 * 1024,
                Threads = xzThreads,
                CheckType = XzCheckType.Crc64,
                Progress = new XzProgress(ReportWritten)
            });
            try
            {
                await WriteTarAsync(TrackTar(xz));
                activity = "Finishing XZ compression";
                progress(new(activity, payloadBytes, totalBytes));
            }
            catch
            {
                xz.Abort();
                throw;
            }

            async Task WriteTarAsync(Stream stream)
            {
                await using var tar = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: true);
                using (var input = new MemoryStream(metadata, writable: false))
                    await tar.WriteEntryAsync(new UstarTarEntry(TarEntryType.RegularFile, LibraryTransferManifest.EntryName)
                    { DataStream = TrackPayload(input) }, token);

                for (var index = 0; index < payloads.Count; index++)
                {
                    var payload = payloads[index];
                    var prefix = payload.Item.ArchivePath(index);
                    if (!useXz)
                    {
                        activity = (compression == LibraryArchiveCompression.Lz4 ? "Compressing " : "Writing ") + payload.Item.Name;
                        progress(new(activity, payloadBytes, totalBytes));
                    }
                    if (payload.Settings != null)
                    {
                        using var input = new MemoryStream(payload.Settings, writable: false);
                        await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, TransferItem.SettingsPath(index))
                        { DataStream = TrackPayload(input) }, token);
                    }
                    foreach (var entry in payload.Files)
                    {
                        token.ThrowIfCancellationRequested();
                        var file = entry.File;
                        var type = file.Kind switch
                        {
                            TransferFileKind.Directory => TarEntryType.Directory,
                            TransferFileKind.File => TarEntryType.RegularFile,
                            _ => TarEntryType.SymbolicLink
                        };
                        var tarEntry = new PaxTarEntry(type, prefix + "/" + file.Path);
                        if (file.Target != null) tarEntry.LinkName = GetRelativeLink(file);
                        if (entry.Source != null && type == TarEntryType.RegularFile && !OperatingSystem.IsWindows())
                            tarEntry.Mode = File.GetUnixFileMode(entry.Source) & (UnixFileMode)0x1FF;
                        await using Stream? input = entry.Json != null ? new MemoryStream(entry.Json, writable: false) :
                            type == TarEntryType.RegularFile ? File.OpenRead(entry.Source!) : null;
                        if (input != null)
                        {
                            if (input.Length != file.Size) throw new IOException($"{file.Path} changed during export.");
                            tarEntry.DataStream = TrackPayload(input);
                        }
                        await tar.WriteEntryAsync(tarEntry, token);
                    }
                }
                token.ThrowIfCancellationRequested();
            }

            Stream TrackTar(Stream stream) => new TransferProgressStream(stream, count =>
            {
                tarBytes += count;
                if (!useXz) ReportWritten(tarBytes);
            });

            Stream TrackPayload(Stream input)
            {
                // The TAR writer has emitted the headers when it first reads the payload.
                // Record the range so the TAR and XZ counters can exclude headers and padding.
                var started = false;
                var length = input.Length;
                return new TransferProgressStream(input, _ =>
                {
                    if (started) return;
                    queuedPayloads.Enqueue((tarBytes, tarBytes + length));
                    started = true;
                });
            }

            void ReportWritten(long writtenBytes)
            {
                while (queuedPayloads.TryPeek(out var completed) && completed.End <= writtenBytes)
                {
                    completedPayloadBytes += completed.End - completed.Start;
                    queuedPayloads.Dequeue();
                }
                var processedBytes = completedPayloadBytes + (queuedPayloads.TryPeek(out var pending)
                    ? Math.Max(0, writtenBytes - pending.Start) : 0);
                if (processedBytes == payloadBytes) return;
                payloadBytes = processedBytes;
                progress(new(activity, payloadBytes, totalBytes));
            }
        }
        finally
        {
            foreach (var directory in staging) ModLibraryMove.CleanTemporaryDirectory(directory);
        }
    }

    internal static async Task<LibraryTransferManifest> DescribeAsync(LibraryExportPlan plan, CancellationToken token)
    {
        var payloads = new List<ExportPayload>();
        foreach (var item in plan.Items)
            payloads.Add(await PrepareAsync(item, decompress: false, [], _ => { }, token));
        return CreateManifest(plan, payloads);
    }

    private static LibraryTransferManifest CreateManifest(LibraryExportPlan plan, IEnumerable<ExportPayload> payloads) =>
        new(LibraryTransferManifest.Version, payloads.Select(payload => payload.Item).ToArray(), plan.Relationships.ToArray());

    internal static byte[] SerializeManifest(LibraryTransferManifest manifest)
    {
        manifest.Validate();
        var metadata = JsonSerializer.SerializeToUtf8Bytes(manifest, LibraryTransferManifest.Json);
        if (metadata.Length > LibraryTransferManifest.MaxMetadataBytes) throw new IOException("The export manifest is too large.");
        return metadata;
    }

    private static async Task<ExportPayload> PrepareAsync(LibraryExportItem item, bool decompress, List<string> staging,
        Action<LibraryTransferProgress> progress, CancellationToken token)
    {
        var mod = item.Mod;
        if (LibraryTransferPolicy.IsRetail(mod)) throw new InvalidDataException(LibraryTransferPolicy.RetailContentBlocked);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod.fullPath));
        if (string.IsNullOrEmpty(mod.fullPath) || !Directory.Exists(root)) throw new DirectoryNotFoundException(mod.fullPath);
        var physicalRoot = Knossos.ResolveLibraryPath(root);
        var files = new List<Payload>();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.TryPop(out var folder))
        {
            foreach (var child in folder.EnumerateFileSystemInfos().OrderBy(entry => entry.Name, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(root, child.FullName).Replace(Path.DirectorySeparatorChar, '/');
                if (LibraryTransferPolicy.IsRetailPack(relative)) throw new InvalidDataException(LibraryTransferPolicy.RetailContentBlocked);
                if (relative.Equals(SettingsName, StringComparison.OrdinalIgnoreCase) ||
                    relative.Equals("knossos_net_download.token", StringComparison.OrdinalIgnoreCase)) continue;
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    var target = child.ResolveLinkTarget(returnFinalTarget: true);
                    if (target == null || !target.Exists)
                        throw new IOException($"{mod}: {relative} has no link target.");
                    var targetPath = Path.GetRelativePath(physicalRoot, Knossos.ResolveLibraryPath(target.FullName));
                    if (targetPath == "." || !KnUtils.IsSubPath(physicalRoot, targetPath))
                        throw new IOException($"{mod}: {relative} points outside the exported folder or has no target.");
                    files.Add(new(new(relative, 0, child is DirectoryInfo ? TransferFileKind.DirectoryLink : TransferFileKind.FileLink,
                        targetPath.Replace(Path.DirectorySeparatorChar, '/'))));
                }
                else if (child is DirectoryInfo directory)
                {
                    files.Add(new(new(relative, 0, TransferFileKind.Directory)));
                    pending.Push(directory);
                }
                else if (child is FileInfo file)
                {
                    files.Add(new(new(relative, file.Length, TransferFileKind.File), file.FullName));
                }
            }
        }

        // The saved manifest retains the file lists used for verification and repair.
        var manifestFile = files.FirstOrDefault(file => file.File.Path == "mod.json");
        var metadata = mod;
        byte[] modJson;
        if (manifestFile != null)
        {
            if (manifestFile.Source == null || manifestFile.File.Size > LibraryTransferManifest.MaxMetadataBytes)
                throw new InvalidDataException($"{mod}: mod.json is unavailable or too large.");
            await using var input = File.OpenRead(manifestFile.Source);
            if (input.Length != manifestFile.File.Size) throw new IOException($"{mod}: mod.json changed during export.");
            modJson = new byte[(int)input.Length];
            await input.ReadExactlyAsync(modJson, token);
            metadata = JsonSerializer.Deserialize<Mod>(modJson)
                ?? throw new InvalidDataException($"{mod}: mod.json is empty.");
            if (metadata.id != mod.id || metadata.version != mod.version || metadata.type != mod.type || metadata.devMode != mod.devMode)
                throw new InvalidDataException($"{mod}: mod.json no longer matches the installed version.");
            files.Remove(manifestFile);
        }
        else modJson = JsonSerializer.SerializeToUtf8Bytes(metadata);
        if (LibraryTransferPolicy.IsRetail(metadata)) throw new InvalidDataException(LibraryTransferPolicy.RetailContentBlocked);
        files.Insert(0, new(new("mod.json", modJson.Length, TransferFileKind.File), Json: modJson));
        var compressedFiles = mod.type == ModType.engine ? [] : files.Where(file => IsCompressedFile(file.File)).ToArray();
        if (decompress && compressedFiles.Length > 0)
        {
            var activity = "Staging and unpacking " + mod;
            long stagedBytes = 0;
            progress(new(activity));
            var stage = CreateStagingDirectory(Knossos.GetLibraryForPath(root), staging);
            var uncompressed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var names = files.ToDictionary(entry => entry.File.Path, StringComparer.OrdinalIgnoreCase);
            var redundant = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < files.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var file = files[index];
                if (file.Source == null) continue;
                var staged = Path.Combine(stage, file.File.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
                if ((OperatingSystem.IsWindows() && new FileInfo(file.Source).IsReadOnly) ||
                    !HardLink.CreateFileLink(file.Source, staged, logFailure: false))
                    await CopyAsync(file.Source, staged, ReportStaged, token);
                if (!IsCompressedFile(file.File))
                {
                    files[index] = file with { Source = staged };
                    continue;
                }

                var isVp = file.File.Path.EndsWith(".vpc", StringComparison.OrdinalIgnoreCase);
                var decodedPath = isVp ? file.File.Path[..^1] : file.File.Path[..^5];
                uncompressed.Add(file.File.Path, decodedPath);
                if (names.TryGetValue(decodedPath, out var original) && original.File.Kind == TransferFileKind.File)
                {
                    // A repair can leave an obsolete compressed copy next to the preferred loose file.
                    redundant.Add(file.File.Path);
                    continue;
                }
                var decoded = Path.Combine(stage, Guid.NewGuid().ToString("N"));
                await using (var output = File.Create(decoded))
                {
                    var tracked = new TransferProgressStream(output, ReportStaged);
                    if (isVp) await VPContainer.WriteUncompressedAsync(staged, tracked, token);
                    else
                    {
                        await using var input = File.OpenRead(staged);
                        VPCompression.DecompressStream(input, tracked, CompressionHeader.LZ41, cancellationToken: token);
                    }
                }
                files[index] = new(new(decodedPath, new FileInfo(decoded).Length, TransferFileKind.File), decoded);
            }
            files.RemoveAll(file => redundant.Contains(file.File.Path));
            for (var index = 0; index < files.Count; index++)
            {
                var file = files[index];
                if (file.File.Target != null && uncompressed.TryGetValue(file.File.Target, out var target))
                {
                    var path = file.File.Path;
                    if (path.EndsWith(".vpc", StringComparison.OrdinalIgnoreCase)) path = path[..^1];
                    else if (path.EndsWith(".lz41", StringComparison.OrdinalIgnoreCase)) path = path[..^5];
                    files[index] = file with { File = file.File with { Path = path, Target = target } };
                }
            }

            void ReportStaged(int count)
            {
                stagedBytes += count;
                progress(new(activity, stagedBytes));
            }
        }

        byte[]? settings = null;
        if (item.IncludeSettings)
        {
            var portable = JsonSerializer.Deserialize<ModSettings>(JsonSerializer.SerializeToUtf8Bytes(mod.modSettings))!;
            portable.EnabledDlcs = null;
            portable.isCompressed = false;
            if (portable.customBuildExec != null)
            {
                portable.customBuildExec = null;
                portable.customBuildId = null;
                portable.customBuildVersion = null;
            }
            var json = JsonSerializer.SerializeToNode(portable)!.AsObject();
            json.Remove("is_compressed");
            settings = JsonSerializer.SerializeToUtf8Bytes(json);
            if (settings.Length > LibraryTransferManifest.MaxSettingsBytes)
                throw new IOException($"{mod}: the mod settings are too large.");
        }

        TransferExecutable[] executables = [];
        if (mod.type == ModType.engine)
        {
            var archivedPaths = files.Select(file => file.File.Path).ToHashSet(StringComparer.Ordinal);
            executables = metadata.packages.SelectMany(package => (package.executables ?? [])
                .Where(exec => exec.file != null && archivedPaths.Contains(EnginePath(metadata, package, exec.file)))
                .Select(exec => new TransferExecutable(FsoBuild.GetExecType(exec.label), FsoBuild.GetExecArch(exec.properties),
                    FsoBuild.GetExecEnvironment(package.environment)))).Distinct().ToArray();
        }
        var record = new TransferItem(mod.id, mod.version, metadata.title, mod.type!.Value, metadata.parent, item.Primary, mod.devMode,
            !decompress && (compressedFiles.Length > 0 || mod.modSettings.isCompressed), settings != null, executables,
            mod.type == ModType.dlc ? DeveloperDlc.GetCore(metadata)?.dependencies : null,
            files.Select(file => file.File).ToArray());
        return new(record, files, settings);
    }

    internal static string EnginePath(Mod mod, ModPackage package, string filename)
    {
        var relative = filename.Replace('\\', '/');
        if (relative.StartsWith("./", StringComparison.Ordinal)) relative = relative[2..];
        return mod.devMode ? package.folder?.Replace('\\', '/') + "/" + relative : relative;
    }

    private static bool IsCompressedFile(TransferFile file) => file.Kind == TransferFileKind.File &&
        (file.Path.EndsWith(".vpc", StringComparison.OrdinalIgnoreCase) || file.Path.EndsWith(".lz41", StringComparison.OrdinalIgnoreCase));

    private static string CreateStagingDirectory(string? library, List<string> staging)
    {
        var name = ModLibraryMove.TemporaryDirectoryPrefix + Guid.NewGuid().ToString("N");
        var directory = Path.Combine(library ?? KnUtils.GetKnossosDataFolderPath(), name);
        try { Directory.CreateDirectory(directory); }
        catch (Exception ex) when (library != null && ex is UnauthorizedAccessException or IOException)
        {
            directory = Path.Combine(KnUtils.GetKnossosDataFolderPath(), name);
            Directory.CreateDirectory(directory);
        }
        staging.Add(directory);
        return directory;
    }

    private static async Task CopyAsync(string source, string destination, Action<int> copied, CancellationToken token)
    {
        await using var input = File.OpenRead(source);
        await using var output = new FileStream(destination, FileMode.CreateNew);
        await input.CopyToAsync(new TransferProgressStream(output, copied), token);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(destination, File.GetUnixFileMode(source));
    }

    internal static string GetRelativeLink(TransferFile file)
    {
        var root = Path.GetTempPath();
        var parent = Path.GetDirectoryName(Path.Combine(root, file.Path))!;
        return Path.GetRelativePath(parent, Path.Combine(root, file.Target!)).Replace(Path.DirectorySeparatorChar, '/');
    }

    internal static bool IsRegular(TarEntry entry) => entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile;

    internal static async Task<byte[]> ReadJsonEntryAsync(TarEntry entry, int limit, CancellationToken token)
    {
        if (!IsRegular(entry) || entry.Length <= 0 || entry.Length > limit || entry.DataStream == null)
            throw new InvalidDataException($"Invalid JSON entry: {entry.Name}.");
        var bytes = new byte[(int)entry.Length];
        await entry.DataStream.ReadExactlyAsync(bytes, token);
        return bytes;
    }

    internal static async Task<(LibraryTransferManifest Manifest, byte[] Bytes)> ReadManifestAsync(TarReader tar, CancellationToken token)
    {
        var entry = await tar.GetNextEntryAsync(cancellationToken: token);
        if (entry?.Name != LibraryTransferManifest.EntryName)
            throw new InvalidDataException("The export does not start with manifest.json.");
        var bytes = await ReadJsonEntryAsync(entry, LibraryTransferManifest.MaxMetadataBytes, token);
        var manifest = JsonSerializer.Deserialize<LibraryTransferManifest>(bytes, LibraryTransferManifest.Json)
            ?? throw new InvalidDataException("The export manifest is empty.");
        manifest.Validate();
        return (manifest, bytes);
    }

    internal static string GetExtension(LibraryArchiveCompression compression) => compression switch
    {
        LibraryArchiveCompression.None => TarExtension,
        LibraryArchiveCompression.Lz4 => Lz4Extension,
        LibraryArchiveCompression.Xz => XzExtension,
        _ => throw new ArgumentOutOfRangeException(nameof(compression))
    };

    internal static LibraryArchiveCompression? CompressionFromName(string name)
    {
        if (name.EndsWith(Lz4Extension, StringComparison.OrdinalIgnoreCase)) return LibraryArchiveCompression.Lz4;
        if (name.EndsWith(XzExtension, StringComparison.OrdinalIgnoreCase)) return LibraryArchiveCompression.Xz;
        return name.EndsWith(TarExtension, StringComparison.OrdinalIgnoreCase) ? LibraryArchiveCompression.None : null;
    }

    internal static Stream? OpenDecoder(Stream input, LibraryArchiveCompression compression, CancellationToken token) => compression switch
    {
        LibraryArchiveCompression.None => null,
        LibraryArchiveCompression.Lz4 => LibraryLz4Stream.OpenDecoder(input, token),
        LibraryArchiveCompression.Xz => new XzDecompressStream(input, leaveOpen: true),
        _ => throw new ArgumentOutOfRangeException(nameof(compression))
    };
}
