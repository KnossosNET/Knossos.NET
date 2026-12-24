# Native touch controls

Knossos.NET packages these prebuilt libraries; its Android project does not compile their C++ source.

The source is `FSO-Android-TC-Launcher/shared/src/main/cpp/touch_controls.cpp` and `touch_text_input.h`.
This revision supports configurable SDL scancodes and mouse buttons, including held mouse buttons
while the joystick steers. It also sends printable overlay keys as SDL text input while text entry is
active. Text dispatch runs on the SDL main thread and skips Ctrl/Alt/GUI shortcuts.

Build: Android NDK 28.2.13676358, minimum API 28, C++17, static C++ runtime, linked against the Fotg SDL3 prebuilts.
The libraries retain both existing NativeBridge JNI namespaces and all 14 entry points. ELF load alignment is 16 KB.

touch_controls.cpp SHA-256: `572BA0CD09BA431E715C304E4433AAF7860B576DFFB6AD27BF12DD68FC81753C`
touch_text_input.h SHA-256: `80E9029F73E48A15903C380163BBD85B28FCACB180472720E25E42B30D76378C`

| ABI | libtouchcontrols.so SHA-256 |
| --- | --- |
| arm64-v8a | `6E7E541EAD5C1D98323EF158A2CDF1626F4F29DFB98E68A022A44ECFDFC21AC1` |
| armeabi-v7a | `9814EF1D7685FD436928016F15372FC7AC922A22EFEF65BE3B76C3139C150672` |
| x86 | `DB605F9C891034A92AB91392A57AC20316ED61E2D851490AD331DF04FCF3DA19` |
| x86_64 | `77E9CF189A65BDF3050510DD68ECA800C90CBD3DE04C0AF95625DE5A14FF6B05` |

To update, rebuild the native library in FSO-Android-TC-Launcher for all four ABIs and copy each
`libtouchcontrols.so` into its matching directory here. The Android csproj packages them through
its existing AndroidNativeLibrary items. Do not copy binaries across ABI directories.

The native SDL regression tests are in the shared C++ `tests` directory. SCPUI on Android also
needs the engine-side text conversion fix; updating this library alone does not replace that fix.

## Custom Vulkan drivers

Android builds can include the libadrenotools loader for ARM64. From the repository root,
clone the dependency and its submodules into the optional native source directory.

```sh
git clone --recurse-submodules https://github.com/bylaws/libadrenotools.git Knossos.NET.Android/natives/3rdparty/libadrenotools
```

Install CMake 3.22.1 and NDK 28.2.13676358 through the Android SDK Manager. The Android
project builds and packages the loader and its hooks. An existing checkout can be used
with `-p:AdrenotoolsDirectory=/path/to/libadrenotools`. Use `-p:AndroidSdkDirectory=...`
if the build resolves a different SDK, or `-p:VulkanAndroidNdkDirectory=...` to select
an installed NDK. Builds without the checkout use the system Vulkan driver.
