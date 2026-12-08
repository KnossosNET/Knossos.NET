using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Models
{
    internal sealed class NebulaCatalog
    {
        private sealed class Document
        {
            public Release[]? mods { get; init; }
            public Release[]? engines { get; init; }
            public Release[]? dlcs { get; init; }
            public Identity[]? data { get; init; }
            public MirrorEntry[]? mirrors { get; init; }
        }

        private sealed record Release(string id, string version, string? last_update, string? stability, string[]? compatibility);
        private sealed record Identity(string id, string? title, string? tile, string? parent, string? first_release,
            [property: JsonConverter(typeof(JsonStringEnumConverter))] ModType type, string? tags);
        private sealed record MirrorEntry(string url, string type);
        internal sealed record Mirror(Uri Address, string Type)
        {
            internal string BaseUrl => Address.AbsoluteUri.TrimEnd('/');

            internal bool Contains(Uri file)
            {
                if (!file.Scheme.Equals(Address.Scheme, StringComparison.OrdinalIgnoreCase)
                    || !file.IdnHost.Equals(Address.IdnHost, StringComparison.OrdinalIgnoreCase)
                    || file.Port != Address.Port) return false;
                var root = Address.AbsolutePath.TrimEnd('/');
                return file.AbsolutePath.Equals(root, StringComparison.Ordinal)
                    || file.AbsolutePath.StartsWith(root + "/", StringComparison.Ordinal);
            }
        }

        private readonly Dictionary<string, Identity> identities;
        private readonly Release[] releases;
        private readonly Release[] dlcs;
        internal IReadOnlyList<Mirror> Mirrors { get; }

        private NebulaCatalog(Document document)
        {
            if (document.mods == null || document.engines == null || document.dlcs == null
                || document.data == null || document.mirrors == null)
                throw new JsonException("Missing lists in the Nebula V2 catalog.");

            identities = document.data.ToDictionary(entry => entry.id, StringComparer.Ordinal);
            releases = ReadReleases(document.mods, ModType.mod, ModType.tc)
                .Concat(ReadReleases(document.engines, ModType.engine)).ToArray();
            dlcs = ReadReleases(document.dlcs, ModType.dlc).ToArray();
            Mirrors = document.mirrors.Select(ReadMirror).ToArray();
            if (!Mirrors.Any(mirror => mirror.Type == "main")
                || Mirrors.Select(mirror => mirror.BaseUrl).Distinct(StringComparer.Ordinal).Count() != Mirrors.Count)
                throw new JsonException("The Nebula V2 catalog requires unique mirrors and a main mirror.");
        }

        internal static async Task<NebulaCatalog> ReadAsync(string path, CancellationToken cancellationToken)
        {
            using var stream = File.OpenRead(path);
            var document = await JsonSerializer.DeserializeAsync<Document>(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false) ?? throw new JsonException("Empty Nebula V2 catalog.");
            return new NebulaCatalog(document);
        }

        internal List<Mod> GetReleases(string? id = null) =>
            releases.Where(release => id == null || release.id == id).Select(CreateMod).ToList();

        internal List<Mod> GetDlcs() => dlcs.Select(CreateMod).ToList();

        internal IEnumerable<string> SelectArchiveUrls(IEnumerable<string> urls, IReadOnlySet<string> disabled)
        {
            foreach (var url in urls)
            {
                var mirror = Uri.TryCreate(url, UriKind.Absolute, out var address)
                    ? Mirrors.Where(candidate => candidate.Contains(address)).MaxBy(candidate => candidate.Address.AbsolutePath.Length)
                    : null;
                if (mirror == null || !disabled.Contains(mirror.BaseUrl)) yield return url;
            }
        }

        internal IEnumerable<(string Id, string? Tags)> GetModTags() => identities.Values
            .Where(identity => identity.type is ModType.mod or ModType.tc)
            .Select(identity => (identity.id, identity.tags));

        private IEnumerable<Release> ReadReleases(IEnumerable<Release> entries, params ModType[] types)
        {
            foreach (var entry in entries)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.id) || string.IsNullOrWhiteSpace(entry.version)
                    || !identities.TryGetValue(entry.id, out var identity) || !types.Contains(identity.type))
                    throw new JsonException("A Nebula V2 release has missing or incompatible metadata.");
                yield return entry;
            }
        }

        private Mod CreateMod(Release release)
        {
            var identity = identities[release.id];
            return new Mod
            {
                id = release.id,
                version = release.version,
                title = string.IsNullOrWhiteSpace(identity.title) ? identity.id : identity.title,
                tile = identity.tile,
                parent = identity.parent,
                type = identity.type,
                firstRelease = identity.first_release,
                lastUpdate = release.last_update,
                stability = release.stability,
                tags = identity.tags,
                CatalogCompatibility = release.compatibility?.ToArray()
            };
        }

        private static Mirror ReadMirror(MirrorEntry entry)
        {
            if (entry == null || entry.type is not ("main" or "cold")
                || !Uri.TryCreate(entry.url, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https")
                || string.IsNullOrEmpty(address.Host) || address.UserInfo.Length != 0
                || address.Query.Length != 0 || address.Fragment.Length != 0)
                throw new JsonException("Invalid download mirror in the Nebula V2 catalog.");
            return new Mirror(address, entry.type);
        }
    }
}
