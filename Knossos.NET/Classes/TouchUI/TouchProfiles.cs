using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Knossos.NET.Classes.TouchUI;

internal sealed record TouchProfileChoice(string? Id, string Name, string? Path = null);
internal sealed record TouchPackage(string Name, string Path);

internal static class TouchProfiles
{
    internal const string BuiltIn = "default";
    internal const string ModProvided = "mod";
    internal const string FileName = "touch-ui.json";
    private const string DlcPrefix = "dlc:";
    // The normalized layout travels in the Android activity intent alongside the engine arguments.
    private const int MaximumBytes = 96 * 1024;
    private static string ProfilesFolder => Path.Combine(KnUtils.GetKnossosDataFolderPath(), "touch-profiles");

    internal static string? GetLaunchJson(Mod mod, IEnumerable<Mod>? launchMods = null)
    {
        var id = Knossos.globalSettings.GetTouchProfile(mod.id);
        if (id == BuiltIn) return null;
        if (id != null && IsDlcChoice(id))
        {
            var dlc = GetEnabledDlc(mod, id);
            return dlc != null && (launchMods == null || launchMods.Contains(dlc)) && ReadModLayout(dlc) is { } dlcLayout
                ? Serialize(dlcLayout, false) : null;
        }
        if (id != null && id != ModProvided && TryRead(GetUserPath(id)) is { } userLayout)
            return Serialize(userLayout, false);
        return ReadModLayout(mod) is { } modLayout ? Serialize(modLayout, false) : null;
    }

    internal static TouchLayout? ReadModLayout(Mod mod) =>
        FindLayout(mod)?.Layout;

    private static (string Path, TouchLayout Layout)? FindLayout(Mod mod)
    {
        foreach (var path in FindModFiles(mod))
            if (TryRead(path) is { } layout) return (path, layout);
        return null;
    }

    internal static bool IsDlcChoice(string? id) => id?.StartsWith(DlcPrefix, StringComparison.Ordinal) == true;

    private static Mod? GetEnabledDlc(Mod mod, string id) =>
        DeveloperDlc.GetEnabledForLaunch(mod).FirstOrDefault(dlc => dlc.id == id[DlcPrefix.Length..]);

    internal static void ResetDlcChoice(Mod mod, string dlcId) =>
        Knossos.globalSettings.ReplaceTouchProfile(mod.id, DlcPrefix + dlcId, BuiltIn);

    internal static bool TryUseChoice(Mod mod, TouchProfileChoice choice)
    {
        if (choice.Id is { } id && IsDlcChoice(id) &&
            (GetEnabledDlc(mod, id) is not { } dlc || ReadModLayout(dlc) == null)) return false;
        return Knossos.globalSettings.TrySetTouchProfile(mod.id, choice.Id);
    }

