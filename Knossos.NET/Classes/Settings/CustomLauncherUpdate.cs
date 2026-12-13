using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Knossos.NET.Classes.Settings;

internal sealed class CustomLauncherUpdate(string bootstrapPath, string dataDirectory)
{
    internal const string FileName = "custom_launcher.json";
    private const string SnapshotProperty = "_LauncherAssets";
    private string SnapshotsDirectory => Path.Combine(dataDirectory, "launcher-assets");
    private string FallbackPath => Path.Combine(SnapshotsDirectory, FileName);

    internal static CustomLauncherData ReadBootstrap(string path, string? hardcodedId)
    {
        var file = File.Exists(path) ? ReadConfiguration(path).Data : new CustomLauncherData();
        var id = hardcodedId ?? file.ModID;
        return file with { ModID = KnUtils.IsSafePathComponent(id) ? id : null };
    }

    internal CustomLauncherData ReadInstalled(CustomLauncherData bootstrap)
    {
        if (!File.Exists(FallbackPath)) return bootstrap;
        var (_, saved) = ReadConfiguration(FallbackPath);
        return saved.ModID == bootstrap.ModID && SnapshotPath(saved.AssetSnapshot) is { } path && Directory.Exists(path)
            ? saved : bootstrap;
    }

    internal static string? FindSource(Mod mod)
    {
        if (string.IsNullOrEmpty(mod.fullPath) || !IsOrdinaryDirectory(mod.fullPath)) return null;
        IEnumerable<string> roots = mod.devMode
            ? mod.packages.Where(package => !package.isVp && KnUtils.IsSafePathComponent(package.folder))
                .Select(package => Path.Combine(mod.fullPath, package.folder!))
            : new[] { mod.fullPath };

        foreach (var root in roots)
        {
            var data = Path.Combine(root, "data");
            var launcher = Path.Combine(data, "launcher");
            if (IsOrdinaryDirectory(root) && IsOrdinaryDirectory(data) && IsOrdinaryDirectory(launcher)
                && new FileInfo(Path.Combine(launcher, FileName)) is { Exists: true } config
                && (config.Attributes & FileAttributes.ReparsePoint) == 0)
                return launcher;
        }
        return null;
    }

    internal CustomLauncherData? TryApply(Mod mod, string modId, bool? useDevelopmentServer = null)
    {
        if (mod.id != modId || mod.type != ModType.tc || FindSource(mod) is not { } source) return null;

        var (json, candidate) = ReadConfiguration(Path.Combine(source, FileName));
        if (candidate.ModID != null && candidate.ModID != modId)
            throw new InvalidDataException("The packaged launcher configuration targets a different TC.");

        // Runtime AXAML is supported for the launcher distributed by the author. Game packages
        // can supply data and HTML, but cannot introduce runtime-loaded AXAML.
        if (candidate.CustomMenuButtons?.Any(button => string.Equals(button.Type, "AxamlContent", StringComparison.OrdinalIgnoreCase)) == true)
            throw new InvalidDataException("Game packages cannot supply runtime AXAML menu entries.");
        if (candidate.HomeLinkButtons?.Any(button => !IsWebUrl(button.LinkURL)) == true)
            throw new InvalidDataException("Packaged home links must use HTTP or HTTPS.");

        json["ModID"] = modId;
        // Server selection belongs to the launcher profile and its saved credentials.
        if (useDevelopmentServer.HasValue) json[nameof(candidate.UseNebulaDevelopmentServer)] = useDevelopmentServer.Value;
        else json.Remove(nameof(candidate.UseNebulaDevelopmentServer));
        json.Remove(SnapshotProperty);
        var assetFiles = ReadAssetFiles(source)
            .Where(path => !string.Equals(path, FileName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.Ordinal).ToArray();

        var target = File.Exists(FallbackPath) ? FallbackPath : bootstrapPath;
        if (assetFiles.Length == 0 && HasSameConfiguration(target, json)) return null;

        Directory.CreateDirectory(SnapshotsDirectory);
        var staging = Path.Combine(SnapshotsDirectory, ".staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            fingerprint.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(json.ToJsonString())));
            foreach (var relative in assetFiles)
            {
                var destination = Path.Combine(staging, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(Path.Combine(source, relative), destination);
                fingerprint.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(relative.Replace(Path.DirectorySeparatorChar, '/'))));
                using var file = File.OpenRead(destination);
                fingerprint.AppendData(SHA256.HashData(file));
            }

            var snapshot = Convert.ToHexString(fingerprint.GetHashAndReset());
            var snapshotPath = SnapshotPath(snapshot)!;
            if (!Directory.Exists(snapshotPath))
            {
                // Another instance may already have published this exact snapshot.
                try { Directory.Move(staging, snapshotPath); }
                catch (IOException) when (Directory.Exists(snapshotPath)) { }
            }
            json[SnapshotProperty] = snapshot;

            if (HasSameConfiguration(target, json)) return null;
            try { WriteAtomically(target, json); }
            catch (Exception ex) when (target != FallbackPath && ex is UnauthorizedAccessException or IOException)
            {
                WriteAtomically(FallbackPath, json);
            }
            return candidate with { ModID = modId, AssetSnapshot = snapshot, UseNebulaDevelopmentServer = useDevelopmentServer };
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    internal string? ResolveAsset(string? snapshot, string? asset)
    {
        if (asset == null || SnapshotPath(snapshot) is not { } root) return asset;
        var parts = asset.Split(['/', '\\']);
        if (parts.All(KnUtils.IsSafePathComponent))
        {
            var path = Path.Combine(root, Path.Combine(parts));
            if (File.Exists(path)) return path;
        }
        return asset;
    }

    private string? SnapshotPath(string? snapshot) => snapshot is { Length: 64 } && snapshot.All(Uri.IsHexDigit)
        ? Path.Combine(SnapshotsDirectory, snapshot) : null;

    private static bool IsWebUrl(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static bool IsOrdinaryDirectory(string path) =>
        new DirectoryInfo(path) is { Exists: true } directory && (directory.Attributes & FileAttributes.ReparsePoint) == 0;

    private static IEnumerable<string> ReadAssetFiles(string root, string relativeDirectory = "")
    {
        foreach (var item in new DirectoryInfo(Path.Combine(root, relativeDirectory)).EnumerateFileSystemInfos())
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0 || !KnUtils.IsSafePathComponent(item.Name))
                throw new InvalidDataException("Invalid launcher package path: " + item.Name);
            var relative = Path.Combine(relativeDirectory, item.Name);
            if (item is DirectoryInfo)
            {
                foreach (var file in ReadAssetFiles(root, relative)) yield return file;
            }
            else yield return relative;
        }
    }

    private static (JsonObject Json, CustomLauncherData Data) ReadConfiguration(string path)
    {
        using var file = File.OpenRead(path);
        var json = JsonNode.Parse(file) as JsonObject ?? throw new JsonException("Expected a launcher configuration object.");
        return (json, json.Deserialize<CustomLauncherData>()!);
    }

    private static bool HasSameConfiguration(string target, JsonObject candidate)
    {
        try { return File.Exists(target) && JsonNode.DeepEquals(ReadConfiguration(target).Json, candidate); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    private static void WriteAtomically(string target, JsonObject candidate)
    {
        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, ".launcher-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, candidate, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, target, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
