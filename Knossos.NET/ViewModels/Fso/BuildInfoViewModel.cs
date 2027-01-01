using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.ViewModels.Templates.Fso;
using Knossos.NET.ViewModels.LibraryTransfer;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels.Fso
{
    internal partial class BuildInfoViewModel(FsoBuildItemViewModel item) : ViewModelBase, IDisposable
    {
        private readonly CancellationTokenSource cancellation = new();

        internal string Title => item.Title;
        internal string Platforms => item.Platforms;
        internal string? Date => item.Date;
        internal string DeveloperAccess => item.HasWriteAccess ? "Available" : "Unavailable";
        internal bool CanExport => item.Build.isInstalled && item.Build.modData is { fullPath.Length: > 0 };

        [RelayCommand]
        private Task Export() => CanExport ? LibraryTransferWorkflow.ExportAsync(item.Build.modData!) : Task.CompletedTask;

        [ObservableProperty] private bool isLoading = true;
        [ObservableProperty] private string? loadStatus;
        [ObservableProperty] private string owners = "Unknown";
        [ObservableProperty] private string? description;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasBanner))]
        private string? banner;

        internal bool HasBanner => Banner != null;

        internal async Task LoadAsync(Mod? local, string id, string version)
        {
            var token = cancellation.Token;
            try
            {
                var remote = local?.modSource == ModSource.local || local?.installed == true && local.inNebula == false
                    ? null : await Nebula.GetModData(id, version);
                if (token.IsCancellationRequested) return;
                var source = remote ?? local;
                if (remote == null && local?.installed != true)
                    LoadStatus = "Nebula could not provide the full build information.";
                var owners = source?.owners ?? local?.owners;
                if (owners is not { Length: > 0 } && source?.isPrivate == true && item.HasWriteAccess)
                {
                    var team = await Nebula.GetTeamMembers(id).WaitAsync(token);
                    owners = team?.Where(member => member.role == ModMemberRole.Owner).Select(member => member.user).ToArray();
                }
                if (token.IsCancellationRequested) return;
                if (owners is { Length: > 0 }) Owners = string.Join(", ", owners);
                Description = ModInformationViewModel.FormatDescription(source?.description);
                var image = await ModInformationViewModel.ResolveImageAsync(local?.fullPath ?? string.Empty, local?.banner, token);
                if (image == null && remote != null)
                    image = await ModInformationViewModel.ResolveImageAsync(string.Empty, remote.banner, token);
                if (!token.IsCancellationRequested) Banner = image;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Warning, nameof(BuildInfoViewModel), ex);
                if (!token.IsCancellationRequested) LoadStatus = "Unable to load build information.";
            }
            finally
            {
                if (!token.IsCancellationRequested) IsLoading = false;
            }
        }

        public void Dispose()
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
    }
}