    internal static IReadOnlyList<TouchProfileChoice> GetChoices(Mod mod)
    {
        var choices = new List<TouchProfileChoice>
        {
            new(null, "Automatic (mod or default)"),
            new(BuiltIn, "Built-in default")
        };
        if (FindLayout(mod) is { } modLayout) choices.Add(new(ModProvided, "Mod layout", modLayout.Path));
        foreach (var dlc in DeveloperDlc.GetEnabledForLaunch(mod).OrderBy(dlc => dlc.title, StringComparer.CurrentCultureIgnoreCase))
            if (FindLayout(dlc) is { } layout) choices.Add(new(DlcPrefix + dlc.id, $"DLC · {dlc.title}", layout.Path));
        try
        {
            if (!Directory.Exists(ProfilesFolder)) return choices;
            var userChoices = new List<TouchProfileChoice>();
            foreach (var path in Directory.EnumerateFiles(ProfilesFolder, "*.json"))
            {
                var id = Path.GetFileNameWithoutExtension(path);
                if (Guid.TryParseExact(id, "N", out _) && TryRead(path) is { } layout)
                    userChoices.Add(new(id, layout.ProfileName ?? id, path));
            }
            choices.AddRange(userChoices.OrderBy(choice => choice.Name, StringComparer.CurrentCultureIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Add(Log.LogSeverity.Warning, nameof(TouchProfiles), ex);
        }
        return choices;
    }

    internal static TouchLayout ReadChoice(Mod mod, TouchProfileChoice choice) =>
        (choice.Id == null ? ReadModLayout(mod) : TryRead(choice.Path)) ?? TouchLayout.CreateDefault();

    internal static string SaveUserLayout(string? id, string name, TouchLayout layout)
    {
        name = name.Trim();
        if (name.Length is 0 or > 80) throw new IOException("Enter a profile name between 1 and 80 characters.");
        id ??= Guid.NewGuid().ToString("N");
        var path = GetUserPath(id) ?? throw new IOException("Invalid profile ID.");
        layout.ProfileName = name;
        WriteLayout(path, layout);
        return id;
    }

    internal static IReadOnlyList<TouchPackage> GetPackages(Mod mod) => mod.packages
        .Where(package => package.isEnabled && package.status == "required" && !package.isVp)
        .Select(package => (package.name, Root: PackageRoot(mod, package)))
        .Where(package => package.Root != null)
        .Select(package => new TouchPackage(package.name, LayoutPath(package.Root!)))
        .OrderBy(package => package.Name, StringComparer.Ordinal).ToArray();

    internal static string[] FindModFiles(Mod mod)
    {
        if (string.IsNullOrWhiteSpace(mod.fullPath)) return [];
        var packageRoots = mod.packages.Where(package => package.isEnabled && !package.isVp)
            .OrderBy(package => package.name, StringComparer.Ordinal)
            .Select(package => PackageRoot(mod, package)).OfType<string>();
        var roots = mod.devMode ? packageRoots.Append(mod.fullPath) : new[] { mod.fullPath }.Concat(packageRoots);
        return roots.SelectMany(root => new[] { LayoutPath(root), Path.Combine(root, "data", "launcher", "touch_ui.json") })
            .Distinct(Knossos.LibraryPathComparer).Where(File.Exists).ToArray();
    }

    internal static bool IsSameFile(string? first, string? second) =>
        first != null && second != null && Knossos.LibraryPathComparer.Equals(Path.GetFullPath(first), Path.GetFullPath(second));

    internal static void SaveModLayout(Mod mod, TouchPackage target, string? moveFrom, TouchLayout layout)
    {
        if (!GetPackages(mod).Contains(target)) throw new IOException("Choose an enabled required package that is stored as loose files.");
        var otherFiles = FindModFiles(mod).Where(path => !IsSameFile(path, target.Path)).ToArray();
        if (otherFiles.Length > 1 || (otherFiles.Length == 1 && !IsSameFile(otherFiles[0], moveFrom)))
            throw new IOException("This mod has another TouchUI file. Resolve the duplicate layout before saving.");
        layout.ProfileName = null;
        var replacing = File.Exists(target.Path);
        if (replacing && otherFiles.Length > 0)
            throw new IOException("The destination and another folder both contain a TouchUI file.");
        WriteLayout(target.Path, layout);
        if (otherFiles.Length == 0) return;
        try
        {
            File.Delete(otherFiles[0]);
        }
        catch
        {
            File.Delete(target.Path);
            throw;
        }
    }

    private static string? PackageRoot(Mod mod, ModPackage package)
    {
        if (string.IsNullOrWhiteSpace(mod.fullPath) || string.IsNullOrWhiteSpace(package.folder) ||
            !KnUtils.IsSubPath(mod.fullPath, package.folder))
            return null;
        return Path.GetFullPath(Path.Combine(mod.fullPath, package.folder));
    }

    private static string LayoutPath(string root) => Path.Combine(root, "data", "launcher", FileName);

    private static string? GetUserPath(string id) => Guid.TryParseExact(id, "N", out var guid)
        ? Path.Combine(ProfilesFolder, guid.ToString("N") + ".json") : null;

    private static TouchLayout? TryRead(string? path)
    {
        if (path == null || !File.Exists(path)) return null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > MaximumBytes) throw new IOException("The TouchUI layout is too large.");
            using var reader = new StreamReader(stream);
            var layout = TouchLayout.Parse(reader.ReadToEnd());
            Serialize(layout, false);
            return layout;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Add(Log.LogSeverity.Warning, nameof(TouchProfiles), $"Could not load {path}. {ex.Message}");
            return null;
        }
    }

    private static string Serialize(TouchLayout layout, bool indented)
    {
        var json = layout.ToJson(indented);
        if (Encoding.UTF8.GetByteCount(json) > MaximumBytes) throw new IOException("The TouchUI layout is too large.");
        return json;
    }

    private static void WriteLayout(string path, TouchLayout layout)
    {
        var json = Serialize(layout, true);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicTextFile.Write(path, json);
    }
}
