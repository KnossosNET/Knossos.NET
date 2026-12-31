using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.LibraryTransfer;
using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Knossos.NET.ViewModels.LibraryTransfer;

internal sealed partial class ImportArchiveItem : ViewModelBase
{
    private readonly Action selectionChanged;
    [ObservableProperty] private bool selected;
    [ObservableProperty] private bool importSettings;
    [ObservableProperty] private string? library;
    internal int Index { get; }
    public string Name { get; }
    public string Description { get; }
    public string Status { get; }
    public string RelatedTo { get; }
    public bool HasRelationships => RelatedTo.Length > 0;
    public bool Available => Status.Length == 0;
    public bool HasStatus => !Available;
    public bool HasSettings { get; }
    public IReadOnlyList<string> Libraries { get; }
    public bool ShowLibrary => Libraries.Count > 1;

    internal ImportArchiveItem(LibraryTransferManifest manifest, int index, IEnumerable<TransferRelationship> incoming,
        IReadOnlyList<string> libraries, string defaultLibrary, bool retailInstalled, Action selectionChanged)
    {
        var item = manifest.Items[index];
        this.selectionChanged = selectionChanged;
        Index = index;
        Name = item.Name;
        HasSettings = item.HasSettings;
        Libraries = libraries;
        library = defaultLibrary;
        var kind = item.Type switch
        {
            ModType.engine => "Engine build",
            ModType.dlc => "DLC",
            _ => item.Primary ? "Mod" : "Dependency"
        };
        Description = $"{kind} · {KnUtils.FormatBytes(item.InstalledSize)} installed" +
            (item.Developer ? " · Developer mode" : "") +
            (item.Type == ModType.engine ? item.Executables.Length == 0 ? " · No executables" :
                item.IsCompatible ? " · Compatible" : " · Incompatible" : "");
        Status = LibraryTransferPolicy.GetImportBlock(item, retailInstalled) ??
            (item.IsInstalled ? "Already installed" : !item.IsCompatible ? "No executable for this platform" : "");
        selected = Available;
        var parents = incoming.Select(link => manifest.Items[link.Owner].Name).Distinct().ToArray();
        RelatedTo = parents.Length == 0 ? "" : (item.Type == ModType.dlc ? "Enabled for " : "Required by ") + string.Join(", ", parents);
    }

    partial void OnSelectedChanged(bool value) => selectionChanged();
}

internal sealed record ImportArchiveGroup(string Name, IReadOnlyList<ImportArchiveItem> Items)
{
    internal LibraryImportSource Source { get; init; } = null!;
}

internal sealed partial class LibraryImportViewModel : ViewModelBase
{
    [ObservableProperty] private bool isLoading = true;
    [ObservableProperty] private bool compress;
    [ObservableProperty] private bool? importAll = false;
    [ObservableProperty] private string? allLibraries;
    [ObservableProperty] private IReadOnlyList<ImportArchiveGroup> groups = [];
    [ObservableProperty] private IReadOnlyList<string> errors = [];
    private bool updatingSelection;
    public IReadOnlyList<string> Libraries { get; }
    public bool ShowLibrary => Libraries.Count > 1;
    public bool CanImport => !IsLoading && Groups.SelectMany(group => group.Items).Any(item => item.Available && item.Selected && item.Library != null);

    internal LibraryImportViewModel(IReadOnlyList<string> libraries, string defaultLibrary)
    {
        Libraries = libraries;
        allLibraries = defaultLibrary;
    }

    internal void Load(IReadOnlyList<LibraryImportSource> sources, IReadOnlyList<string> errors, Mod? target)
    {
        var retailInstalled = sources.Any(source => source.Manifest.Items.Any(item => LibraryTransferPolicy.RequiresRetail(item.Parent))) &&
            LibraryTransferPolicy.HasInstalledRetail();
        Groups = sources.Select(source =>
        {
            var incoming = source.Manifest.Relationships.ToLookup(link => link.Item);
            var items = source.Manifest.Items.Select((item, index) => (item, index))
                .Where(entry => target == null || entry.item.MatchesDlcTarget(target))
                .Select(entry => new ImportArchiveItem(source.Manifest, entry.index, incoming[entry.index], Libraries, AllLibraries!, retailInstalled, RefreshSelection)).ToArray();
            return new ImportArchiveGroup(source.Name, items) { Source = source };
        }).Where(group => group.Items.Count > 0).ToArray();
        Errors = Groups.Count == 0 && errors.Count == 0 ? ["No compatible DLCs were found in the selected archives."] : errors;
        IsLoading = false;
        RefreshSelection();
    }

    partial void OnImportAllChanged(bool? value)
    {
        if (updatingSelection) return;
        updatingSelection = true;
        foreach (var item in Groups.SelectMany(group => group.Items).Where(item => item.Available)) item.Selected = value != false;
        updatingSelection = false;
        RefreshSelection();
    }

    partial void OnAllLibrariesChanged(string? value)
    {
        if (value != null)
            foreach (var item in Groups.SelectMany(group => group.Items)) item.Library = value;
        OnPropertyChanged(nameof(CanImport));
    }

    private void RefreshSelection()
    {
        if (updatingSelection) return;
        var available = Groups.SelectMany(group => group.Items).Where(item => item.Available).ToArray();
        updatingSelection = true;
        ImportAll = !available.Any(item => item.Selected) ? false : available.All(item => item.Selected) ? true : null;
        updatingSelection = false;
        OnPropertyChanged(nameof(CanImport));
    }
}
