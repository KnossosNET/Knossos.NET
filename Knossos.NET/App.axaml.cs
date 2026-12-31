using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Knossos.NET.Classes.Fso;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.Launcher;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.Settings;
using Knossos.NET.ViewModels;
using Knossos.NET.Views;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET
{
    public partial class App : Application
    {
        TrayIcon? trayIcon = null;
        bool trayMode = false;
        private MainWindowViewModel? mainVM = null;
        private MainViewModel? singleViewModel;
        private static readonly object activationGate = new();
        private static readonly Queue<string?> pendingActivations = new();
        private static App? activationApp;
        private readonly SemaphoreSlim linkDialogs = new(1);
        internal static string? StartupLink { get; set; }

        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                if (OperatingSystem.IsMacOS() && this.TryGetFeature<IActivatableLifetime>() is { } activatable)
                {
                    activatable.Activated += (_, e) =>
                    {
                        if (e is ProtocolActivatedEventArgs protocol)
                            PostLauncherActivation(protocol.Uri.OriginalString);
                    };
                }
                trayMode = Environment.GetCommandLineArgs().FirstOrDefault(x => x.ToLower() == "-traymode") != null;
                if (trayMode)
                {
                    desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    Knossos.StartUp(false, false);
                    StartTrayIcon();
                }
                else
                {
                    CreateMainWindow(desktop);
                }
            }
            else if (ApplicationLifetime is IActivityApplicationLifetime activity)
            {
                activity.MainViewFactory = CreateMainView;
            }
            else if (ApplicationLifetime is ISingleViewApplicationLifetime singleViewPlatform)
            {
                singleViewPlatform.MainView = CreateMainView();
            }

            base.OnFrameworkInitializationCompleted();

            lock (activationGate)
            {
                activationApp = this;
                if (StartupLink is { } link) Dispatcher.UIThread.Post(() => ActivateLauncher(link));
                StartupLink = null;
                foreach (var pending in pendingActivations)
                    Dispatcher.UIThread.Post(() => ActivateLauncher(pending));
                pendingActivations.Clear();
            }
        }

        internal static void PostLauncherActivation(string? link)
        {
            lock (activationGate)
            {
                // A second process can connect before Avalonia has initialized its dispatcher.
                if (activationApp is { } app)
                    Dispatcher.UIThread.Post(() => app.ActivateLauncher(link));
                else
                    pendingActivations.Enqueue(link);
            }
        }

        private async void ActivateLauncher(string? link)
        {
            LauncherLink? request = null;
            if (link != null && (!LauncherActivation.LinkHandlingEnabled || !LauncherLink.TryParse(link, out request)))
                return;

            try
            {
                if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                {
                    if (trayIcon != null && mainVM == null)
                        await Knossos.WaitForInitialCatalogAsync();
                    OpenMainWindowFromTray();
                    var window = KnUtils.GetActiveWindow() ?? desktop.MainWindow;
                    if (window?.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    window?.Activate();
                }

                if (request == null || request.Action == LauncherLinkAction.Focus) return;
                await linkDialogs.WaitAsync();
                try { await LauncherLinkHandler.HandleAsync(request); }
                finally { linkDialogs.Release(); }
            }
            catch (Exception ex)
            {
                if (request?.Action == LauncherLinkAction.ConfigurePxo)
                    Log.Add(Log.LogSeverity.Warning, nameof(ActivateLauncher), "Could not process the PXO configuration link.");
                else
                    Log.Add(Log.LogSeverity.Warning, nameof(ActivateLauncher), ex);
                MessageBox.Notify(KnUtils.GetActiveWindow(), "Knossos.NET could not complete the link action.", "Unable to open link");
            }
        }

        private MainView CreateMainView()
        {
            var view = new MainView
            {
                DataContext = singleViewModel ??= new MainViewModel()
            };
            return view;
        }

        private void CreateMainWindow(IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (mainVM == null)
            {
                desktop.MainWindow = new MainWindow
                {
                    DataContext = new MainWindowViewModel()
                };

                mainVM = desktop.MainWindow.DataContext as MainWindowViewModel;
            }
            else
            {
                desktop.MainWindow = new MainWindow
                {
                    DataContext = mainVM
                };
            }

            desktop.MainWindow.Closing += (_, e) =>
            {
                if (!e.Cancel && (Knossos.globalSettings.closeToTray || trayMode))
                {
                    desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    StartTrayIcon();
                }
            };

            if (CustomLauncher.IsCustomMode)
                (desktop.MainWindow as MainWindow)?.ApplyCustomConfiguration(resize: true);
            desktop.MainWindow.Show();
        }

        private void OpenMainWindowFromTray()
        {
            if (trayIcon != null && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                CreateMainWindow(desktop);
                desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
                trayIcon.Dispose();
                trayIcon = null;
                GC.Collect();
            }
        }


        private async void StartTrayIcon()
        {
            trayIcon?.Dispose();
            var icon = trayIcon = new TrayIcon
            {
                IsVisible = true,
                ToolTipText = "Knossos.NET v" + Knossos.AppVersion,
                Icon = new WindowIcon(new Bitmap(AssetLoader.Open(new Uri("avares://Knossos.NET/Assets/knossos-icon.ico")))),
                Menu = new NativeMenu() { new NativeMenuItem("Loading...") }
            };

            while (!Knossos.initIsComplete) { await Task.Delay(10); }
            if (trayIcon != icon) return;

            // TrayIcon.Clicked fires for each click, so use the system double-click interval.
            var clickTimer = new Stopwatch();
            trayIcon.Clicked += (s, _) =>
            {
                if (s != trayIcon)
                    return;

                var doubleClickTime = PlatformSettings?.GetDoubleTapTime(PointerType.Mouse) ?? TimeSpan.FromMilliseconds(500);
                if (clickTimer.IsRunning && clickTimer.Elapsed <= doubleClickTime)
                {
                    clickTimer.Reset();
                    OpenMainWindowFromTray();
                }
                else
                {
                    clickTimer.Restart();
                }
            };

            trayIcon.Menu?.Items.Clear();
            
            /*****************************OPEN***********************************/

            var open = new NativeMenuItem("Open");
            open.Click += (s, _) => OpenMainWindowFromTray();
            trayIcon.Menu?.Add(open);
            trayIcon.Menu?.Add(new NativeMenuItemSeparator());

            try
            {
                /*****************************PLAY***********************************/
                var play = new NativeMenuItem("Play") { Menu = new NativeMenu(), Icon = new Bitmap(AssetLoader.Open(new Uri("avares://Knossos.NET/Assets/general/menu_play.png"))) };
                var mods = Knossos.GetInstalledModList(null);
                mods.Sort(Mod.CompareTitles);
                var filters = ModTags.PresetFilters;
                var listed = new HashSet<string>(StringComparer.Ordinal);
                foreach (var filter in filters)
                {
                    if( string.Compare(filter, ModTags.Filters.Dependency.ToString(),true) == 0 ||
                        string.Compare(filter, ModTags.Filters.Utility.ToString(), true) == 0 )
                    {
                        continue; //skip dependency and utility mods
                    }
                    TextInfo myTI = new CultureInfo("en-US", false).TextInfo;
                    var displayName = myTI.ToTitleCase(filter.Replace("_", " "));
                    var filterItem = new NativeMenuItem(displayName) { Menu = new NativeMenu() };
                    var modsInFilter = mods.Where(x => ModTags.MatchesFilter(x.id, filter));
                    if (modsInFilter.Any())
                    {
                        var addedIds = new List<string>();
                        foreach (var mod in modsInFilter)
                        {
                            if (!addedIds.Contains(mod.id))
                            {
                                var m = mods.Where(x => x.id == mod.id)?.MaxBy(x => new SemanticVersion(x.version));
                                if (m != null)
                                {
                                    filterItem.Menu.Add(CreateModMenuItem(m));
                                    addedIds.Add(mod.id);
                                    listed.Add(mod.id);
                                }
                            }
                        }
                        play.Menu.Add(filterItem);
                    }
                }
                foreach (var group in mods.Where(mod => !listed.Contains(mod.id)
                    && !ModTags.MatchesFilter(mod.id, nameof(ModTags.Filters.Dependency))
                    && !ModTags.MatchesFilter(mod.id, nameof(ModTags.Filters.Utility))).GroupBy(mod => mod.id))
                {
                    if (group.MaxBy(mod => new SemanticVersion(mod.version)) is { } mod)
                        play.Menu.Add(CreateModMenuItem(mod));
                }
                if(play.Menu.Any())
                    trayIcon.Menu?.Add(play);
                /*****************************DEVELOP***********************************/
                var dev = new NativeMenuItem("Develop") { Menu = new NativeMenu(), Icon = new Bitmap(AssetLoader.Open(new Uri("avares://Knossos.NET/Assets/general/menu_develop.png"))) };
                var devMods = mods.Where(x => x.devMode);
                if(devMods != null && devMods.Any())
                {
                    var addedIds = new List<string>();
                    foreach (var devMod in devMods)
                    {
                        if (!addedIds.Contains(devMod.id))
                        {
                            var m = mods.Where(x => x.id == devMod.id)?.MaxBy(x => new SemanticVersion(x.version));
                            if(m != null)
                            {
                                dev.Menu.Add(CreateModMenuItem(m));
                                addedIds.Add(devMod.id);
                            }
                        }
                    }
                }    
                if(dev.Menu.Any())
                    trayIcon.Menu?.Add(dev);
                /*****************************TOOLS*************************************/
                var toolsItem = new NativeMenuItem("Tools") { Menu = new NativeMenu(), Icon = new Bitmap(AssetLoader.Open(new Uri("avares://Knossos.NET/Assets/general/custom-config-icon.png"))) };
                var tools = Knossos.GetTools();
                if (tools != null && tools.Any())
                {
                    foreach (var tool in tools)
                    {
                        var tItem = new NativeMenuItem(tool.name);
                        tItem.Click += (s, e) => {
                            if(tool.isInstalled)
                                tool?.Open();
                        };
                        toolsItem.Menu.Add(tItem);
                    }
                }
                if (toolsItem.Menu.Any())
                    trayIcon.Menu?.Add(toolsItem);
                /*****************************DEBUG*************************************/
                var debug = new NativeMenuItem("Debug") { Menu = new NativeMenu(), Icon = new Bitmap(AssetLoader.Open(new Uri("avares://Knossos.NET/Assets/general/menu_debug.png"))) };
                var openFs2Log = new NativeMenuItem("Open fs2_open.log");
                openFs2Log.Click += (s, e) => {
                    OpenFS2Log();
                };
                debug.Menu.Add(openFs2Log);
                var openLog = new NativeMenuItem("Open knossos.log");
                openLog.Click += (s, e) => {
                    OpenLog();
                };
                debug.Menu.Add(openLog);
                trayIcon.Menu?.Add(debug);
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "App.StartTrayIconApp()", ex);
            }

            /*****************************CLOSE***********************************/
            trayIcon.Menu?.Add(new NativeMenuItemSeparator());
            var close = new NativeMenuItem("Exit Knossos.NET");
            close.Click += (s, e) => { 
                if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                {
                    trayIcon?.Dispose();
                    desktop.Shutdown();
                }
            };
            trayIcon.Menu?.Add(close);
            GC.Collect();
        }

        private NativeMenuItem CreateModMenuItem(Mod mod)
        {
            var modItem = new NativeMenuItem(mod.ToString()) { Menu = new NativeMenu() };
            /*************************************MOD SUB BUTTONS*************************************/
            modItem.Menu.Add(CreateLaunchFSOButton(mod, FsoExecType.Release));

            var advItem = new NativeMenuItem("Advanced") { Menu = new NativeMenu() };
            if (mod.devMode)
            {
                modItem.Menu.Add(CreateLaunchFSOButton(mod, FsoExecType.Fred2));
            }
            else
            {
                advItem.Menu.Add(CreateLaunchFSOButton(mod, FsoExecType.Fred2));
            }

            advItem.Menu.Add(CreateLaunchFSOButton(mod, FsoExecType.Debug));
            advItem.Menu.Add(CreateLaunchFSOButton(mod, FsoExecType.Fred2Debug));
            advItem.Menu.Add(CreateLaunchFSOButton(mod, FsoExecType.QtFred));
            advItem.Menu.Add(CreateLaunchFSOButton(mod, FsoExecType.QtFredDebug));

            modItem.Menu.Add(advItem);

            var settings = new NativeMenuItem("Settings");
            settings.Click += (s, e) => {
                var dialog = new ModPropertiesView();
                dialog.DataContext = ModPropertiesViewModel.GetOrCreate(mod, dialog, ModPropertiesViewModel.MenuPageEntry.Options);
                dialog.Show();
            };
            modItem.Menu.Add(settings);
            /*****************************************************************************************/
            return modItem;
        }

        private NativeMenuItem CreateLaunchFSOButton(Mod mod, FsoExecType fsoExecType)
        {
            var name = fsoExecType != FsoExecType.Release ? fsoExecType.ToString() : "Play";
            var item = new NativeMenuItem(name);
            item.Click += (s, e) => {
                Knossos.PlayMod(mod, fsoExecType);
            };
            return item;
        }

        private void OpenLog()
        {
            if (File.Exists(KnUtils.GetKnossosDataFolderPath() + Path.DirectorySeparatorChar + "Knossos.log"))
            {
                try
                {
                    var cmd = new Process();
                    cmd.StartInfo.FileName = KnUtils.GetKnossosDataFolderPath() + Path.DirectorySeparatorChar + "Knossos.log";
                    cmd.StartInfo.UseShellExecute = true;
                    cmd.Start();
                    cmd.Dispose();
                }
                catch (Exception ex)
                {
                    Log.Add(Log.LogSeverity.Error, "App.OpenLog", ex);
                }
            }
            else
            {
                MessageBox.Notify(MainWindow.instance, "Log File " + KnUtils.GetKnossosDataFolderPath() + Path.DirectorySeparatorChar + "Knossos.log not found.", "File not found");
            }
        }

        private void OpenFS2Log()
        {
            if (File.Exists(KnUtils.GetFSODataFolderPath() + Path.DirectorySeparatorChar + "data" + Path.DirectorySeparatorChar + "fs2_open.log"))
            {
                try
                {
                    var cmd = new Process();
                    cmd.StartInfo.FileName = KnUtils.GetFSODataFolderPath() + Path.DirectorySeparatorChar + "data" + Path.DirectorySeparatorChar + "fs2_open.log";
                    cmd.StartInfo.UseShellExecute = true;
                    cmd.Start();
                    cmd.Dispose();
                }
                catch (Exception ex)
                {
                    Log.Add(Log.LogSeverity.Error, "App.OpenFS2Log", ex);
                }
            }
            else
            {
                MessageBox.Notify(MainWindow.instance, "Log File " + KnUtils.GetFSODataFolderPath() + Path.DirectorySeparatorChar + "data" + Path.DirectorySeparatorChar + "fs2_open.log not found.", "File not found");
            }
        }
    }
}
