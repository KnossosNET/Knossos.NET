using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Knossos.NET.Classes.LibraryTransfer;
using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels.LibraryTransfer;

internal sealed partial class ExportVersion(Mod mod, bool selected, Action update) : ViewModelBase
{
    internal Mod Mod { get; } = mod;
    public string Label => Mod.version + (Mod.devMode ? " · Developer mode" : "");
    public string Title => Mod.title + " " + Mod.version;
    public string? Library { get; init; }
    public bool Selected { get => selected; set { if (SetProperty(ref selected, value)) update(); } }
}

internal sealed partial class LibraryExportViewModel : ViewModelBase, IDisposable
{
    [ObservableProperty] private bool dependencies;
    [ObservableProperty] private bool engines;
    [ObservableProperty] private bool dlcs;
    [ObservableProperty] private bool settings;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowXzThreads))]
    private LibraryArchiveCompression compression = LibraryArchiveCompression.Lz4;
    [ObservableProperty] private int xzThreads = Math.Min(Knossos.globalSettings.XzCompressionThreads, LibraryTransferArchive.MaxXzThreads);
    [ObservableProperty] private bool isPicking;
    [ObservableProperty] private string? error;
    [ObservableProperty] private string[] preview = [];
    [ObservableProperty] private string[] warnings = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanExport), nameof(SelectionSummary))] private bool isPlanning;
    private readonly LibraryExportInventory? inventory;
    private CancellationTokenSource? pendingPreview;
    private bool selectingVersions;
    internal LibraryExportPlan? Plan { get; private set; }
    internal Task PreviewTask { get; private set; } = Task.CompletedTask;
    public IReadOnlyList<ExportVersion> Versions { get; }
    public string Heading { get; }
    public LibraryExportCatalogViewModel? Catalog { get; }
    public bool IsBulk => Catalog != null;
    public bool MultipleVersions => Versions.Count > 1;
    public bool CanIncludeDependencies { get; }
    public bool CanIncludeSettings { get; }
    public int MaxXzThreads => LibraryTransferArchive.MaxXzThreads;
    public bool ShowXzThreads => Compression == LibraryArchiveCompression.Xz;
    public bool CanExport => !IsPicking && !IsPlanning && Plan is { Items.Count: > 0 };
    public string SelectionSummary => $"{Catalog?.SelectedCount ?? 0} selected" + (Plan is { Items.Count: > 0 } plan ? $" · {plan.Items.Count} in archive" : "");
    internal string SuggestedFileName => IsBulk ? "knossos-library" : $"{Plan!.Items[0].Mod.id}-{Plan.Items[0].Mod.version}";

    internal LibraryExportViewModel(Mod active, IReadOnlyList<Mod> versions)
    {
        Heading = active.title;
        CanIncludeDependencies = active.type is ModType.mod or ModType.tc;
        CanIncludeSettings = active.type != ModType.engine;
        Versions = versions.Select(mod => new ExportVersion(mod, mod.version == active.version, Refresh)).ToArray();
        Refresh();
    }

    internal LibraryExportViewModel(LibraryExportInventory inventory)
    {
        this.inventory = inventory;
        Heading = "Export library content";
        Catalog = new LibraryExportCatalogViewModel(inventory.Versions, Refresh);
        Versions = Catalog.Versions;
        CanIncludeDependencies = Versions.Any(version => version.Mod.type is ModType.mod or ModType.tc);
        CanIncludeSettings = Versions.Any(version => version.Mod.type != ModType.engine);
    }

    [RelayCommand]
    private void SelectAllVersions()
    {
        selectingVersions = true;
        foreach (var version in Versions) version.Selected = true;
        selectingVersions = false;
        Refresh();
    }

    partial void OnDependenciesChanged(bool value) => Refresh();
    partial void OnEnginesChanged(bool value) => Refresh();
    partial void OnDlcsChanged(bool value) => Refresh();
    partial void OnSettingsChanged(bool value) => Refresh();
    partial void OnIsPickingChanged(bool value) => OnPropertyChanged(nameof(CanExport));

    private void Refresh()
    {
        if (selectingVersions) return;
        Error = null;
        var versions = Versions.Where(version => version.Selected).Select(version => version.Mod).ToArray();
        if (inventory != null)
        {
            pendingPreview?.Cancel();
            UpdatePreview(null);
            IsPlanning = versions.Length > 0;
            PreviewTask = IsPlanning ? RefreshBulkPreviewAsync(versions, inventory, Dependencies, Engines, Dlcs, Settings) : Task.CompletedTask;
            return;
        }
        try
        {
            UpdatePreview(LibraryExportPlan.Create(versions, Dependencies, Engines, Dlcs, Settings));
        }
        catch (Exception ex)
        {
            PreviewFailed(ex);
        }
    }

    private async Task RefreshBulkPreviewAsync(Mod[] versions, LibraryExportInventory inventory, bool dependencies, bool engines, bool dlcs, bool settings)
    {
        using var cancellation = new CancellationTokenSource();
        pendingPreview = cancellation;
        var token = cancellation.Token;
        try
        {
            await Task.Delay(100, token);
            var plan = await Task.Run(() => LibraryExportPlan.Create(versions, dependencies, engines, dlcs, settings, inventory, token), token);
            if (!token.IsCancellationRequested) UpdatePreview(plan);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) PreviewFailed(ex);
        }
        finally
        {
            if (ReferenceEquals(pendingPreview, cancellation))
            {
                pendingPreview = null;
                IsPlanning = false;
            }
        }
    }

    private void UpdatePreview(LibraryExportPlan? plan)
    {
        Plan = plan;
        var incoming = plan?.Relationships.ToLookup(relationship => relationship.Item);
        Preview = plan?.Items.Select((item, index) =>
        {
            var description = $"{item.Mod} · {Kind(item)}" + (item.IncludeSettings ? " · Settings" : "");
            if (!IsBulk || incoming == null) return description;
            foreach (var links in incoming[index].GroupBy(link => link.Kind))
            {
                var label = links.Key == TransferRelationshipKind.EnabledDlc ? "Enabled for " : "Required by ";
                description += "\n" + label + string.Join(", ", links.Select(link => plan.Items[link.Owner].Mod.ToString()).Distinct());
            }
            return description;
        }).ToArray() ?? [];
        Warnings = plan?.Warnings.ToArray() ?? [];
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(SelectionSummary));
    }

    private void PreviewFailed(Exception error)
    {
        Log.Add(Log.LogSeverity.Error, nameof(LibraryExportViewModel), error);
        UpdatePreview(null);
        Error = error.Message;
    }

    public void Dispose() => pendingPreview?.Cancel();

    private static string Kind(LibraryExportItem item) => item.Mod.type switch
    {
        ModType.engine => item.Primary ? "Engine build" : "Engine dependency",
        ModType.dlc => item.Primary ? "DLC" : "Enabled DLC",
        _ => item.Primary ? "Mod" : "Dependency"
    };
}
