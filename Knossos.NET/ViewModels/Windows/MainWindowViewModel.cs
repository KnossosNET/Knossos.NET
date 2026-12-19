using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.Settings;

namespace Knossos.NET.ViewModels
{
    /// <summary>
    /// Wrapper Window view model for the MainView on desktop OS
    /// </summary>
    public partial class MainWindowViewModel : ViewModelBase
    {
        [ObservableProperty]
        internal string appTitle = "Knossos.NET v" + Knossos.AppVersion;
        [ObservableProperty]
        internal int minWindowWidth = 900;
        [ObservableProperty]
        internal int minWindowHeight = 500;
        public int? WindowWidth => CustomLauncher.IsCustomMode ? CustomLauncher.WindowWidth : null;
        public int? WindowHeight => CustomLauncher.IsCustomMode ? CustomLauncher.WindowHeight : null;

        [ObservableProperty]
        internal static MainViewModel? mainViewModel;

        public MainWindowViewModel()
        {
            if (mainViewModel == null)
                mainViewModel = new MainViewModel();
            if (CustomLauncher.IsCustomMode) ApplyCustomConfiguration();
        }

        internal void ApplyCustomConfiguration()
        {
            AppTitle = CustomLauncher.WindowTitle + " v" + Knossos.AppVersion;
            MinWindowWidth = CustomLauncher.MinWindowWidth ?? 0;
            MinWindowHeight = CustomLauncher.MinWindowHeight ?? 0;
        }
    }
}
