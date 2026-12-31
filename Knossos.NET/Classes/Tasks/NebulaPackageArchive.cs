using LzmaNet;
using Knossos.NET.Classes.Helpers;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.Tasks
{
    internal static class NebulaPackageArchive
    {
        internal const string Extension = ".tar.xz";
        private const int BlockSize = 128 * 1024 * 1024;
        internal enum Stage { WritingTar, CompressingXz, Verifying }

        internal readonly record struct Progress(Stage Stage, int Percent);

        internal sealed record Entry(string SourcePath, string Name);
        internal sealed record FileHash(string Name, string Sha256);
        internal sealed record Result(long Size, long ExtractedSize, string Sha256, IReadOnlyList<FileHash> Files);

        internal static IEnumerable<Entry> EnumerateFolder(string root)
        {
            return EnumerateFolder(root, root);
        }

        private static IEnumerable<Entry> EnumerateFolder(string root, string folder)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(folder).OrderBy(path => path, StringComparer.Ordinal))
            {
                yield return new Entry(path, Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'));
                var attributes = File.GetAttributes(path);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory)
                    foreach (var entry in EnumerateFolder(root, path))
                        yield return entry;
            }
        }

        internal static async Task<Result> CreateAsync(string destination, IReadOnlyList<Entry> entries, int threads,
            Action<Progress>? progress, CancellationToken token)
        {
            var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".part";
            var tarPath = temporary + ".tar";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
                long tarLength;
                try
                {
                    await WriteTarAsync(tarPath, entries, progress, token).ConfigureAwait(false);
                    tarLength = new FileInfo(tarPath).Length;
                    await CompressTarAsync(tarPath, temporary, threads, progress, token).ConfigureAwait(false);
                }
                finally
                {
                    DeleteTemporary(tarPath);
                }

                token.ThrowIfCancellationRequested();
                progress?.Invoke(new(Stage.Verifying, 0));
                // Reclaim large encoder allocations before the verifier allocates its decode buffers.
                if (tarLength > BlockSize && GC.GetTotalMemory(false) >= 2L * BlockSize * threads)
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                var result = await VerifyAsync(temporary, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                File.Move(temporary, destination, overwrite: true);
                return result;
            }
            finally
            {
                DeleteTemporary(temporary);
            }
        }

        private static async Task WriteTarAsync(string path, IReadOnlyList<Entry> entries, Action<Progress>? progress,
            CancellationToken token)
        {
            progress?.Invoke(new(Stage.WritingTar, 0));
            long total = entries.Sum(entry =>
            {
                var file = new FileInfo(entry.SourcePath);
                return file.Exists && file.LinkTarget == null ? file.Length : 0L;
            });
            long completed = 0;
            var lastPercent = 0;
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, useAsync: true);
            await using var tar = new TarWriter(output, TarEntryFormat.Ustar, leaveOpen: true);
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(entry.SourcePath);
                var isDirectory = (attributes & FileAttributes.Directory) != 0;
                FileSystemInfo file = isDirectory ? new DirectoryInfo(entry.SourcePath) : new FileInfo(entry.SourcePath);
                var link = file.LinkTarget;
                var type = link != null ? TarEntryType.SymbolicLink
                    : isDirectory ? TarEntryType.Directory : TarEntryType.RegularFile;
                var length = type == TarEntryType.RegularFile ? ((FileInfo)file).Length : 0;
                await using var input = type == TarEntryType.RegularFile
                    ? new ProgressStream(new FileStream(entry.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                        81920, useAsync: true), filePercent =>
                    {
                        var percent = total > 0 ? (int)Math.Min(99, (100.0 * completed + length * (double)filePercent) / total) : 0;
                        if (percent <= lastPercent) return;
                        lastPercent = percent;
                        progress?.Invoke(new(Stage.WritingTar, percent));
                    })
                    : null;
                var tarEntry = CreateTarEntry(type, entry.Name, link, length);
                if (link != null)
                    tarEntry.LinkName = link.Replace(Path.DirectorySeparatorChar, '/');
                else if (!OperatingSystem.IsWindows())
                    tarEntry.Mode = File.GetUnixFileMode(entry.SourcePath);

                if (input != null) tarEntry.DataStream = input;
                await tar.WriteEntryAsync(tarEntry, token).ConfigureAwait(false);
                completed += length;
            }
        }

        private static async Task CompressTarAsync(string source, string destination, int threads,
            Action<Progress>? progress, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            progress?.Invoke(new(Stage.CompressingXz, 0));
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read,
                FileShare.Read, 81920, useAsync: true);
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, useAsync: true);
            await using var xz = new XzCompressStream(output, new XzCompressOptions
            {
                Preset = 7,
                BlockSize = BlockSize,
                DictionarySize = 16 * 1024 * 1024,
                Threads = threads,
                CheckType = XzCheckType.Crc64,
                Progress = progress == null ? null : new XzProgress(input.Length, progress)
            });
            try
            {
                await input.CopyToAsync(xz, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
            catch
            {
                xz.Abort();
                throw;
            }
        }

        private sealed class XzProgress(long tarLength, Action<Progress> report) : IProgress<long>
        {
            // Lzma.Net reports the cumulative input size of finished blocks, including blocks written on disposal.
            public void Report(long bytesCompressed) =>
                report(new(Stage.CompressingXz, bytesCompressed >= tarLength ? 100 : (int)(100.0 * bytesCompressed / tarLength)));
        }

        private static void DeleteTemporary(string path)
        {
            try { File.Delete(path); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Add(Log.LogSeverity.Warning, nameof(NebulaPackageArchive), exception);
            }
        }

        private static TarEntry CreateTarEntry(TarEntryType type, string name, string? link, long length)
        {
            // Some SharpCompress versions read GNU timestamps as a USTAR path prefix.
            // Use POSIX headers and extend them with PAX when the fields do not fit.
            var needsExtendedHeader = Encoding.UTF8.GetByteCount(name) > 100 ||
                (link != null && Encoding.UTF8.GetByteCount(link) > 100) || length >= 1L << 33;
            TarEntry entry = needsExtendedHeader
                ? new PaxTarEntry(type, name, new Dictionary<string, string> { ["atime"] = "0", ["ctime"] = "0" })
                : new UstarTarEntry(type, name);
            entry.ModificationTime = DateTimeOffset.UnixEpoch;
            return entry;
        }

        private static async Task<Result> VerifyAsync(string path, CancellationToken token)
        {
            var files = new List<FileHash>();
            long extractedSize = 0;
            try
            {
                await using var input = File.OpenRead(path);
                // Keep large decode buffers local to verification instead of retaining them in the shared pool.
                var options = new XzDecompressOptions
                {
                    BufferPool = ArrayPool<byte>.Create(maxArrayLength: BlockSize, maxArraysPerBucket: 2)
                };
                await using var xz = new XzDecompressStream(input, options);
                await using var tar = new TarReader(xz, leaveOpen: true);
                while (await tar.GetNextEntryAsync(cancellationToken: token).ConfigureAwait(false) is { } entry)
                {
                    if (entry.DataStream == null) continue;
                    var checksum = await SHA256.HashDataAsync(entry.DataStream, token).ConfigureAwait(false);
                    files.Add(new FileHash(entry.Name, Convert.ToHexStringLower(checksum)));
                    extractedSize = checked(extractedSize + entry.Length);
                }

                // TAR can end before the XZ integrity checks and index have been read.
                await xz.CopyToAsync(Stream.Null, token).ConfigureAwait(false);
            }
            catch (LzmaException error) when (error is LzmaDataErrorException or LzmaFormatException)
            {
                throw new InvalidDataException(error.Message, error);
            }

            await using var compressed = File.OpenRead(path);
            var archiveHash = await SHA256.HashDataAsync(compressed, token).ConfigureAwait(false);
            return new Result(compressed.Length, extractedSize, Convert.ToHexStringLower(archiveHash), files);
        }
    }
}
