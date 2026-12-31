using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Knossos.NET.Classes.LibraryTransfer;
using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels.LibraryTransfer;

internal sealed partial class LibraryNetworkViewModel(Mod? target) : ViewModelBase, IDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private LibraryNetworkClient? client;

    [ObservableProperty] private string address = "";
    [ObservableProperty] private string pin = "";
    [ObservableProperty] private string? error;
    [ObservableProperty] private string discoveryStatus = "";
    [ObservableProperty] private string? catalogStatus;
    [ObservableProperty] private IReadOnlyList<LibraryNetworkPeer> peers = [];
    [ObservableProperty] private LibraryNetworkPeer? selectedPeer;
    [ObservableProperty] private bool isConnecting;
    [ObservableProperty] private bool dependencies;
    [ObservableProperty] private bool engines;
    [ObservableProperty] private bool dlcs;
    [ObservableProperty] private bool settings;
    [ObservableProperty] private bool useLz4 = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasCatalog), nameof(CanIncludeModOptions), nameof(CanContinue), nameof(SelectionSummary))]
    private LibraryExportCatalogViewModel? catalog;

    public bool HasCatalog => Catalog != null;
    public bool CanIncludeModOptions => target == null;
    public bool CanContinue => Catalog?.HasSelection == true;
    public string SelectionSummary => $"{Catalog?.SelectedCount ?? 0} selected";
    internal LibraryNetworkTransfer? Transfer => client != null && Catalog is { HasSelection: true } catalog
        ? client.CreateTransfer(catalog.Versions.Where(version => version.Selected).Select(version => LibraryNetworkKey.From(version.Mod)).ToArray(),
            Dependencies, Engines, Dlcs, Settings, UseLz4)
        : null;

    partial void OnSelectedPeerChanged(LibraryNetworkPeer? value)
    {
        if (value != null) Address = value.Endpoint.ToString();
    }

    [RelayCommand]
    private async Task FindHostsAsync()
    {
        var token = lifetime.Token;
        DiscoveryStatus = "Looking for nearby hosts…";
        try
        {
            Peers = await LibraryNetworkClient.DiscoverAsync(token);
            DiscoveryStatus = Peers.Count == 0 ? "Enter an IP address to connect directly." : "Select a nearby host or enter its IP address.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Add(Log.LogSeverity.Warning, nameof(FindHostsAsync), ex);
            DiscoveryStatus = "Enter an IP address to connect directly.";
        }
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        var token = lifetime.Token;
        Error = null;
        IsConnecting = true;
        try
        {
            var endpoint = LibraryNetworkClient.ParseAddress(Address);
            var code = Pin?.Trim() ?? "";
            if (code.Length != 0 && (code.Length != 4 || !code.All(char.IsAsciiDigit)))
                throw new ArgumentException("Enter the four-digit PIN shown on the host.");
            var connection = new LibraryNetworkClient(endpoint, code.Length > 0 ? code : null);
            var entries = await connection.ReadCatalogAsync(token);
            token.ThrowIfCancellationRequested();
            LoadCatalog(entries);
            client = connection;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Error = ex.Message; }
        finally { IsConnecting = false; }
    }

    internal void LoadCatalog(IEnumerable<LibraryNetworkEntry> entries)
    {
        var matched = new List<(Mod Mod, string? Library)>();
        var needsRetail = false;
        var retailInstalled = LibraryTransferPolicy.HasInstalledRetail();
        foreach (var entry in entries)
        {
            var key = entry.Key;
            var installed = key.Type switch
            {
                ModType.dlc => Knossos.GetInstalledDlc(key.Id, key.Version) != null,
                ModType.engine => Knossos.GetInstalledBuild(key.Id, key.Version) != null,
                _ => Knossos.GetInstalledMod(key.Id, key.Version) != null
            };
            if (installed) continue;
            var mod = new Mod { id = key.Id, title = entry.Title, version = key.Version, type = key.Type, parent = entry.Parent, devMode = entry.Developer };
            if (target != null)
            {
                if (mod.type != ModType.dlc) continue;
                mod.packages = [new() { name = DeveloperDlc.Core, dependencies = entry.DlcTargets }];
                if (!DeveloperDlc.MatchesTarget(mod, target)) continue;
            }
            if (LibraryTransferPolicy.IsRetail(mod)) continue;
            if (!retailInstalled && LibraryTransferPolicy.RequiresRetail(mod.parent))
            {
                needsRetail = true;
                continue;
            }
            if (mod.type is ModType.mod or ModType.tc or ModType.engine or ModType.dlc) matched.Add((mod, entry.Library));
        }

        CatalogStatus = needsRetail && matched.Count == 0 ? "Install FreeSpace 2 Retail to see the releases that require it." : null;
        Catalog = new LibraryExportCatalogViewModel(matched, matched.Select(entry => entry.Library).OfType<string>().Distinct(), SelectionChanged);
    }

    [RelayCommand]
    private void ChangeHost()
    {
        Catalog = null;
        client = null;
        CatalogStatus = null;
    }

    private void SelectionChanged()
    {
        OnPropertyChanged(nameof(CanContinue));
        OnPropertyChanged(nameof(SelectionSummary));
    }

    public void Dispose() { lifetime.Cancel(); lifetime.Dispose(); }
}
