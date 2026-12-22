using CommunityToolkit.Mvvm.ComponentModel;
using System;
using Knossos.NET.Classes.Community;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Threading.Tasks;
using System.Net.Http;
using Avalonia.Threading;


namespace Knossos.NET.ViewModels
{
    public partial class CommunityViewModel : ViewModelBase
    {
        [ObservableProperty]
        internal ObservableCollection<QuestionCategory> categories = new ObservableCollection<QuestionCategory>();
        [ObservableProperty]
        private string faqStatus = "Loading FAQ…";

        private bool initialized = false;

        public async Task LoadFAQRepo()
        {
            if (initialized)
                return;

            initialized = true;
            
            try
            {
                using var response = await KnUtils.GetHttpClient().GetAsync(Knossos.FAQURL).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var faqRepo = JsonSerializer.Deserialize<QuestionCategory[]>(json) ?? [];
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    foreach (var category in faqRepo)
                        Categories.Add(category);

                    FaqStatus = Categories.Count == 0 ? "No FAQ entries are available." : string.Empty;
                });
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "CommunityViewModel.LoadFAQRepo()", ex);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    FaqStatus = "The FAQ could not be loaded.";
                    initialized = false;
                });
            }

        }

        internal void JoinHLPDiscord()
        {
            KnUtils.OpenBrowserURL(@"https://discord.gg/cyhMBhMHzK");
        }

        internal void VisitHLPWiki()
        {
            KnUtils.OpenBrowserURL(@"https://wiki.hard-light.net/index.php/Main_Page");
        }

        internal void OpenFredTutorial()
        {
            KnUtils.OpenBrowserURL(@"https://wiki.hard-light.net/index.php/FRED_tutorials");
        }

        internal void VisitScriptingRepo()
        {
            KnUtils.OpenBrowserURL(@"https://github.com/FSO-Scripters/fso-scripts");
        }

        internal void VisitKnossosNETIssues()
        {
            KnUtils.OpenBrowserURL(@"https://github.com/KnossosNET/Knossos.NET/issues");
        }

        internal void VisitFSOIssues()
        {
            KnUtils.OpenBrowserURL(@"https://github.com/scp-fs2open/fs2open.github.com/issues");
        }
    }
}
