using System;
using Avalonia.Media.Imaging;
using Knossos.NET.Classes.Mods;
using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Views;

namespace Knossos.NET.ViewModels.Templates.Mods
{
    public partial class NebulaModCardViewModel : ViewModelBase, IComparable<NebulaModCardViewModel>
    {
        public Mod? modJson { get; set; }
        public string? ID { get { return modJson != null ? modJson.id : null; } }

        /* UI Bindings */
        internal string? Name { get { return modJson != null ? modJson.title : null; } }
        internal string? ModVersion { get { return modJson != null ? modJson.version : null; } }
        internal ModArtwork? Artwork => modJson?.tile is { Length: > 0 } tile ? new ModArtwork(modJson.fullPath, tile) : null;

        internal ModArtwork? AlternateArtwork => modJson?.tileAlt is { Length: > 0 } tile ? new ModArtwork(modJson.fullPath, tile) : null;
        internal bool UseTileActions => KnUtils.IsAndroid && AlternateArtwork != null;

        [ObservableProperty, NotifyPropertyChangedFor(nameof(TileImage))]
        private Bitmap? thumbnail;

        internal Bitmap? TileImage => Thumbnail ?? MainViewModel.Instance?.placeholderTileImage;

        [ObservableProperty, NotifyPropertyChangedFor(nameof(IsInstalling))]
        internal string? installStatus;

        internal bool IsInstalling => InstallStatus != null;

        [ObservableProperty]
        internal bool canCancelInstall;

        /* Should only be used by the editor preview */
        public NebulaModCardViewModel()
        {
            modJson = new Mod();
            modJson.title = "default test string very long";
            modJson.version = "1.0.0";
            modJson.id = "test";
            modJson.tile = "avares://Knossos.NET/Assets/general/NebulaDefault.png";
        }

        public NebulaModCardViewModel(Mod modJson)
        {
            modJson.ClearUnusedData();
            this.modJson = modJson;
        }

        internal void ButtonCommand(object command)
        {
            switch ((string)command)
            {
                case "details": ButtonCommandDetails(); break;
                case "install": ButtonCommandInstall(); break;
                case "cancel": CancelInstallCommand(); break;
            }
        }

        internal async void ButtonCommandInstall()
        {
            if (modJson != null)
            {
                var dialog = new ModPropertiesView();
                dialog.DataContext = ModPropertiesViewModel.GetOrCreate(modJson, dialog, ModPropertiesViewModel.MenuPageEntry.Versions);
                await dialog.ShowDialog<ModPropertiesView?>(MainWindow.instance);
            }
        }

        public void CancelInstallCommand()
        {
            if (ID is { } id && ModVersion is { } version)
                TaskViewModel.Instance?.CancelAllInstallTaskWithID(id, version);
        }

        internal async void ButtonCommandDetails()
        {
            if (ModVersion != null)
            {
                if(modJson != null)
                {
                    var dialog = new ModPropertiesView();
                    dialog.DataContext = ModPropertiesViewModel.GetOrCreate(modJson, dialog);
                    await dialog.ShowDialog<ModPropertiesView?>(MainWindow.instance);
                }
            }
        }

        public int CompareTo(NebulaModCardViewModel? other)
        {
            if (other == null)
                return -1;
            return Mod.SortMods(modJson, other.modJson);
        }
    }
}
