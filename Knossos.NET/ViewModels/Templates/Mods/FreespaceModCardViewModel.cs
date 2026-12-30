using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Views;
using Knossos.NET.Classes.Mods;

namespace Knossos.NET.ViewModels.Templates.Mods
{
    public partial class FreespaceModCardViewModel : ViewModelBase
    {
        internal ModArtwork Artwork { get; }
        internal string Title { get; }
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsBusy), nameof(BusyStatus), nameof(NeedsRetailFiles), nameof(CanManage))]
        internal bool installingOverlay = false;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsBusy), nameof(BusyStatus), nameof(NeedsRetailFiles), nameof(CanManage))]
        internal bool loadingOverlay = false;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsBusy), nameof(BusyStatus), nameof(NeedsRetailFiles), nameof(CanManage))]
        internal bool retailOverlay = false;
        [ObservableProperty]
        internal bool installed = false;
        [ObservableProperty]
        internal string description;

        internal bool IsBusy => LoadingOverlay || InstallingOverlay;
        internal string BusyStatus => InstallingOverlay ? "Installing…" : "Loading library…";
        internal bool NeedsRetailFiles => RetailOverlay && !IsBusy;
        internal bool CanManage => !RetailOverlay && !IsBusy;

        public readonly string ModID;
        public readonly bool NeedsRetail = false;

        public FreespaceModCardViewModel(string modID, string title, string modTooltip, string assetBannerPath, bool needsFs2Retail)
        {
            ModID = modID;
            Description = modTooltip;
            Title = title;
            Artwork = new ModArtwork(string.Empty, assetBannerPath);
            NeedsRetail = needsFs2Retail;
            LoadingOverlay = true;
            if(NeedsRetail)
                RetailOverlay = true;
        }

        public void SetInstallingOverlay(bool status)
        {
            InstallingOverlay = status;
        }

        public void SetInstalled(bool status)
        {
            Installed = status;
        }

        public void SetLoadingOverlay(bool status)
        {
            LoadingOverlay = status;
        }

        public void SetRetailOverlay(bool status)
        {
            if(NeedsRetail)
                RetailOverlay = status;
        }

        internal void CommandPlay()
        {
            var card = FindModCard();
            if (card != null)
            {
                card.ButtonCommand("play");
            }
            else
            {
                MessageBox.Notify(MainWindow.instance,"Unable to find modcard id: " + ModID + ", on the installed mod list. This should not happen, try restarting KnossosNET.", "An error has ocurred");
            }
        }

        internal void CommandSettings()
        {
            var card = FindModCard();
            if (card != null)
            {
                card.ButtonCommand("settings");
            }
            else
            {
                MessageBox.Notify(MainWindow.instance, "Unable to find modcard id: " + ModID + ", on the installed mod list. This should not happen, try restarting KnossosNET.", "An error has ocurred");
            }
        }

        internal void CommandModify()
        {
            var card = FindModCard();
            if (card != null)
            {
                card.ButtonCommand("modify");
            }
            else
            {
                MessageBox.Notify(MainWindow.instance, "Unable to find modcard id: " + ModID + ", on the installed mod list. This should not happen, try restarting KnossosNET.", "An error has ocurred");
            }
        }

        internal void CommandDetails()
        {
            var card = FindModCard();
            if (card != null)
            {
                card.ButtonCommand("details");
            }
            else
            {
                MessageBox.Notify(MainWindow.instance, "Unable to find modcard id: " + ModID + ", on the installed mod list. This should not happen, try restarting KnossosNET.", "An error has ocurred");
            }
        }

        internal void CommandInstall()
        {
            var card = FindNebulaModCard();
            if (card != null)
            {
                card.ButtonCommand("install");
            }
            else
            {
                MessageBox.Notify(MainWindow.instance, "Unable to find modcard id: " + ModID + ", on the nebula mod list. This should not happen, try restarting KnossosNET.", "An error has ocurred");
            }
        }

        internal void CommandRetail()
        {
            if (MainViewModel.Instance != null && MainViewModel.Instance.InstalledModsView != null)
            {
                MainViewModel.Instance.InstalledModsView.InstallFS2Command();
            }
        }

        internal void CommandGetGOG()
        {
            KnUtils.OpenBrowserURL("https://www.gog.com/en/game/freespace_2");
        }

        internal void CommandGetSteam()
        {
            KnUtils.OpenBrowserURL("https://store.steampowered.com/app/273620/Freespace_2/");
        }

        private ModCardViewModel? FindModCard()
        {
            if (MainViewModel.Instance != null && MainViewModel.Instance.InstalledModsView != null)
            {
                return MainViewModel.Instance.InstalledModsView.GetModCardByID(ModID);
            }
            return null;
        }

        private NebulaModCardViewModel? FindNebulaModCard()
        {
            if (MainViewModel.Instance != null && MainViewModel.Instance.NebulaModsView != null)
            {
                return MainViewModel.Instance.NebulaModsView.GetModCardByID(ModID);
            }
            return null;
        }
    }
}
