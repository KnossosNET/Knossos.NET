using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Knossos.NET.ViewModels;

namespace Knossos.NET.Android;

/// <summary>Runs launcher tasks in the foreground. All lifecycle and task activity callbacks run on the main thread.</summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeDataSync)]
public sealed class LauncherTaskService : Service
{
    private const string ChannelId = "launcher_tasks";
    private const int NotificationId = 2017;
    private static LauncherTaskService? current;
    private static bool startRequested;
    private static bool timedOut;
    private PowerManager.WakeLock? wakeLock;

    internal static void Update(bool active, bool launcherVisible)
    {
        // Visible work can request a new session. Android still enforces the dataSync budget.
        if (launcherVisible) timedOut = false;
        if (!active)
        {
            current?.Stop();
            return;
        }
        if (startRequested || timedOut) return;

        try
        {
            var context = Application.Context;
            using var intent = new Intent(context, typeof(LauncherTaskService));
            context.StartForegroundService(intent);
            startRequested = true;
        }
        catch (Exception error)
        {
            // Android may reject the request when an automatic task starts in the background.
            // MainActivity retries when the launcher becomes visible again.
            Log.Add(Log.LogSeverity.Warning, nameof(LauncherTaskService), error);
        }
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        current = this;
        try
        {
            using var manager = (NotificationManager)GetSystemService(NotificationService)!;
            using var channel = new NotificationChannel(ChannelId, "Launcher tasks", NotificationImportance.Low);
            manager.CreateNotificationChannel(channel);

            using var openLauncher = new Intent(this, typeof(MainActivity));
            openLauncher.AddFlags(ActivityFlags.ClearTop | ActivityFlags.SingleTop);
            using var pendingIntent = PendingIntent.GetActivity(this, 0, openLauncher, PendingIntentFlags.Immutable);
            using var builder = new Notification.Builder(this, ChannelId);
            using var notification = builder
                .SetSmallIcon(global::Android.Resource.Drawable.StatSysDownload)
                .SetContentTitle("Knossos.NET tasks are running")
                .SetContentText("Open Knossos.NET to view progress or cancel a task.")
                .SetContentIntent(pendingIntent)
                .SetOngoing(true)
                .Build();

            // A start request still has to publish its notification if work finished in transit.
            if (OperatingSystem.IsAndroidVersionAtLeast(29))
                StartForeground(NotificationId, notification, ForegroundService.TypeDataSync);
            else
                StartForeground(NotificationId, notification);

            // A sticky restart can reach a new process with no pending work to resume.
            if (TaskViewModel.Instance?.HasBackgroundWork == true)
            {
                // Foreground services do not keep the CPU awake. The launcher uses its own
                // HTTP and file workers, including extraction and compression with the display off.
                using var power = (PowerManager)GetSystemService(PowerService)!;
                wakeLock ??= power.NewWakeLock(WakeLockFlags.Partial, "Knossos.NET:LauncherTasks");
                if (wakeLock?.IsHeld == false)
                    wakeLock.Acquire((long)TimeSpan.FromHours(6).TotalMilliseconds);
                startRequested = true;
                return StartCommandResult.Sticky;
            }
            else
            {
                Stop();
            }
        }
        catch (Exception error)
        {
            Log.Add(Log.LogSeverity.Error, nameof(LauncherTaskService), error);
            Stop();
        }
        return StartCommandResult.NotSticky;
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override void OnTimeout(int startId, ForegroundService fgsType)
    {
        timedOut = true;
        Stop();
        var tasks = TaskViewModel.Instance;
        tasks?.CancelAllRunningTasks();
        tasks?.AddMessageTask("Android ended the background session at its time limit. Start the interrupted tasks again from Knossos.NET.");
    }

    public override void OnDestroy()
    {
        ReleaseWakeLock();
        ClearCurrentService();
        base.OnDestroy();
    }

    private void Stop()
    {
        ClearCurrentService();
        ReleaseWakeLock();
        StopForeground(StopForegroundFlags.Remove);
        StopSelf();
    }

    private void ClearCurrentService()
    {
        if (!ReferenceEquals(current, this)) return;
        current = null;
        startRequested = false;
    }

    private void ReleaseWakeLock()
    {
        if (wakeLock == null) return;
        if (wakeLock.IsHeld) wakeLock.Release();
        wakeLock.Dispose();
        wakeLock = null;
    }
}
