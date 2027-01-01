# Knossos library export format

Version 1 uses a forward-readable TAR stream. A `.kne` file contains the TAR directly. The default `.kne.lz4` file wraps it in one standard LZ4 data frame with magic bytes `04 22 4D 18` and checksums for the individual blocks and the frame content. A `.kne.xz` file wraps the TAR in XZ. Standard TAR, LZ4, and XZ tools can inspect these variants. URLs can use any filename since remote imports detect the compression from the stream.

Knossos encodes LZ4 archives and network streams using LZ4 HC level 3. The standard frame format is the same at every compression level.

The first TAR member is `manifest.json`, encoded as UTF-8. See [Manifest JSON](#manifest-json) for its fields and an example.

The only other top-level path is `export/`. Item numbers are zero-based indexes into `items`.

| Path | Contents |
| --- | --- |
| `export/mods/<item>/` | Explicitly selected mods and total conversions |
| `export/dependencies/<item>/` | Mods and total conversions included as dependencies |
| `export/builds/<item>/` | Engine builds, whether explicitly selected or required |
| `export/dlcs/<item>/` | DLC releases |
| `export/settings/<item>.json` | Optional mod settings, without compression or DLC activation state |

Each item's members are contiguous and follow the order of `items`. Its settings member, when present, precedes its content. Each item's `mod.json` is a member of its content folder.

Import previews read the first member. Imports can stop once the selected items have been processed. The file inventory controls what gets installed. Undeclared archive members are ignored, and a missing or mismatched declared member fails its item. Regular files and directories can be installed alongside relative symbolic links to declared files or directories in the same item.

## Transfer rules

FreeSpace 2 Retail must be installed locally through the installer. The same rules apply to local archives, archives opened from a URL, and Knossos Network transfers. Exclude the retail release and its base VP/VPC packs from exports. A receiver must have a registered retail installation with its root pack before importing any item whose `parent` is `FS2`. Reject retail content in incoming transfers as well.

The options for including mod dependencies and required engine builds are independent. Continue tracing dependencies through omitted mods to find required engines. An exported engine still uses a `Dependency` relationship. If its immediate owner is omitted, link the engine to the nearest included release that requires it.

## Knossos Network

Hosting is off by default and can be enabled in Settings. Importing as a client is always available on supported platforms. Hosts require a PIN by default. The host generates a four-digit PIN per application start and shows it in Settings while PIN access is enabled. Knossos Network is for trusted local networks. The PIN controls access to the host, and the TCP stream is unencrypted.

On Android, a host is discoverable and accepts new requests while the launcher is visible. Queued and running sends and imports use the launcher task service so they can continue when the app is in the background or the screen is off.

The default port is `47782` for both TCP transfers and IPv4 UDP discovery. Discovery broadcasts `KNOSSOS-LIBRARY-1` and receives a unicast JSON announcement with `name` and `requiresPin`. Clients ignore discovery replies from their own network interfaces. A client can also enter a private IP address directly, including a host on another private subnet. Announcements carry no PIN or release inventory.

Each TCP connection carries one request and one reply. Both are UTF-8 JSON frames prefixed by a four-byte little-endian length. A version `1` request has an `action` of `Catalog`, `Preview`, or `Export` and includes `pin` when required. The catalog returns release identities rather than local filesystem paths. A preview takes release identities and the export options and returns a `manifest` for choosing what to install. An export can supply `included` indexes from that preview, which restricts the archive to the selected items and remaps their relationships. The host queues the approved export alongside other library tasks.

The client requests `lz4: true` by default. The transfer uses an LZ4 frame when the host acknowledges with `lz4: true` in its export reply. A missing or false flag in the request or reply means plain TAR, including transfers with older clients or hosts. The stream follows the reply frame on the same connection, with no intermediate archive file at either end. The receiver compares the streamed manifest with the selected preview before installing files. Closing the receiver's connection cancels the queued or running send.

## Manifest JSON

Assign a zero-based index to each exported release in the order it will be written. The exporter lists a release once per combination of `type`, `id`, and `version`, even when several owners depend on it. Keep its index consistent across the `items` array, archive paths, settings path, and relationships. Build the file inventory after staging so names and byte sizes match the payload actually written to TAR.

In a bulk export, explicitly selecting a release sets `primary` to `true` and preserves its incoming dependency relationships. A promoted mod or total conversion is stored under `export/mods/`.

The root object contains `formatVersion` as the integer `1`, `items` as a nonempty array, and `relationships` as an array that can be empty. The UTF-8 JSON member has a maximum size of 32 MiB. Property names use camel case. Enum values are strings with the spellings below.

### Items

| Field | Value |
| --- | --- |
| `id`, `version`, `title` | Strings copied from the release. `id` and `version` must be safe path components. |
| `type` | `mod`, `tc`, `engine`, or `dlc`. |
| `parent` | Parent total-conversion ID for `mod` and `dlc`. Can be `null` for `tc` and `engine`. |
| `primary` | Boolean. `true` for explicitly selected releases. This flag also determines the content folder for `mod` and `tc`. |
| `developer` | Boolean. Preserves the release's developer mode. |
| `compressed` | Boolean. Records the LZ41 or VPC compression state of the installed payload. Plain TAR and LZ4 frames carry the original payload. XZ exports stage decompressed payloads and write `false` here. |
| `hasSettings` | Boolean. `true` when `export/settings/<item>.json` is present. |
| `executables` | Array of executable descriptors for engine builds. Use `[]` for other items. |
| `dlcTargets` | DLC target selectors from the release's `core` package. Use `null` for other items. A `null` or empty array on a DLC allows compatible releases within its parent total conversion. |
| `files` | Inventory of files, directories, and links in the item's content folder. Include a regular `mod.json` at the root. |

An executable descriptor has `type`, `architecture`, and `platform` fields. The exporter describes executables present in the archived build.

| Field | Values |
| --- | --- |
| `type` | `Unknown`, `Release`, `Debug`, `Fred2`, `Fred2Debug`, `QtFred`, `QtFredDebug`, `Flags` |
| `architecture` | `x86`, `x64`, `x86_avx`, `x64_avx`, `x86_avx2`, `x64_avx2`, `arm32`, `arm64`, `riscv32`, `riscv64`, `other` |
| `platform` | `Windows`, `Linux`, `MacOSX`, `Android`, `Unknown` |

A DLC target selector has an `id` for the target mod or total conversion, a `version` constraint such as `>=1.0.0 && <2.0.0` or `null` for any version, and a `packages` field. Use `null` for `packages` when constructing a DLC target selector. Any matching selector qualifies the target within the DLC's parent total conversion.

### File inventory

| Field | Value |
| --- | --- |
| `path` | Path relative to the item's content folder, with `/` separators. Paths must be unique even when case is ignored. Each parent folder must have a `Directory` entry. |
| `size` | Nonnegative integer byte length for a regular file. Use `0` for directories and links. The sum gives the item's installed payload size before optional import compression. |
| `kind` | `File`, `Directory`, `FileLink`, or `DirectoryLink`. |
| `target` | Item-relative path of a declared `File` or `Directory` for the corresponding link kind. Use `null` for regular files and directories. The TAR symbolic link stores this target relative to the link's own parent directory. |

Use safe path components throughout the inventory. Absolute paths, traversal components (`.` and `..`), and Windows reserved filenames are invalid. Optional settings are stored at their separate archive path and are outside the inventory.

### Relationships

Each relationship has integer `owner` and `item` values that refer to distinct positions in `items`, and a string `kind`. `Dependency` points from the requiring release to the exported dependency. `EnabledDlc` points from a mod or total conversion to a DLC that was enabled for that version. A single item can have multiple incoming relationships.

### Example

This export contains the explicitly selected total conversion at index `0`, its build dependency at index `1`, and its enabled DLC at index `2`. The settings for the total conversion are at `export/settings/0.json`. Each `size` must match its TAR member's payload in a real export.

```json
{
  "formatVersion": 1,
  "items": [
    {
      "id": "sample-campaign",
      "version": "1.1.0",
      "title": "Sample Campaign",
      "type": "tc",
      "parent": null,
      "primary": true,
      "developer": false,
      "compressed": false,
      "hasSettings": true,
      "executables": [],
      "dlcTargets": null,
      "files": [
        { "path": "mod.json", "size": 600, "kind": "File", "target": null },
        { "path": "data", "size": 0, "kind": "Directory", "target": null },
        { "path": "data/mission.fs2", "size": 4096, "kind": "File", "target": null }
      ]
    },
    {
      "id": "FSO",
      "version": "24.2.0",
      "title": "FreeSpace Open",
      "type": "engine",
      "parent": null,
      "primary": false,
      "developer": false,
      "compressed": false,
      "hasSettings": false,
      "executables": [{ "type": "Release", "architecture": "x64", "platform": "Windows" }],
      "dlcTargets": null,
      "files": [
        { "path": "mod.json", "size": 830, "kind": "File", "target": null },
        { "path": "fs2_open.exe", "size": 8192, "kind": "File", "target": null }
      ]
    },
    {
      "id": "sample-campaign-dlc",
      "version": "1.0.0",
      "title": "Sample Campaign DLC",
      "type": "dlc",
      "parent": "sample-campaign",
      "primary": false,
      "developer": false,
      "compressed": false,
      "hasSettings": false,
      "executables": [],
      "dlcTargets": [{ "id": "sample-campaign", "version": ">=1.0.0 && <2.0.0", "packages": null }],
      "files": [
        { "path": "mod.json", "size": 810, "kind": "File", "target": null },
        { "path": "dlc.vp", "size": 2048, "kind": "File", "target": null }
      ]
    }
  ],
  "relationships": [
    { "owner": 0, "item": 1, "kind": "Dependency" },
    { "owner": 0, "item": 2, "kind": "EnabledDlc" }
  ]
}
```
