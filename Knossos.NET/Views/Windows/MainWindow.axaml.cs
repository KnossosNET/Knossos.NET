using Avalonia.Controls;
using Knossos.NET.ViewModels;
using Knossos.NET.Classes.Settings;

namespace Knossos.NET.Views
{
    public partial class MainWindow : Window
    {
        public static MainWindow? instance;

        public MainWindow()
        {
            instance = this;
            InitializeComponent();
        }

        /// <summary>
        /// Change size of the main window
        /// </summary>
        /// <param name="width"></param>
        /// <param name="height"></param>
        public void SetSize(double? width, double? height)
        {
            if(width.HasValue)
                this.Width = width.Value;
            if(height.HasValue)
                this.Height = height.Value;
        }

        internal void ApplyCustomConfiguration(bool resize)
        {
            if (DataContext is MainWindowViewModel model) model.ApplyCustomConfiguration();
            if (resize) SetSize(CustomLauncher.WindowWidth, CustomLauncher.WindowHeight);
        }

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            // Save synchronously. X11 session managers can abort logout if the window
            // cancels an OS shutdown while waiting for an interactive response.
            if (MainViewModel.Instance?.CurrentViewModel is CustomPropertiesPageViewModel { Properties: { } properties } &&
                !properties.TryClose(systemShutdown: e.CloseReason == WindowCloseReason.OSShutdown))
            {
                e.Cancel = true;
                base.OnClosing(e);
                return;
            }

            Knossos.Tts(string.Empty);
            DeveloperModsViewModel.Instance?.ModEditor?.FlushEdits();
            MainViewModel.Instance?.GlobalSettingsView?.CommitPendingChanges();
            Knossos.globalSettings.SaveSettingsOnAppClose();
            base.OnClosing(e);
        }
    }
}
