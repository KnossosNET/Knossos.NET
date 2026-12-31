using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Views;
using Knossos.NET.Views.Windows;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels
{
    public class PxoGamesActive
    {
        public string? Game { get; set; }
        public string? Tag { get; set; }
        public List<PxoServer> Servers { get; set; } = new List<PxoServer>();
    }

    public class PxoServer
    {
        public string Added { get; set; } = string.Empty;
        public string LastUpdate { get; set; } = string.Empty;
        public List<string> Flags { get; set; } = new List<string>();
        public string Probe { get; set; } = string.Empty;
        public string Location { get; set; } = string.Empty;
        public string IP { get; set; } = string.Empty;
        public int Port { get; set; }
        public PxoGame Game { get; set; } = new PxoGame();
    }

    public class PxoGame
    {
        public string Name { get; set; } = string.Empty;
        public int NumPlayers { get; set; }
        public int MaxPlayers { get; set; }
        public string Mode { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string State { get; set; } = string.Empty;
        public string Mission { get; set; } = string.Empty;
        public string Channel { get; set; } = string.Empty;
        public int Version { get; set; }
        public List<string> Flags { get; set; } = new List<string>();
    }

    /// <summary>
    /// PXO Tab View Model Class
    /// </summary>
    public partial class PxoViewModel : ViewModelBase
    {
        public static PxoViewModel? Instance;
        /// <summary>
        /// Server loading is only done once, when the user open tha tab
        /// </summary>
        private bool initialLoadDone = false;

        [ObservableProperty]
        internal List<PxoGamesActive> activeGames = new List<PxoGamesActive>();

        [ObservableProperty]
        private bool isRefreshing;
        [ObservableProperty]
        private string gameListStatus = string.Empty;

        [ObservableProperty]
        internal string login = string.Empty;
        [ObservableProperty]
        internal string password = string.Empty;

        public PxoViewModel()
        {
            Instance = this;
        }

        internal void OpenPXOWeb()
        {
            KnUtils.OpenBrowserURL(@"https://pxo.nottheeye.com/");
        }

        internal void JoinHLPDiscord()
        {
            KnUtils.OpenBrowserURL(@"https://discord.gg/cyhMBhMHzK");
        }

        /// <summary>
        /// Load multi data into UI when the users clicks the tab
        /// </summary>
        public void InitialLoad()
        {
            Login = Knossos.globalSettings.pxoLogin;
            Password = Knossos.globalSettings.pxoPassword;
            if (!initialLoadDone)
            {
                RefreshData();
                initialLoadDone = true;
            }
        }

        /// <summary>
        /// Write PXO credentials to fs2_open.ini.
        /// </summary>
        internal async void SavePXOCredentials()
        {
            Login = Login.Replace(" ","");
            Password = Password.Replace(" ", "");
            await SaveCredentialsAsync(Login, Password, confirm: false);
        }

        internal async Task<bool> SaveCredentialsFromLinkAsync(string login, string password) =>
            await SaveCredentialsAsync(login.Replace(" ", ""), password.Replace(" ", ""), confirm: true);

        private async Task<bool> SaveCredentialsAsync(string newLogin, string newPassword, bool confirm)
        {
            var validationError = ValidateCredentials(newLogin, newPassword);
            if (validationError != null)
            {
                await MessageBox.Show(KnUtils.GetActiveWindow(), validationError, "Invalid PXO credentials", MessageBox.MessageBoxButtons.OK);
                return false;
            }

            // Leave the form and the settings file untouched until the link is approved.
            if (confirm && await MessageBox.Show(KnUtils.GetActiveWindow(),
                "Save the PXO multiplayer credentials supplied by this link? This will replace any credentials saved for FreeSpace Open.",
                "Save PXO credentials", MessageBox.MessageBoxButtons.SaveCancel) != MessageBox.MessageBoxResult.Continue)
                return false;

            var settings = Knossos.globalSettings;
            if (!settings.TrySavePxoCredentials(newLogin, newPassword))
            {
                MessageBox.Notify(KnUtils.GetActiveWindow(), "FreeSpace Open's settings file could not be saved.", "Unable to save PXO credentials");
                return false;
            }

            Login = newLogin;
            Password = newPassword;
            return true;
        }

        private static string? ValidateCredentials(string login, string password)
        {
            if (login.Length == 0 || password.Length == 0) return "Enter both a PXO login and password.";
            if (login.Length > 8 || !login.All(char.IsDigit)) return "The PXO login must contain up to 8 digits.";
            if (password.Length != 12 || !password.All(char.IsLower)) return "The PXO password must contain 12 lowercase letters.";
            return null;
        }

        /// <summary>
        /// Open the standalone server creator window
        /// </summary>
        internal async void OpenServerCreator()
        {
            var dialog = new ServerCreatorView();
            dialog.DataContext = new ServerCreatorViewModel();

            await dialog.ShowDialog();
        }

        /// <summary>
        /// Reload data from the PXO api
        /// There is a limit, do not do this too often
        /// </summary>
        public async void RefreshData()
        {
            if (IsRefreshing)
                return;

            IsRefreshing = true;
            GameListStatus = "Refreshing active games…";
            try
            {
                using var response = await KnUtils.GetHttpClient().GetAsync("https://pxo.nottheeye.com/api/v1/games/active").ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var games = JsonSerializer.Deserialize<List<PxoGamesActive>>(json) ?? [];
                foreach (var game in games)
                {
                    foreach (var server in game.Servers)
                        server.Probe = server.Flags.LastOrDefault(flag => flag.Contains("probe")) ?? server.Probe;
                }

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    ActiveGames = games;
                    GameListStatus = games.Count == 0 ? "No active games." : string.Empty;
                });
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Warning, "PxoViewModel.RefreshData()", ex);
                await Dispatcher.UIThread.InvokeAsync(() => GameListStatus = ActiveGames.Count > 0
                    ? "The game list could not be refreshed. Previously loaded games are shown."
                    : "The game list could not be loaded.");
            }
            finally
            {
                await Dispatcher.UIThread.InvokeAsync(() => IsRefreshing = false);
            }
        }
    }
}
