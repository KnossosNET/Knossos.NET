using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.Mods;
using Knossos.NET.ViewModels.Templates.Mods;

namespace Knossos.NET.ViewModels;

public sealed record LibraryFilterOption(string? Path)
{
    public string Name => Path ?? "All libraries";
}

public partial class ModListViewModel : ModBrowserViewModel
{
    private static readonly LibraryFilterOption allLibraries = new(Path: null);
    private readonly Dictionary<string, ModCardViewModel> mods = new(StringComparer.Ordinal);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLibraryFilter))]
    internal IReadOnlyList<LibraryFilterOption> libraryFilters = new[] { allLibraries };

    [ObservableProperty]
    internal LibraryFilterOption? selectedLibraryFilter = allLibraries;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusFilter))]
    internal bool filterDevelopment;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusFilter))]
    internal bool filterUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusFilter))]
    internal bool filterMissingDependencies;

    internal bool HasStatusFilter => FilterDevelopment || FilterUpdates || FilterMissingDependencies;

    internal bool ShowLibraryFilter => LibraryFilters.Count > 2;
    protected override bool IsInstalledBrowser => true;

    protected override IEnumerable<(ViewModelBase Item, Mod Version)> GetCandidates()
    {
        var status = (FilterDevelopment ? ModCardStatus.Development : ModCardStatus.None) |
            (FilterUpdates ? ModCardStatus.UpdateAvailable : ModCardStatus.None) |
            (FilterMissingDependencies ? ModCardStatus.MissingDependencies : ModCardStatus.None);
        foreach (var card in mods.Values)
        {
            if (card.MatchesLibraryFilter && card.ActiveVersion is { } version &&
                (status == ModCardStatus.None || (status & card.Status) != 0))
                yield return (card, version);
        }
    }

    partial void OnFilterDevelopmentChanged(bool value) => ApplyFilters();
    partial void OnFilterUpdatesChanged(bool value) => ApplyFilters();
    partial void OnFilterMissingDependenciesChanged(bool value) => ApplyFilters();

    private void OnCardStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (HasStatusFilter && e.PropertyName == nameof(ModCardViewModel.Status)) ApplyFilters();
    }

    partial void OnSelectedLibraryFilterChanged(LibraryFilterOption? value)
    {
        foreach (var card in mods.Values) card.SetLibraryFilter(value?.Path);
        ApplyFilters();
    }

    public void RefreshLibraryFilter()
    {
        var paths = Knossos.GetLibraryPaths();
        if (LibraryFilters.Skip(1).Select(option => option.Path!).SequenceEqual(paths, Knossos.LibraryPathComparer)) return;

        var previous = SelectedLibraryFilter?.Path;
        LibraryFilters = new[] { allLibraries }.Concat(paths.Select(path => new LibraryFilterOption(path))).ToArray();
        SelectedLibraryFilter = paths.Count > 1
            ? LibraryFilters.FirstOrDefault(option => Knossos.LibraryPathComparer.Equals(option.Path, previous)) ?? allLibraries
            : allLibraries;
    }

    public override void OpenTab()
    {
        RefreshLibraryFilter();
        base.OpenTab();
    }

    public void ResetFilters()
    {
        TagFilters.Clear();
        ApplyFilters();
    }

    public void ClearView()
    {
        IsLoading = true;
        foreach (var card in mods.Values) card.PropertyChanged -= OnCardStatusChanged;
        mods.Clear();
        ClearResults();
        RefreshLibraryFilter();
    }

    internal void CompleteLoad()
    {
        IsLoading = false;
        ApplyFilters();
    }

    public void RunModStatusChecks()
    {
        foreach (var card in mods.Values)
        {
            card.RefreshSpecialIcons();
            _ = card.CheckDependencyActiveVersion();
        }
    }

    public void AddMod(Mod modJson)
    {
        if (mods.TryGetValue(modJson.id, out var card))
        {
            card.AddModVersion(modJson);
        }
        else
        {
            card = new ModCardViewModel(modJson);
            card.SetLibraryFilter(SelectedLibraryFilter?.Path);
            mods.Add(modJson.id, card);
            card.PropertyChanged += OnCardStatusChanged;
        }
        ApplyFilters();
    }

    public void UpdateIsAvailable(string id, bool value) => GetModCardByID(id)?.UpdateIsAvailable(value);

    public void RemoveMod(string id)
    {
        if (!mods.Remove(id, out var card)) return;
        card.PropertyChanged -= OnCardStatusChanged;
        ApplyFilters();
    }

    public void RemoveModVersion(Mod mod)
    {
        if (!mods.TryGetValue(mod.id, out var card)) return;
        if (card.GetNumberOfModVersions() > 1) card.DeleteModVersion(mod);
        else
        {
            RemoveMod(mod.id);
            return;
        }
        ApplyFilters();
    }

    public ModCardViewModel? GetModCardByID(string modId) => mods.GetValueOrDefault(modId);
}
