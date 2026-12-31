<img src="Knossos.NET.Android/Icon.png" alt="Knossos.NET" width="96">

# Knossos.NET

Knossos.NET (KNet) is a launcher and mod manager for **FreeSpace Open**, the open-source engine for FreeSpace 2. Use it to install the engine, browse and update mods from Nebula, and manage builds and tools for mod development.

[Download Knossos.NET](https://knossoslauncher.com/) · [GitHub releases](https://github.com/KnossosNET/Knossos.NET/releases) · [Report an issue](https://github.com/KnossosNET/Knossos.NET/issues)

## Get started

1. Download a Desktop build for Windows, macOS, or Linux. Android builds are available as APKs on the releases page.
2. Open Knossos.NET and choose a library folder for mods and engine builds.
3. Browse Nebula, select a mod, and install it. Use the mod's Properties to manage versions, packages, and launch options.

Many mods require the retail FreeSpace 2 files. Standalone total conversions bundle the game content they need. [Knossos.NET downloads and setup](https://knossoslauncher.com/)

## Mods, libraries, and tools

- Install and manage mods in multiple libraries. Choose the destination when installing or move an installed version from **Properties → Local Files**.
- Reuse disk space with compressed VP archives and optional hardlinks between identical files in different versions. Editing a hardlinked file changes every version that references it. Create a developer version before editing installed content.
- Use filters and tags to find mods. Maintainers can propose additions through the [KNet resources repository](https://github.com/KnossosNET/KNet-General-Resources-Repo).
- Create developer versions, work with packages, and launch tools such as FRED from the launcher.
- Load legacy mod folders with a supported `mod.ini` when they are in the expected library location. [Supported mod.ini keys](https://wiki.hard-light.net/index.php/Mod.ini#KnossosNET_Support)
- Package a Desktop launcher for one total conversion with [Custom TC Mode](https://github.com/KnossosNET/Knet-CustomTc-Mode-Example). The Futuristic launcher supports Properties shortcuts, embedded sidebar pages, a DLC-only Develop workspace, and configuration and artwork shipped with TC releases. Set `DlcDisplayName` in `custom_launcher.json` to rename the DLC section across the launcher.

### Mod dependency versions

Dependencies that name the same mod ID must agree on one release. Knossos.NET combines the packages requested by all active declarations. When the version requirements overlap, the installed mod card expects one release to supply every requested package. Packages spread across releases can trigger the missing-dependency indicator. For disjoint direct constraints, the card checks each declaration. A launch conflict can still require a decision even when each declaration is satisfied by a different installed release.

| Metadata | What it accepts |
| --- | --- |
| `null` or `*` | Any release, including installed releases with legacy labels |
| `1.2.3`, `=1.2.3`, or `==1.2.3` | An exact version. Short forms such as `1.2` use a zero patch. |
| `>=1.0.2 <=1.1.0` or `[1.0.2,1.1.0]` | A version that satisfies both bounds |
| `~1.0.2` | Version `1.0.2` or later on the `1.0` minor line. Adding `>=1.5.0` makes the requirement unsatisfiable. |
| `1.0 - 2.0` | An inclusive range. Use spaces around the hyphen. A compact string such as `1.0.0-2.0.0` is an exact release label. |

**Compatibility note for mod authors.** A versioned dependency requires a release with a parseable version. Malformed constraints and legacy labels that cannot be parsed now surface as unsatisfied requirements. Use a valid version and constraint for pinned dependencies. An any-version declaration is appropriate when the dependency intentionally accepts every release. FSO labels such as `RC2` and `RC10` use numeric suffix ordering, and `4.6.1-rc1` precedes the stable lower bound in `~4.6.1`.

### Launching across libraries

Knossos.NET resolves the selected mod, its dependencies, and enabled developer packages before launching FreeSpace Open. It queries the selected executable with `-get_flags json_v2`. When a compatible `bootstrap_version` is available, it passes a separate JSON manifest for each launch with `-bootstrap`. Older builds use `-mod` for single-library launches.

The manifest records the mount paths and order, each root's profile-relative `user_path`, and the owning mod. The selected mod still owns the settings and default write location. With the legacy `-mod` argument, the first entry is the primary mod.

Manifests live in `bootstrap/bootstrap-<id>.json` under the effective FSO preferences directory. Editors can reuse their original manifests when running the game. Failed launches remove their own manifests.

[Multi-library design](https://github.com/KnossosNET/Knossos.NET/issues/480) · [FSO bootstrap implementation](https://github.com/scp-fs2open/fs2open.github.com/pull/8086)

## Links from Nebula

The Desktop launcher reuses the running instance for the same settings folder, including when it is in the system tray. You can turn off **Open fso:// links** in Settings or disable **Use a single launcher instance** and restart the Desktop launcher.

| Link | Action |
| --- | --- |
| `fso://open/<mod-id>` | Open Information in Mod Properties. Nebula uses this format. |
| `fso://versions/<mod-id>` | Open Versions & Packages. |
| `fso://dlc/<mod-id>` | Open the mod's DLC page. Use the target mod's ID. |
| `fso://launch-options/<mod-id>` | Open Launch Options for an installed mod. |
| `fso://local-files/<mod-id>` | Open Local Files for an installed mod. |
| `fso://ingame-settings/<mod-id>` | Open Ingame Settings for an installed mod. |
| `fso://touch-ui/<mod-id>` | Open Touch UI for an installed mod on Android. |
| `fso://install/<id>` | Open the mod's package planner, offer the engine package picker, or ask to download the DLC. Downloaded DLC appears under compatible mods. |
| `fso://play/<mod-id>` | Launch the installed mod or offer installation if a matching release is available on Nebula. |
| `fso://config/pxo?login=<login>&password=<password>` | Ask before saving PXO multiplayer credentials and then open the Multiplayer page. |

Every link that takes a mod or release ID accepts an exact `?version=1.0.0`. For `play`, optional `engine` and `engineversion` select a build for this launch. `engineversion` alone selects an FSO version. `enginetype` accepts `release` (the default), `debug`, `fred2`, `fred2debug`, `qtfred`, and `qtfreddebug`. For example, `fso://play/my_cool_mod?version=1.0.0&engine=FSO&engineversion=25.0.0&enginetype=debug`. After installing a missing release, use the link again to play.

PXO links contain the password in the URL. Keep them private and open them directly in a trusted launcher. The PXO form requires a login of up to eight digits and a password of twelve lowercase letters.

On Windows and Linux, opening the launcher registers the current executable for your user account. If you move the launcher or AppImage, open it once from the new location to refresh the registration. On macOS, use the `Knossos.NET.app` bundle from the disk image. Launch Services can still offer the bundle when links are disabled, and Knossos.NET ignores those requests. On Android, open Knossos.NET once to enable the link handler. Both settings start enabled in the standard launcher.

## Command line

Pass these arguments to the launcher executable for your platform.

| Arguments | Behavior |
| --- | --- |
| `-playmod <mod-id>` | Launch the highest installed version of the mod with its current settings. |
| `-version <version>` | Select a mod version for `-playmod`. |
| `-exec <type>` | Select `Release`, `Debug`, `Fred2`, `Fred2Debug`, `QtFred`, or `QtFredDebug`. `Default` uses Release. |
| `-build <id> -build-version <version>` | Override the engine build. `-build-version` also accepts `NewerStable`, `NewerNightly`, and `NewerRc`. When only a build version is supplied, the ID defaults to `FSO`. |
| `-cmdline "<arguments>"` | Pass additional arguments to the engine. |
| `-tool <tool-id>` | Start an installed development tool. |
| `-traymode` | Start the Desktop launcher in the system tray. |
| `-hardware` or `-software` | Override Desktop rendering. You can also set `KNET_RENDER_MODE` to `hardware` or `software`. |

You can copy a ready-to-use command from the mod's launch options. When launch arguments conflict, system settings take priority over the global command line, followed by the mod's command line. The mod's settings can disable the global command line for that mod.

## Build from source

Desktop and Android use Avalonia 12 and require the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Building in Visual Studio requires [Visual Studio 2026](https://learn.microsoft.com/dotnet/core/porting/versioning-sdk-msbuild-vs) with the .NET desktop development workload for Desktop. Desktop release packages are self-contained. See the [.NET 10 supported operating systems](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md) and [Avalonia platform support](https://docs.avaloniaui.net/docs/supported-platforms).

### Desktop

In Visual Studio, open [Knossos.NET.Desktop.slnf](Knossos.NET.Desktop.slnf). Desktop is the default startup project and the Android project stays unloaded. The Android workload is only needed for Android development.

```sh
dotnet build Knossos.NET.Desktop.slnf
dotnet run --project Knossos.NET.Desktop/Knossos.NET.Desktop.csproj
```

Use **Publish → Folder** in Visual Studio to select a Windows, Linux, or macOS target.

### Android

Install the .NET Android workload and Android SDK tools. In Visual Studio, open [Knossos.NET.slnx](Knossos.NET.slnx) and set `Knossos.NET.Android` as the startup project. Use an emulator or a device visible to ADB for testing.

```sh
dotnet workload install android
dotnet build Knossos.NET.Android/Knossos.NET.Android.csproj -c Release
adb devices -l
```

The signed APK is written under `Knossos.NET.Android/bin/Release/net10.0-android/`. For native build prerequisites, see the [Android native libraries guide](Knossos.NET.Android/natives/README.md).

Avalonia supplies SkiaSharp for both Desktop and Android. Android's SkiaSharp libraries must support [16 KB memory pages](https://developer.android.com/guide/practices/page-sizes).

### Regression checks

```sh
dotnet run --project tests/ModProperties.Checks/ModProperties.Checks.csproj
```

The [headless checks](tests/ModProperties.Checks/README.md) use a disposable library and cover mod workflows and layouts. Append `-- --libraries` to run the focused library and move checks.

## Contributing

- See [AGENTS.md](AGENTS.md) for repository layout and development conventions.
- Use the [Futuristic UI guide](Knossos.NET/Styles/README.md) for launcher views and shared styles.
- [Directory.Packages.props](Directory.Packages.props) tracks shared NuGet dependency versions. [VP.NET](VP.NET/) and [IonKiwi.lz4](IonKiwi.lz4/) are included in the repository.

Knossos.NET is distributed under the [GNU General Public License](LICENSE).
