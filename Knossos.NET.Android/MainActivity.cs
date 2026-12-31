using Android.Content;
using Android.Content.PM;
using Android.Views;
using AndroidX.Core.Content;
using AndroidX.Core.View;
using Avalonia.Android;
using Avalonia.Threading;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.Launcher;
using Knossos.NET.ViewModels;
using Knossos.NET.Views;
using AndroidNet = global::Android.Net;

namespace Knossos.NET.Android;

[Activity(
    Label = "Knossos.NET",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@drawable/icon",
    Exported = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.Orientation
        | ConfigChanges.ScreenSize
        | ConfigChanges.UiMode,
    ScreenOrientation = ScreenOrientation.SensorLandscape)]
[IntentFilter(new[] { Intent.ActionMain }, Categories = new[] { Intent.CategoryLauncher, "com.oculus.intent.category.2D" })]
public class MainActivity : AvaloniaMainActivity
{
    private const string ApkMimeType = "application/vnd.android.package-archive";
    private const int TaskNotificationPermissionRequest = 2017;
    private const string TaskNotificationPermissionAsked = "TaskNotificationPermissionAsked";
    private static string? pendingApkInstallPath;
    private bool resumed;

    public static MainActivity? Instance { get; private set; }

    private void hideSystemUI()
    {
        WindowCompat.SetDecorFitsSystemWindows(Window, false);

        var windowInsetsController = WindowCompat.GetInsetsController(Window, Window?.DecorView);

        if (windowInsetsController != null)
        {
            // Hide both navigation and status bars
            windowInsetsController.Hide(WindowInsetsCompat.Type.SystemBars());

            // Or only navigation bars:
            //windowInsetsController.Hide(WindowInsetsCompat.Type.NavigationBars());

            // Set behavior to show bars temporarily on swipe
            windowInsetsController.SystemBarsBehavior = WindowInsetsControllerCompat.BehaviorShowTransientBarsBySwipe;
        }
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if(hasFocus)
            hideSystemUI();
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        LauncherActivation.SingleInstanceAvailable = true;
        LauncherActivation.RegisterLinkHandler = FsoLinkActivity.UpdateRegistrationAsync;
        AndroidHelper.UpdateTaskActivity = UpdateTaskActivity;
        //Window?.AddFlags(WindowManagerFlags.Fullscreen);

        Instance = this;
        AndroidHelper.ShareTextAsyncFunc = ShareTextFileAndroidAsync;
        AndroidHelper.ShareFileAsyncFunc = OpenFileExternalApp;
        AndroidHelper.OpenUrlAsyncFunc = OpenExternalURLAsync;
        AndroidHelper.InstallApkAsyncFunc = InstallApkAndroidAsync;
        base.OnCreate(savedInstanceState);
        if (savedInstanceState == null) ReceiveLauncherLink(Intent);
        hideSystemUI();
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        ReceiveLauncherLink(intent);
    }

    private static void ReceiveLauncherLink(Intent? intent)
    {
        if (intent?.Action == Intent.ActionView && intent.DataString is { } link)
            App.PostLauncherActivation(link);
    }

