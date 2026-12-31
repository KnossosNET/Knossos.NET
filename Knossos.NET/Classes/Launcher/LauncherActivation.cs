using System;
using System.Threading;
using System.Threading.Tasks;
using Knossos.NET.Classes.Settings;
using Knossos.NET.Views;

namespace Knossos.NET.Classes.Launcher;

internal static class LauncherActivation
{
    private static readonly SemaphoreSlim registration = new(1);

    internal static Func<bool, Task>? RegisterLinkHandler { get; set; }
    internal static bool SingleInstanceAvailable { get; set; }
    internal static bool LinkHandlingEnabled => SingleInstanceAvailable && !CustomLauncher.IsCustomMode
        && Knossos.globalSettings.singleInstance && Knossos.globalSettings.openFsoLinks;

    internal static async Task UpdateRegistrationAsync(bool notifyOnFailure = false)
    {
        if (RegisterLinkHandler is not { } register) return;
        await registration.WaitAsync();
        try
        {
            await register(LinkHandlingEnabled);
        }
        catch (Exception ex)
        {
            Log.Add(Log.LogSeverity.Warning, nameof(UpdateRegistrationAsync), ex);
            if (notifyOnFailure)
                MessageBox.Notify(KnUtils.GetActiveWindow(), ex.Message, "Unable to update fso:// registration");
        }
        finally
        {
            registration.Release();
        }
    }

}
