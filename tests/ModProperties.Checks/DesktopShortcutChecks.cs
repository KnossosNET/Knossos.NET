using Knossos.NET.Classes.ModProperties;
using Knossos.NET.Classes.Mods;
using SkiaSharp;
using System.Buffers.Binary;
using WindowsShortcutFactory;

static partial class Program
{
    static void DesktopShortcutChecks(string output)
    {
        var tile = Path.Combine(output, "shortcut-tile.png");
        using (var image = new SKBitmap(480, 240))
        {
            using var canvas = new SKCanvas(image);
            canvas.Clear(SKColors.Red);
            using var paint = new SKPaint { Color = SKColors.Lime };
            canvas.DrawRect(120, 0, 240, 240, paint);
            paint.Color = SKColors.Blue;
            canvas.DrawRect(120, 0, 24, 240, paint);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(tile, data.ToArray());
        }
        var artwork = new ModArtwork(output, Path.GetFileName(tile));
        byte[]? LoadIcon(Func<Avalonia.Media.Imaging.Bitmap, byte[]> encode)
            => ModShortcutIcon.CreateAsync(artwork, encode).GetAwaiter().GetResult();

        using var icon = SKBitmap.Decode(LoadIcon(bitmap => ModShortcutIcon.RenderPng(bitmap, 256))!);
        Check(icon.Width == 256 && icon.Height == 256 && icon.GetPixel(0, 0).Alpha == 0 &&
            icon.GetPixel(37, 37).Alpha is > 0 and < 255 &&
            icon.GetPixel(128, 128) == SKColors.Lime && icon.GetPixel(8, 128) == SKColors.Blue &&
            icon.GetPixel(248, 128) == SKColors.Lime,
            "shortcut artwork uses the largest centered circle, with transparent corners and no stretching");

        var ico = LoadIcon(ModShortcutIcon.EncodeIco)!;
        Check(BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(2)) == 1 && ico[4] == 6,
            "Windows shortcut icon contains six sizes");
        var largeEntry = ico.AsSpan(6 + 5 * 16, 16);
        using var largeIcon = SKBitmap.Decode(ico.AsSpan(
            BinaryPrimitives.ReadInt32LittleEndian(largeEntry[12..]), BinaryPrimitives.ReadInt32LittleEndian(largeEntry[8..])).ToArray());
        Check(largeEntry[0] == 0 && largeIcon.Width == 256 && largeIcon.GetPixel(0, 0).Alpha == 0,
            "the Windows ICO includes a transparent 256px image");
        if (OperatingSystem.IsWindows())
        {
            var iconPath = Path.Combine(output, "shortcut-tile.ico");
            var linkPath = Path.Combine(output, "test-mod.lnk");
            File.WriteAllBytes(iconPath, ico);
            const string arguments = "-playmod mod-id -version 1.0.0 -exec Debug";
            Knossos.NET.KnUtils.SaveWindowsShortcut(linkPath, "Test Mod", Environment.ProcessPath!, arguments, iconPath);
            using var link = WindowsShortcut.Load(linkPath);
            Check(link.IconLocation == iconPath && link.Arguments == arguments,
                "Windows saves the custom icon path and game arguments in the actual shell link");
        }

        var icns = LoadIcon(ModShortcutIcon.EncodeIcns)!;
        Check(icns.AsSpan(0, 4).SequenceEqual("icns"u8) && BinaryPrimitives.ReadInt32BigEndian(icns.AsSpan(4)) == icns.Length &&
            icns.AsSpan(8, 4).SequenceEqual("icp5"u8), "macOS shortcut icon uses an ICNS container");
        Check(ModShortcutIcon.CreateAsync(new ModArtwork(output, "missing-tile.png"), ModShortcutIcon.EncodeIco).GetAwaiter().GetResult() == null,
            "missing tile artwork allows use of the default shortcut icon");

        var executable = "/home/user's folder/Knossos 100%.AppImage";
        var extra = """-start_mission "A mission.fs2" -arg $value `literal` \folder\""";
        var command = LaunchCommandLine.Quote(executable, false) + " " +
            LaunchCommandLine.QuickArguments("my-mod", "1.0.0", "Debug", extra, false) + " \"\" path\\ with\\ spaces";
        var argv = LaunchCommandLine.SplitUnixCommand(command);
        Check(argv.SequenceEqual(new[] { executable, "-playmod", "my-mod", "-version", "1.0.0", "-exec", "Debug", "-cmdline", extra, "", "path with spaces" }),
            "Unix shortcuts read the editable command with quotes, escaped spaces, empty arguments and literal shell punctuation");

        var desktop = ModDesktopShortcut.BuildDesktopEntry("Mod & name\nVersion", argv, "/home/user's folder/icon.png");
        Check(desktop.Contains("Name=Mod & name\\nVersion\n", StringComparison.Ordinal) &&
            desktop.Contains("Exec=\"/home/user's folder/Knossos 100%%.AppImage\" \"-playmod\"", StringComparison.Ordinal) &&
            desktop.Contains("""-start_mission \\"A mission.fs2\\" -arg \\$value""", StringComparison.Ordinal) &&
            desktop.Contains("Icon=/home/user's folder/icon.png\n", StringComparison.Ordinal),
            "Linux shortcuts encode desktop values and quote Exec arguments independently");
        var script = ModDesktopShortcut.BuildMacLauncher(argv);
        Check(script.StartsWith("#!/bin/sh\nexec ", StringComparison.Ordinal) &&
            LaunchCommandLine.SplitUnixCommand(script["#!/bin/sh\nexec ".Length..]).SequenceEqual(argv),
            "the macOS launcher passes the same arguments as literal shell words");
        var plist = ModDesktopShortcut.BuildAppPlist("Mod & friends", "net.knossos.shortcut.test", customIcon: true);
        Check(plist.Root!.Element("dict")!.Elements("string").Select(value => value.Value)
            .SequenceEqual(new[] { "Mod & friends", "net.knossos.shortcut.test", "launch", "APPL", "1", "Mod.icns" }),
            "the macOS plist names the launcher and custom icon and preserves XML punctuation");
    }
}