    protected override void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
        base.OnDestroy();
    }

    protected override void OnResume()
    {
        base.OnResume();
        LauncherTaskService.Update(TaskViewModel.Instance?.HasBackgroundWork == true, launcherVisible: true);
        hideSystemUI();

        if (pendingApkInstallPath != null && PackageManager?.CanRequestPackageInstalls() == true)
        {
            var apkPath = pendingApkInstallPath;
            pendingApkInstallPath = null;
            OpenPackageInstaller(apkPath);
        }
    }

    protected override void OnPostResume()
    {
        base.OnPostResume();
        resumed = true;
        if (TaskViewModel.Instance?.HasBackgroundWork == true)
            RequestTaskNotifications();
    }

    protected override void OnPause()
    {
        resumed = false;
        base.OnPause();
    }

    private static void UpdateTaskActivity(bool active)
    {
        LauncherTaskService.Update(active, launcherVisible: Instance?.resumed == true);
        if (active) Instance?.RequestTaskNotifications();
    }

    private void RequestTaskNotifications()
    {
        if (!resumed || !OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        const string permission = global::Android.Manifest.Permission.PostNotifications;
        if (CheckSelfPermission(permission) == Permission.Granted) return;

        try
        {
            using var preferences = GetPreferences(FileCreationMode.Private);
            if (preferences == null || preferences.GetBoolean(TaskNotificationPermissionAsked, false)) return;
            RequestPermissions(new[] { permission }, TaskNotificationPermissionRequest);
            using var editor = preferences.Edit();
            editor?.PutBoolean(TaskNotificationPermissionAsked, true);
            editor?.Apply();
        }
        catch (Exception error)
        {
            Log.Add(Log.LogSeverity.Warning, nameof(RequestTaskNotifications), error);
        }
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == TaskNotificationPermissionRequest && grantResults is [Permission.Denied])
        {
            MessageBox.Notify(null, "Tasks can still run in the background. To show download notifications, open Settings > Apps > Knossos.NET > Notifications.", "Task notifications");
        }
    }

    private static async Task InstallApkAndroidAsync(string fullPath)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!System.IO.File.Exists(fullPath) || Instance == null)
                return;

            try
            {
                if (Instance.PackageManager?.CanRequestPackageInstalls() != true)
                {
                    pendingApkInstallPath = fullPath;
                    var packageUri = AndroidNet.Uri.Parse($"package:{Instance.PackageName}");
                    var permissionIntent = new Intent(global::Android.Provider.Settings.ActionManageUnknownAppSources, packageUri);
                    Instance.StartActivity(permissionIntent);
                    return;
                }

                OpenPackageInstaller(fullPath);
            }
            catch (Exception ex)
            {
                pendingApkInstallPath = null;
                Log.Add(Log.LogSeverity.Error, "MainActivity.InstallApkAndroidAsync", ex);
            }
        });
    }

    private static void OpenPackageInstaller(string fullPath)
    {
        if (!System.IO.File.Exists(fullPath) || Instance == null)
            return;

        try
        {
            var javaFile = new Java.IO.File(fullPath);
            var authority = $"{Instance.PackageName}.fileprovider";
            var uri = FileProvider.GetUriForFile(Instance, authority, javaFile);

            var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(uri, ApkMimeType);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
            Instance.StartActivity(intent);
        }
        catch (Exception ex)
        {
            Log.Add(Log.LogSeverity.Error, "MainActivity.OpenPackageInstaller", ex);
        }
    }

    private static async Task ShareTextFileAndroidAsync(string texto)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (Instance == null) return;

            var intent = new Intent(Intent.ActionSend);
            intent.SetType("text/plain");
            intent.PutExtra(Intent.ExtraText, texto);
            intent.AddFlags(ActivityFlags.NewTask);

            try
            {
                var chooser = Intent.CreateChooser(intent, "Open text with...");
                Instance.StartActivity(chooser);
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "MainActivity.ShareTextFileAndroidAsync", ex);
            }
        });
    }

    private static async Task OpenFileExternalApp(string fullPath, string mimetype)
    {
        if (!System.IO.File.Exists(fullPath) || Instance == null)
            return;

        try
        {
            var cacheDir = Instance.CacheDir?.AbsolutePath;
            if (string.IsNullOrEmpty(cacheDir))
                throw new InvalidOperationException("Unable to resolve the Android cache directory.");

            var fileName = Path.GetFileName(fullPath);
            if (string.IsNullOrEmpty(fileName))
                throw new InvalidOperationException($"Unable to resolve the file name for '{fullPath}'.");

            var shareDir = Path.Combine(cacheDir, "shared-files", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(shareDir);
            var cachedFilePath = Path.Combine(shareDir, fileName);

            await using (var source = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
            await using (var destination = new FileStream(cachedFilePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await source.CopyToAsync(destination);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (Instance == null)
                    return;

                var javaFile = new Java.IO.File(cachedFilePath);
                string authority = $"{Instance.PackageName}.fileprovider";
                var uri = FileProvider.GetUriForFile(Instance, authority, javaFile);

                var intent = new Intent(Intent.ActionView);
                intent.SetDataAndType(uri, mimetype);
                intent.AddFlags(ActivityFlags.GrantReadUriPermission);
                intent.AddFlags(ActivityFlags.NewTask);

                Instance.StartActivity(Intent.CreateChooser(intent, "Open file with..."));
            });
        }
        catch (Exception ex)
        {
            Log.Add(Log.LogSeverity.Error, "MainActivity.OpenFileExternalApp", ex);
        }
    }

    private static async Task OpenExternalURLAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (Instance == null) return;

            try
            {
                if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    url = "https://" + url.Trim();

                var uri = AndroidNet.Uri.Parse(url);
                var intent = new Intent(Intent.ActionView, uri);
                intent.AddFlags(ActivityFlags.NewTask);

                Instance.StartActivity(intent);
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "MainActivity.OpenExternalURLAsync", ex);
            }
        });
    }
}
