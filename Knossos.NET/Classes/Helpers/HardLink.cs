using System;
using System.Runtime.InteropServices;


namespace Knossos.NET.Classes.Helpers
{
    /// <summary>
    /// Helper class to create file Hardlinks in Windows, Linux and MacOS
    /// </summary>
    public static class HardLink
    {
        /// <summary>
        /// Creates a file HardLink
        /// Cross-Platform
        /// Note: It only works with files, not folders
        /// </summary>
        /// <param name="origin"></param>
        /// <param name="destination"></param>
        /// <returns>true if successfull, false otherwise</returns>
        public static bool CreateFileLink(string origin, string destination) => CreateFileLink(origin, destination, logFailure: true);

        internal static bool CreateFileLink(string origin, string destination, bool logFailure)
        {
            try
            {
                bool linked;
                if (OperatingSystem.IsWindows())
                    linked = CreateHardLinkWindows(destination, origin);
                else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsAndroid())
                    linked = CreateHardLinkUnix(origin, destination) == 0;
                else return false;

                if (!linked && logFailure)
                    Log.Add(Log.LogSeverity.Warning, nameof(HardLink), $"Could not link '{origin}' to '{destination}' (error {Marshal.GetLastPInvokeError()}).");
                return linked;
            }
            catch (Exception ex)
            {
                if (logFailure) Log.Add(Log.LogSeverity.Warning, nameof(HardLink), ex);
                return false;
            }
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateHardLink", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLinkWindows(string dest, string org, int flags = 0);

        [DllImport("libc", EntryPoint = "link", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern int CreateHardLinkUnix(string org, string dest);
    }
}
