using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Knossos.NET.Classes.ModProperties;

internal static class ModDesktopShortcut
{
    private const UnixFileMode LauncherMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
        UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    internal static async Task<string> CreateAsync(string title, string command, ModArtwork? artwork)
    {
        if (command.Contains('\0')) throw new ArgumentException("The Quick Launch command contains an invalid character.");
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrEmpty(desktop)) throw new IOException("The desktop folder could not be found.");
        Directory.CreateDirectory(desktop);

        var invalidChars = Path.GetInvalidFileNameChars();
        var name = string.Concat(title.Select(c => invalidChars.Contains(c) || char.IsControl(c) || c == ':' ? '_' : c)).Trim(' ', '.');
        if (name.Length == 0) name = "KnossosNET";
        var path = Path.Combine(desktop, name);
        if (OperatingSystem.IsWindows())
        {
            var (executable, arguments) = LaunchCommandLine.SplitCommand(command);
            if (executable.Length == 0) throw new ArgumentException("Enter a launcher command first.");
            var icon = await ModShortcutIcon.CreateAsync(artwork, ModShortcutIcon.EncodeIco);
            path += ".lnk";
            KnUtils.SaveWindowsShortcut(path, title, executable, arguments, SaveIcon(icon, ".ico"));
            return path;
        }

        var argv = LaunchCommandLine.SplitUnixCommand(command);
        if (argv.Count == 0 || argv[0].Length == 0) throw new ArgumentException("Enter a launcher command first.");
        if (OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid())
        {
            var icon = await ModShortcutIcon.CreateAsync(artwork, bitmap => ModShortcutIcon.RenderPng(bitmap, 256));
            path += ".desktop";
            SaveDesktopEntry(path, BuildDesktopEntry(title, argv, SaveIcon(icon, ".png")));
            return path;
        }
        if (OperatingSystem.IsMacOS())
        {
            var icon = await ModShortcutIcon.CreateAsync(artwork, ModShortcutIcon.EncodeIcns);
            return SaveAppBundle(path, name, argv, icon);
        }
        throw new PlatformNotSupportedException("Desktop shortcuts are unavailable on this platform.");
    }

    private static string? SaveIcon(byte[]? icon, string extension)
    {
        if (icon == null) return null;
        // Give updated artwork a new path so the shell can pick up the changed icon.
        var folder = Path.Combine(KnUtils.GetKnossosDataFolderPath(), "shortcut-icons");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Convert.ToHexString(SHA256.HashData(icon)) + extension);
        if (!File.Exists(path))
        {
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, icon);
                File.Move(temporary, path, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
        return path;
    }

    internal static string BuildDesktopEntry(string title, IReadOnlyList<string> argv, string? icon)
    {
        var exec = string.Join(" ", argv.Select(DesktopExecArgument));
        return "[Desktop Entry]\n" +
            "Type=Application\n" +
            "Name=" + DesktopValue(title) + "\n" +
            "Exec=" + DesktopValue(exec) + "\n" +
            "Icon=" + DesktopValue(icon ?? "applications-games") + "\n" +
            "Terminal=false\n";
    }

    // Exec quoting happens before the escaping used for desktop entry values.
    private static string DesktopExecArgument(string argument)
        => "\"" + argument.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$").Replace("`", "\\`").Replace("%", "%%") + "\"";

    private static string DesktopValue(string value)
        => value.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");

    [SupportedOSPlatform("linux")]
    private static void SaveDesktopEntry(string path, string entry)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, ".knossos-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temporary, entry);
            File.SetUnixFileMode(temporary, LauncherMode);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    [SupportedOSPlatform("macos")]
    private static string SaveAppBundle(string path, string name, IReadOnlyList<string> argv, byte[]? icon)
    {
        var id = Guid.NewGuid().ToString("N");
        var staging = Path.Combine(Path.GetDirectoryName(path)!, ".knossos-" + id);
        try
        {
            var contents = Path.Combine(staging, "Contents");
            var executables = Path.Combine(contents, "MacOS");
            Directory.CreateDirectory(executables);
            var launcher = Path.Combine(executables, "launch");
            File.WriteAllText(launcher, BuildMacLauncher(argv));
            File.SetUnixFileMode(launcher, LauncherMode);
            if (icon != null)
            {
                var resources = Path.Combine(contents, "Resources");
                Directory.CreateDirectory(resources);
                File.WriteAllBytes(Path.Combine(resources, "Mod.icns"), icon);
            }
            BuildAppPlist(name, "net.knossos.shortcut." + id, icon != null).Save(Path.Combine(contents, "Info.plist"));

            // A bundle is a directory. Leave any existing app with the same name intact.
            var destination = path + ".app";
            for (var suffix = 2; Path.Exists(destination); suffix++) destination = path + " " + suffix + ".app";
            Directory.Move(staging, destination);
            return destination;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    internal static string BuildMacLauncher(IReadOnlyList<string> argv)
        => "#!/bin/sh\nexec " + string.Join(" ", argv.Select(value => LaunchCommandLine.Quote(value, windows: false, always: true))) + "\n";

    internal static XDocument BuildAppPlist(string name, string id, bool customIcon)
    {
        var properties = new XElement("dict",
            new XElement("key", "CFBundleName"), new XElement("string", name),
            new XElement("key", "CFBundleIdentifier"), new XElement("string", id),
            new XElement("key", "CFBundleExecutable"), new XElement("string", "launch"),
            new XElement("key", "CFBundlePackageType"), new XElement("string", "APPL"),
            new XElement("key", "CFBundleVersion"), new XElement("string", "1"),
            new XElement("key", "LSUIElement"), new XElement("true"));
        if (customIcon) properties.Add(new XElement("key", "CFBundleIconFile"), new XElement("string", "Mod.icns"));
        return new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist", new XAttribute("version", "1.0"), properties));
    }
}
