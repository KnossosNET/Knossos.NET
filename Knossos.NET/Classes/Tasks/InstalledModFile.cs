using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using VP.NET;

namespace Knossos.NET.Classes.Tasks
{
    internal static class InstalledModFile
    {
        internal static string Resolve(string root, string? relativePath)
        {
            var relative = relativePath?.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(relative) || !KnUtils.IsSubPath(root, relative))
                throw new InvalidDataException("Invalid file path in the mod manifest.");
            return Path.GetFullPath(Path.Combine(root, relative));
        }

        internal static string CompressedPath(string path) =>
            path.EndsWith(".vp", StringComparison.OrdinalIgnoreCase) ? path + "c" : path + ".lz41";

        internal static string Find(string expected) =>
            File.Exists(expected) ? expected : CompressedPath(expected);

        internal static void CreateUnlinkedDirectory(string root, string path)
        {
            for (var folder = new DirectoryInfo(path); folder != null &&
                KnUtils.IsSubPath(root, Path.GetRelativePath(root, folder.FullName)); folder = folder.Parent)
            {
                if (folder.Exists && (folder.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Cannot write package files through a linked directory.");
            }
            Directory.CreateDirectory(path);
        }

        internal static bool NeedsCompressionChange(Mod mod, bool compress, CancellationToken token)
        {
            if (mod.modSettings.isCompressed != compress) return true;
            if (compress) return false;

            // An interrupted conversion can leave compressed files without setting the flag.
            bool ContainsCompressedFiles(string folder, bool recursive, bool includeLooseFiles)
            {
                if (!Directory.Exists(folder)) return false;
                foreach (var file in Directory.EnumerateFiles(folder, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = recursive,
                    AttributesToSkip = FileAttributes.ReparsePoint
                }))
                {
                    if (token.IsCancellationRequested) return false;
                    var extension = Path.GetExtension(file);
                    if (extension.Equals(".vpc", StringComparison.OrdinalIgnoreCase) ||
                        includeLooseFiles && extension.Equals(".lz41", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }

            return mod.devMode
                ? ContainsCompressedFiles(mod.fullPath, true, true)
                : ContainsCompressedFiles(mod.fullPath, false, false) ||
                    ContainsCompressedFiles(Path.Combine(mod.fullPath, "data"), true, true);
        }

        internal static (long Bytes, bool HasCompressedFiles) MeasureStorage(Mod mod, CancellationToken token)
        {
            bool hasCompressedFiles = false;
            long SumFolder(string folder, bool recursive)
            {
                long bytes = 0;
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions
                {
                    RecurseSubdirectories = recursive,
                    AttributesToSkip = FileAttributes.ReparsePoint
                }))
                {
                    token.ThrowIfCancellationRequested();
                    bytes += file.Length;
                    hasCompressedFiles |= file.Extension.Equals(".lz41", StringComparison.OrdinalIgnoreCase) ||
                        file.Extension.Equals(".vpc", StringComparison.OrdinalIgnoreCase);
                }
                return bytes;
            }

            token.ThrowIfCancellationRequested();
            if (mod.id != "FS2" || mod.type == ModType.dlc) return (SumFolder(mod.fullPath, true), hasCompressedFiles);

            // The retail FS2 root can also contain other separately installed mods.
            var data = Path.Combine(mod.fullPath, "data");
            var bytes = SumFolder(mod.fullPath, false) + (Directory.Exists(data) ? SumFolder(data, true) : 0);
            return (bytes, hasCompressedFiles);
        }

        internal static bool PublishFiles(string stagingFolder, string modFolder, CancellationToken token, bool removeCompressedAlternates = false)
        {
            if (!Directory.Exists(stagingFolder)) return true;
            var directories = new Stack<DirectoryInfo>();
            directories.Push(new DirectoryInfo(stagingFolder));
            while (directories.TryPop(out var directory))
            {
                foreach (var entry in directory.EnumerateFileSystemInfos())
                {
                    if (token.IsCancellationRequested) return false;
                    var destination = Resolve(modFolder, Path.GetRelativePath(stagingFolder, entry.FullName));
                    var linked = (entry.Attributes & FileAttributes.ReparsePoint) != 0;
                    if (linked && removeCompressedAlternates) continue;
                    var parent = entry is DirectoryInfo && !linked ? destination : Path.GetDirectoryName(destination)!;
                    CreateUnlinkedDirectory(modFolder, parent);
                    if (linked)
                    {
                        // Keep relative links inside the extracted tree without following them.
                        if (entry.LinkTarget is not { } target || Path.IsPathRooted(target) ||
                            !KnUtils.IsSubPath(stagingFolder, Path.GetRelativePath(stagingFolder, Path.GetFullPath(target, directory.FullName))))
                            throw new IOException("Cannot publish a link outside the extracted files.");
                        if (entry is DirectoryInfo) Directory.Move(entry.FullName, destination);
                        else File.Move(entry.FullName, destination, overwrite: true);
                    }
                    else if (entry is DirectoryInfo child)
                    {
                        directories.Push(child);
                    }
                    else
                    {
                        // Replace the directory entry so that the original content of any hardlink stays intact.
                        File.Move(entry.FullName, destination, overwrite: true);
                        if (removeCompressedAlternates) File.Delete(CompressedPath(destination));
                    }
                }
            }
            return true;
        }

        internal static async Task<string?> GetHashAsync(string actual, string expected, CancellationToken token)
        {
            if (actual == expected)
            {
                var digest = await KnUtils.TryComputeFileSha256Async(actual, token);
                return digest == null ? null : Convert.ToHexString(digest);
            }

            using var sha = SHA256.Create();
            using var hash = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
            if (expected.EndsWith(".vp", StringComparison.OrdinalIgnoreCase))
            {
                await VPContainer.WriteUncompressedAsync(actual, hash, token);
            }
            else
            {
                using var input = File.OpenRead(actual);
                // An explicit header requires the decoder to reject an invalid or truncated file.
                VPCompression.DecompressStream(input, hash, CompressionHeader.LZ41, cancellationToken: token);
            }

            hash.FlushFinalBlock();
            return Convert.ToHexString(sha.Hash!);
        }
    }
}
