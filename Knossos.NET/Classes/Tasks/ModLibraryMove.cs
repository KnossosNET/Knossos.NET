using Knossos.NET.Classes.FS2Installer;
using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.Tasks
{
    internal static class ModLibraryMove
    {
        internal const string TemporaryDirectoryPrefix = ".knossos-move-";

        internal static string GetDestination(Mod mod, string library, IReadOnlyList<string> libraries)
        {
            var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod.fullPath));
            var sourceLibrary = Knossos.GetLibraryForPath(source);
            var retail = Fs2RetailMove.IsRetail(mod);
            if (sourceLibrary == null || (!retail && Knossos.LibraryPathComparer.Equals(sourceLibrary, source)) ||
                !Knossos.IsPathInLibrary(sourceLibrary, source))
                throw new IOException($"'{source}' is not a mod folder within a configured library.");
            CheckLibrary(library, libraries);
            if (Knossos.LibraryPathComparer.Equals(sourceLibrary, library))
                return source;

            var destination = Path.Combine(library, retail ? "FS2" : Path.GetRelativePath(sourceLibrary, source));
            if (!Knossos.IsPathInLibrary(library, destination))
                throw new IOException($"'{destination}' is outside the destination library.");
            if (!retail && (File.Exists(destination) || Directory.Exists(destination)))
                throw new IOException($"'{destination}' already exists.");
            var movedFolder = retail ? Path.Combine(source, Fs2RetailMove.DataDirectory) : source;
            foreach (var other in Knossos.GetInstalledModList(null).Where(other => !ReferenceEquals(other, mod)))
            {
                var relative = Path.GetRelativePath(movedFolder, other.fullPath);
                if (relative == "." || KnUtils.IsSubPath(movedFolder, relative))
                    throw new IOException($"'{movedFolder}' contains other installed mods.");
            }

            var earlierLibraries = libraries.TakeWhile(path => !Knossos.LibraryPathComparer.Equals(path, library)).Append(library);
            var shadowingCopy = Knossos.GetDuplicateModPaths(mod).FirstOrDefault(path =>
                Directory.Exists(path) &&
                earlierLibraries.Contains(Knossos.GetLibraryForPath(path) ?? string.Empty, Knossos.LibraryPathComparer));
            if (shadowingCopy != null)
                throw new IOException($"An existing copy at '{shadowingCopy}' would conflict with the moved version.");
            return destination;
        }

        private static void CheckLibrary(string library, IReadOnlyList<string> libraries)
        {
            if (!libraries.Contains(library, Knossos.LibraryPathComparer) || !Directory.Exists(library))
                throw new IOException($"The destination library '{library}' is unavailable.");
        }

        internal static async Task<bool> MoveAsync(Mod mod, string library, string destination, CancellationToken token, Action<float> progress)
        {
            if (token.IsCancellationRequested) return false;
            var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod.fullPath));
            if (Knossos.LibraryPathComparer.Equals(source, destination))
                return true;
            CheckLibrary(library, Knossos.GetLibraryPaths());
            if (Fs2RetailMove.IsRetail(mod))
                return await Fs2RetailMove.MoveAsync(source, destination, token, progress).ConfigureAwait(false);

            var destinationParent = Path.GetDirectoryName(destination)!;
            Directory.CreateDirectory(destinationParent);
            if (token.IsCancellationRequested) return false;
            try
            {
                // A rename on the same filesystem preserves links, attributes and timestamps.
                Directory.Move(source, destination);
                return true;
            }
            catch (IOException) when (Directory.Exists(source) && !Directory.Exists(destination) && !File.Exists(destination))
            {
                // Across volumes Directory.Move may fail. Publish a complete staged copy instead.
            }

            var staging = Path.Combine(destinationParent, TemporaryDirectoryPrefix + Guid.NewGuid().ToString("N"));
            var backup = Path.Combine(Path.GetDirectoryName(source)!, TemporaryDirectoryPrefix + Guid.NewGuid().ToString("N"));
            try
            {
                var snapshot = CopyTree(source, staging, token, progress);
                if (token.IsCancellationRequested) return false;
                CheckLibrary(library, Knossos.GetLibraryPaths());
                if (snapshot?.FindChangedPath(token) is { } changedPath)
                    throw new IOException($"'{changedPath}' changed during the move. Try again after closing any applications using it.");
                if (token.IsCancellationRequested) return false;
                Directory.Move(staging, destination);
                try
                {
                    Directory.Move(source, backup);
                }
                catch
                {
                    Directory.Move(destination, staging);
                    throw;
                }

                CleanTemporaryDirectory(backup);
                return true;
            }
            finally
            {
                CleanTemporaryDirectory(staging);
            }
        }

        internal static TreeSnapshot? CopyTree(string source, string staging, CancellationToken token, Action<float>? progress = null, bool preferHardlinks = false)
        {
            var entries = ReadTree(source, token);
            if (entries == null) return null;
            if (!entries.ContainsKey("."))
                throw new DirectoryNotFoundException($"The source folder '{source}' is unavailable.");
            foreach (var (relativePath, entry) in entries)
            {
                if (token.IsCancellationRequested) return null;
                if (entry.IsLink)
                    throw new IOException($"Cannot copy the linked path '{Path.Combine(source, relativePath)}'.");
                if (entry.IsDirectory)
                    Directory.CreateDirectory(Path.Combine(staging, relativePath));
            }

            // Native file copies preserve modes needed by scripts and other developer files.
            var bytes = Math.Max(1, entries.Values.Sum(entry => entry.Length));
            long written = 0;
            var lastPercent = -1;
            foreach (var (relativePath, file) in entries.Where(pair => !pair.Value.IsDirectory))
            {
                if (token.IsCancellationRequested) return null;
                var originalFile = Path.Combine(source, relativePath);
                var stagedFile = Path.Combine(staging, relativePath);
                if (!preferHardlinks || !Helpers.HardLink.CreateFileLink(originalFile, stagedFile, logFailure: false))
                    File.Copy(originalFile, stagedFile);
                written += file.Length;
                var percent = (int)Math.Min(99, 100.0 * written / bytes);
                if (percent != lastPercent)
                {
                    progress?.Invoke(percent / 100f);
                    lastPercent = percent;
                }
            }
            return new TreeSnapshot(source, entries);
        }

        private static Dictionary<string, TreeEntry>? ReadTree(string source, CancellationToken token)
        {
            var entries = new Dictionary<string, TreeEntry>(StringComparer.Ordinal);
            var pending = new Stack<FileSystemInfo>();
            pending.Push(new DirectoryInfo(source));
            while (pending.TryPop(out var info))
            {
                if (token.IsCancellationRequested) return null;
                info.Refresh();
                if (!info.Exists) continue;

                var isLink = (info.Attributes & FileAttributes.ReparsePoint) != 0;
                var relativePath = Path.GetRelativePath(source, info.FullName);
                if (info is DirectoryInfo directory)
                {
                    // The directory listing tracks additions and removals independently of directory timestamps.
                    entries.Add(relativePath, new TreeEntry(IsDirectory: true, IsLink: isLink));
                    if (!isLink)
                        foreach (var child in directory.EnumerateFileSystemInfos())
                        {
                            if (token.IsCancellationRequested) return null;
                            pending.Push(child);
                        }
                }
                else if (info is FileInfo file)
                {
                    entries.Add(relativePath, isLink ? new TreeEntry(IsDirectory: false, IsLink: true) :
                        new TreeEntry(IsDirectory: false, IsLink: false, file.Length, file.LastWriteTimeUtc));
                }
            }
            return entries;
        }

        internal readonly record struct TreeEntry(bool IsDirectory, bool IsLink, long Length = 0, DateTime LastWriteTimeUtc = default);

        internal sealed class TreeSnapshot(string source, Dictionary<string, TreeEntry> entries)
        {
            internal string? FindChangedPath(CancellationToken token)
            {
                Dictionary<string, TreeEntry>? current;
                try
                {
                    current = ReadTree(source, token);
                }
                catch (DirectoryNotFoundException)
                {
                    return source;
                }
                catch (FileNotFoundException ex)
                {
                    return ex.FileName ?? source;
                }

                if (current == null) return null;
                foreach (var (path, entry) in entries)
                {
                    if (token.IsCancellationRequested) return null;
                    if (!current.TryGetValue(path, out var actual) || entry != actual)
                        return Path.GetFullPath(Path.Combine(source, path));
                }
                foreach (var path in current.Keys)
                {
                    if (token.IsCancellationRequested) return null;
                    if (!entries.ContainsKey(path))
                        return Path.GetFullPath(Path.Combine(source, path));
                }
                return null;
            }
        }

        internal static void CleanTemporaryDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Warning, nameof(ModLibraryMove), $"Move cleanup failed for '{path}': {ex.Message}");
            }
        }
    }
}
