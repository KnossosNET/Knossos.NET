using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Knossos.NET.Launcher;

internal static class DesktopFsoLinkRegistration
{
    private const string WindowsKey = @"Software\Classes\fso";
    private const string WindowsOwner = "Knossos.NET profile";
    private const string DesktopFile = "io.github.knossosnet.Knossos_NET.fso.desktop";
    private const string MimeType = "x-scheme-handler/fso";

    internal static Task UpdateAsync(bool enabled, string profile) => Task.Run(async () =>
    {
        if (OperatingSystem.IsWindows())
            UpdateWindows(enabled, profile);
        else if (OperatingSystem.IsLinux())
            await UpdateLinuxAsync(enabled, profile).ConfigureAwait(false);
        else if (OperatingSystem.IsMacOS() && enabled)
            RegisterMacBundle();
    });

    [SupportedOSPlatform("windows")]
    private static void UpdateWindows(bool enabled, string profile)
    {
        using var key = Registry.CurrentUser.OpenSubKey(WindowsKey);
        var owner = key?.GetValue(WindowsOwner) as string;
        if (!enabled)
        {
            if (owner == profile)
            {
                Registry.CurrentUser.DeleteSubKeyTree(WindowsKey, throwOnMissingSubKey: false);
                NotifyWindowsAssociationChanged();
            }
            return;
        }

        if (key != null && owner == null)
            throw new InvalidOperationException("Another application has registered fso:// for this Windows user.");

        var command = $"\"{GetExecutable()}\" --fso-link \"%1\"";
        using var existing = key?.OpenSubKey(@"shell\open\command");
        if (owner == profile && existing?.GetValue(null) as string == command) return;

        using var scheme = Registry.CurrentUser.CreateSubKey(WindowsKey);
        scheme.SetValue(null, "URL:FreeSpace Open Mod Link");
        scheme.SetValue("URL Protocol", "");
        scheme.SetValue(WindowsOwner, profile);
        using var open = scheme.CreateSubKey(@"shell\open\command");
        open.SetValue(null, command);
        NotifyWindowsAssociationChanged();
    }

    private static async Task UpdateLinuxAsync(bool enabled, string profile)
    {
        var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (dataHome == null || !Path.IsPathFullyQualified(dataHome))
            dataHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");

        var file = Path.Combine(dataHome, "applications", DesktopFile);
        var oldEntry = File.Exists(file) ? await File.ReadAllTextAsync(file).ConfigureAwait(false) : null;
        var owner = "X-Knossos-Profile=" + profile;
        if (!enabled)
        {
            if (oldEntry?.Contains("\n" + owner + "\n", StringComparison.Ordinal) == true)
                File.Delete(file);
            return;
        }

        var executable = Environment.GetEnvironmentVariable("APPIMAGE");
        if (string.IsNullOrEmpty(executable)) executable = GetExecutable();

        var entry = string.Join('\n', "[Desktop Entry]", "Type=Application", "Name=Knossos.NET",
            "NoDisplay=true", $"Exec={EscapeDesktopExec(executable)} --fso-link %u", $"MimeType={MimeType};", owner, "");
        if (oldEntry != entry)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporaryFile = $"{file}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllTextAsync(temporaryFile, entry).ConfigureAwait(false);
                File.Move(temporaryFile, file, overwrite: true);
            }
            finally
            {
                File.Delete(temporaryFile);
            }
        }

        if (oldEntry == null)
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo("xdg-mime")
                {
                    UseShellExecute = false,
                    ArgumentList = { "default", DesktopFile, MimeType }
                }) ?? throw new InvalidOperationException("Could not run xdg-mime.");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                if (process.ExitCode != 0)
                    throw new InvalidOperationException("xdg-mime could not register the fso:// handler.");
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 2)
            {
                // The desktop entry itself advertises the association on systems without xdg-utils.
            }
            catch
            {
                File.Delete(file);
                throw;
            }
        }
    }

    private static string EscapeDesktopExec(string executable)
    {
        if (executable.Contains('\n') || executable.Contains('\r'))
            throw new InvalidOperationException("The launcher path contains a line break.");

        // Exec quoting is applied after the desktop file's string escaping.
        var argument = executable.Replace("\\", "\\\\").Replace("\"", "\\\"")
            .Replace("`", "\\`").Replace("$", "\\$").Replace("%", "%%");
        return "\"" + argument.Replace("\\", "\\\\") + "\"";
    }

    private static void RegisterMacBundle()
    {
        var executableDirectory = Path.GetDirectoryName(GetExecutable())!;
        var contents = Directory.GetParent(executableDirectory);
        var bundle = contents?.Parent;
        if (Path.GetFileName(executableDirectory) != "MacOS" || contents?.Name != "Contents"
            || bundle == null || !bundle.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
            return;

        var bytes = Encoding.UTF8.GetBytes(bundle.FullName);
        var url = CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, bytes, bytes.Length, 1);
        if (url == IntPtr.Zero) throw new InvalidOperationException("Could not locate the Knossos.NET app bundle.");
        try
        {
            var status = LSRegisterURL(url, 1);
            if (status != 0)
                throw new InvalidOperationException($"Launch Services could not register Knossos.NET ({status}).");
        }
        finally
        {
            CFRelease(url);
        }
    }

    private static string GetExecutable() => Environment.ProcessPath
        ?? throw new InvalidOperationException("Could not locate the running Knossos.NET executable.");

    private static void NotifyWindowsAssociationChanged() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern IntPtr CFURLCreateFromFileSystemRepresentation(IntPtr allocator, byte[] buffer, nint length, byte isDirectory);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(IntPtr reference);

    [DllImport("/System/Library/Frameworks/CoreServices.framework/CoreServices")]
    private static extern int LSRegisterURL(IntPtr url, byte update);
}
