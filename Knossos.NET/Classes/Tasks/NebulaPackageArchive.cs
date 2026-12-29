using LzmaNet;
using System;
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
            IProgress<long>? progress, Action? beginVerification, CancellationToken token)
        {
            var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
                var options = new XzCompressOptions
                {
                    Preset = 7,
                    BlockSize = 128 * 1024 * 1024,
                    DictionarySize = 16 * 1024 * 1024,
                    Threads = threads,
                    CheckType = XzCheckType.Crc64,
                    Progress = progress
                };

                await using (var output = File.Create(temporary))
                await using (var xz = new XzCompressStream(output, options))
                {
                    try
                    {
                        await using var tar = new TarWriter(xz, TarEntryFormat.Ustar, leaveOpen: true);
                        foreach (var entry in entries)
                        {
                            token.ThrowIfCancellationRequested();
                            var attributes = File.GetAttributes(entry.SourcePath);
                            var isDirectory = (attributes & FileAttributes.Directory) != 0;
                            FileSystemInfo file = isDirectory ? new DirectoryInfo(entry.SourcePath) : new FileInfo(entry.SourcePath);
                            var link = file.LinkTarget;
                            var type = link != null ? TarEntryType.SymbolicLink
                                : isDirectory ? TarEntryType.Directory : TarEntryType.RegularFile;
                            await using var input = type == TarEntryType.RegularFile ? File.OpenRead(entry.SourcePath) : null;
                            var tarEntry = CreateTarEntry(type, entry.Name, link, input?.Length ?? 0);
                            if (link != null)
                                tarEntry.LinkName = link.Replace(Path.DirectorySeparatorChar, '/');
                            else if (!OperatingSystem.IsWindows())
                                tarEntry.Mode = File.GetUnixFileMode(entry.SourcePath);

                            if (input != null) tarEntry.DataStream = input;
                            await tar.WriteEntryAsync(tarEntry, token).ConfigureAwait(false);
                        }
                        token.ThrowIfCancellationRequested();
                    }
                    catch
                    {
                        xz.Abort();
                        throw;
                    }
                }

                beginVerification?.Invoke();
                var result = await VerifyAsync(temporary, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                File.Move(temporary, destination, overwrite: true);
                return result;
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Log.Add(Log.LogSeverity.Warning, nameof(NebulaPackageArchive), exception);
                }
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
                await using var xz = new XzDecompressStream(input);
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
