using Avalonia;
using Avalonia.Platform;
using Knossos.NET.Classes.Launcher;
using Knossos.NET.Classes.Settings;
using Knossos.NET.Launcher;
using System;
using System.IO;

namespace Knossos.NET
{
    internal class Program
    {
        // Initialization code. Don't use any Avalonia, third-party APIs or any
        // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
        // yet and stuff might break.
        [STAThread]
        public static void Main(string[] args)
        {
            bool softwareRendering = true;
            bool isQuickLaunch = false;
            string? link = null;

            // Keep protocol activation separate from the launcher command line.
            if (args.Length > 0 && (args[0] == "--fso-link" || args[0].StartsWith("fso:", StringComparison.OrdinalIgnoreCase)))
            {
                link = args switch
                {
                    ["--fso-link", var value] => value,
                    [var value] => value,
                    _ => null
                };
                if (!LauncherLink.TryParse(link, out _)) return;
                args = [];
            }

            //Check app args
            foreach (var arg in args)
            {
                if (arg.ToLower() == "-hardware")
                {
                    softwareRendering = false;
                }
                if (arg.ToLower() == "-playmod" || arg.ToLower() ==  "-tool")
                {
                    isQuickLaunch = true;
                }
            }


            if (isQuickLaunch)
            {
                Knossos.StartUp(true, false);
            }
            else
            {
                var settings = ReadStartupSettings();
                var useSingleInstance = settings?.singleInstance ?? true;
                var profile = Path.GetFullPath(KnUtils.GetKnossosDataFolderPath());
                if (link != null && (!useSingleInstance || settings?.openFsoLinks == false || CustomLauncher.IsCustomMode))
                    return;

                using var instance = useSingleInstance ? new DesktopLauncherInstance(profile, App.PostLauncherActivation) : null;
                if (instance != null && !instance.StartOrForward(link)) return;

                LauncherActivation.SingleInstanceAvailable = instance != null;
                LauncherActivation.RegisterLinkHandler = enabled => DesktopFsoLinkRegistration.UpdateAsync(enabled, profile);
                App.StartupLink = link;

                //Check enviroment variables
                var renderMode = KnUtils.GetEnvironmentVariable("KNET_RENDER_MODE");

                if (renderMode != null && renderMode.ToLower() == "hardware")
                {
                    softwareRendering = false;
                }

                //Start App
                if (softwareRendering)
                {
                    BuildAvaloniaAppSoftware().StartWithClassicDesktopLifetime(args);
                }
                else
                {
                    BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
                }
            }
        }

        private static GlobalSettings? ReadStartupSettings()
        {
            try { return GlobalSettings.ReadSavedSettings(); }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Warning, nameof(ReadStartupSettings), ex);
                return null;
            }
        }

        // Avalonia configuration, don't remove; also used by visual designer.
        public static AppBuilder BuildAvaloniaApp()
        {
            //Default
            return AppBuilder.Configure<App>()
                   .UsePlatformDetect()
                   .LogToTrace();
        }

        public static AppBuilder BuildAvaloniaAppSoftware()
        {
            //Disable Hardware Renderer
            return AppBuilder.Configure<App>()
                    .UsePlatformDetect()
                    .LogToTrace()
                    .With(new Win32PlatformOptions
                    {   //Windows
                        RenderingMode = new[]
                        {
                            Win32RenderingMode.Software
                        }
                    })
                    .With(new X11PlatformOptions
                    {   //Linux
                        RenderingMode = new[]
                        {
                            X11RenderingMode.Software
                        }
                    })
                    .With(new AvaloniaNativePlatformOptions
                    {   //MacOS
                        RenderingMode = new[]
                        {
                            AvaloniaNativeRenderingMode.Software
                        }
                    });
        }
    }
}
