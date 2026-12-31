using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Knossos.NET.Classes.Mods;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Knossos.NET.ViewModels.LibraryTransfer;

internal sealed record ExportCatalogHeading(string Title, bool IsSection = false);

internal sealed partial class LibraryExportCatalogViewModel : ViewModelBase
{
    private readonly Action selectionChanged;
    private ExportVersion[] visible = [];
    private bool changingSelection;

    [ObservableProperty] private string search = "";
    [ObservableProperty] private LibraryFilterOption? selectedLibrary;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasResults))] private IReadOnlyList<object> rows = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelection))] private int selectedCount;

    internal IReadOnlyList<ExportVersion> Versions { get; }
    public IReadOnlyList<LibraryFilterOption> Libraries { get; }
    public bool ShowLibraryFilter => Libraries.Count > 1;
    public bool HasResults => Rows.Count > 0;
    public bool HasSelection => SelectedCount > 0;

    internal LibraryExportCatalogViewModel(IEnumerable<Mod> versions, Action selectionChanged) : this(
        versions.Select(mod => (mod, Knossos.GetLibraryForPath(mod.fullPath))), Knossos.GetLibraryPaths(), selectionChanged) { }

    internal LibraryExportCatalogViewModel(IEnumerable<(Mod Mod, string? Library)> versions, IEnumerable<string> libraries, Action selectionChanged)
    {
        this.selectionChanged = selectionChanged;
        selectedLibrary = new LibraryFilterOption(null);
        Libraries = [selectedLibrary, .. libraries.Select(path => new LibraryFilterOption(path))];
        Versions = versions.Select(version => new ExportVersion(version.Mod, false, UpdateSelection) { Library = version.Library })
            .OrderBy(version => version.Mod.devMode)
            .ThenBy(version => Category(version.Mod))
            .ThenBy(version => version.Mod.title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(version => version.Mod.id, StringComparer.Ordinal)
            .ThenBy(version => version.Mod, Comparer<Mod>.Create(Mod.CompareVersionNewerToOlder))
            .ToArray();
        ApplyFilters();
    }

    [RelayCommand]
    private void SelectShown() => SetSelection(visible, true);

    [RelayCommand]
    private void ClearSelection() => SetSelection(Versions, false);

    partial void OnSearchChanged(string value) => ApplyFilters();
    partial void OnSelectedLibraryChanged(LibraryFilterOption? value) => ApplyFilters();

    private void SetSelection(IEnumerable<ExportVersion> versions, bool selected)
    {
        changingSelection = true;
        foreach (var version in versions) version.Selected = selected;
        changingSelection = false;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        if (changingSelection) return;
        SelectedCount = Versions.Count(version => version.Selected);
        selectionChanged();
    }

    private void ApplyFilters()
    {
        var path = SelectedLibrary?.Path;
        var term = Search.Trim();
        visible = Versions.Where(version => (path == null || Knossos.LibraryPathComparer.Equals(path, version.Library)) &&
            (term.Length == 0 || version.Mod.title.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                version.Mod.id.Contains(term, StringComparison.OrdinalIgnoreCase) || version.Mod.version.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        var rows = new List<object>();
        foreach (var section in visible.GroupBy(version => version.Mod.devMode))
        {
            if (section.Key) rows.Add(new ExportCatalogHeading("Developer mode", IsSection: true));
            var groups = section.GroupBy(version => Category(version.Mod)).ToArray();
            foreach (var group in groups)
            {
                if (groups.Length > 1 || group.Key != 0)
                    rows.Add(new ExportCatalogHeading(group.Key switch { 0 => "Mods", 1 => "DLCs", _ => "Engine builds" }));
                rows.AddRange(group);
            }
        }
        Rows = rows;
    }

    private static int Category(Mod mod) => mod.type switch { ModType.dlc => 1, ModType.engine => 2, _ => 0 };
}
