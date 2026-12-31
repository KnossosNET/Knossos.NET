using Android.Content;
using Android.Content.PM;
using Knossos.NET.Classes.Launcher;

namespace Knossos.NET.Android;

[Activity(Name = ComponentClass, Exported = true, Enabled = false, NoHistory = true, ExcludeFromRecents = true,
    TaskAffinity = "", Theme = "@android:style/Theme.NoDisplay")]
// The shared parser allowlists actions and validates their parameters before dispatch.
[IntentFilter(new[] { Intent.ActionView }, Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = LauncherLink.Scheme)]
public sealed class FsoLinkActivity : Activity
{
    private const string ComponentClass = "com.knossosnet.knossosnet.FsoLinkActivity";

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (Intent?.Action == Intent.ActionView && LauncherLink.TryParse(Intent.DataString, out _))
        {
            using var intent = new Intent(this, typeof(MainActivity));
            intent.SetAction(Intent.ActionView);
            intent.SetData(Intent.Data);
            intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ReorderToFront | ActivityFlags.SingleTop);
            StartActivity(intent);
        }
        Finish();
    }

    internal static Task UpdateRegistrationAsync(bool enabled)
    {
        var context = global::Android.App.Application.Context;
        using var component = new ComponentName(context, ComponentClass);
        var desired = enabled ? ComponentEnabledState.Enabled : ComponentEnabledState.Disabled;
        if (context.PackageManager is { } manager && manager.GetComponentEnabledSetting(component) != desired)
            manager.SetComponentEnabledSetting(component, desired, ComponentEnableOption.DontKillApp);
        return Task.CompletedTask;
    }
}
