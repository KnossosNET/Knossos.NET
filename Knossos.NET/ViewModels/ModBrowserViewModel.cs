using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Views;

namespace Knossos.NET.ViewModels;

public abstract partial class ModBrowserViewModel : ViewModelBase
{
    [ObservableProperty]
    internal bool fs2Present = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoResults))]
    internal bool isLoading = true;
    [ObservableProperty]
    internal bool listMode = KnUtils.IsAndroid;
    [ObservableProperty]
    internal bool optionsExpanded = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoResults))]
    internal ViewModelBase[] results = [];
    [ObservableProperty]
    internal string sortString = "Name";
    [ObservableProperty]
    internal string filterString = "No tag filters";

    internal bool HasNoResults => isOpen && refresh == null && !IsLoading && Results.Length == 0;

    protected List<string> TagFilters => MainViewModel.Instance?.tagFilter ?? localTagFilters;

    private readonly List<string> localTagFilters = new();
    private string search = string.Empty;
    private bool isOpen;
    private CancellationTokenSource? refresh;

    internal string Search
    {
        get => search;
        set
        {
            if (SetProperty(ref search, value ?? string.Empty)) ApplyFilters();
        }
    }

    protected abstract IEnumerable<(ViewModelBase Item, Mod Version)> GetCandidates();
    protected virtual bool IsInstalledBrowser => false;

    internal static string TagName(string tag) =>
        Knossos.filterDisplayStrings.TryGetValue(tag.ToLowerInvariant(), out var label)
            ? label
            : CultureInfo.GetCultureInfo("en-US").TextInfo.ToTitleCase(tag.Replace('_', ' '));

    internal void ChangeSort(object sort)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ChangeSort(sort));
            return;
        }

        if (sort is ModSortType value) Knossos.globalSettings.sortType = value;
        else if (sort is string name && Enum.TryParse<ModSortType>(name, out var parsed)) Knossos.globalSettings.sortType = parsed;
        ApplyFilters();
    }

    internal bool IsTagSelected(string tag) => TagFilters.Contains(tag, StringComparer.OrdinalIgnoreCase);

    internal void ToggleFilter(string tag)
    {
        if (!ModTags.IsPresetFilter(tag)) return;
        var filters = TagFilters;
        if (filters.RemoveAll(filter => filter.Equals(tag, StringComparison.OrdinalIgnoreCase)) == 0) filters.Add(tag);
        ApplyFilters();
    }

    public virtual void OpenTab()
    {
        if (MainViewModel.Instance is { } main)
            SetProperty(ref search, main.sharedSearch, nameof(Search));
        if (Knossos.initIsComplete) UpdateFS2InstallButton();
        LoadDisplayPreferences();
        isOpen = true;
        ApplyFilters();
    }

    public void CloseTab()
    {
        if (MainViewModel.Instance is { } main) main.sharedSearch = Search;
        isOpen = false;
        refresh?.Cancel();
    }

    protected void ClearResults()
    {
        refresh?.Cancel();
        Results = [];
    }

    internal void ApplyFilters()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(ApplyFilters);
            return;
        }
        if (!isOpen) return;
        var sort = Knossos.globalSettings.sortType;
        SortString = sort switch
        {
            ModSortType.release => "Release date",
            ModSortType.update => "Update date",
            _ => "Name"
        };
        var filters = TagFilters.ToArray();
        FilterString = filters.Length == 0 ? "No tag filters" :
            string.Join(", ", filters.Take(3).Select(TagName)) + (filters.Length > 3 ? " …" : string.Empty);

        refresh?.Cancel();
        if (!IsLoading) _ = RefreshAsync(Search.Trim(), filters, sort);
        OnPropertyChanged(nameof(HasNoResults));
    }

    private async Task RefreshAsync(string term, string[] filters, ModSortType sort)
    {
        using var request = new CancellationTokenSource();
        refresh = request;
        var token = request.Token;
        try
        {
            // Coalesce typing and batches of library changes before taking the UI-owned snapshot.
            await Task.Delay(60, token);
            var candidates = GetCandidates().ToArray();
            var installed = IsInstalledBrowser;
            var hiddenIds = installed ? Knossos.globalSettings.hiddenModIds.ToHashSet(StringComparer.Ordinal) : null;
            var results = await Task.Run(() =>
            {
                var showHidden = !installed || filters.Contains(nameof(ModTags.Filters.Hidden), StringComparer.OrdinalIgnoreCase);
                var tags = installed ? filters.Where(tag => !tag.Equals(nameof(ModTags.Filters.Hidden), StringComparison.OrdinalIgnoreCase)).ToArray() : filters;
                var matches = new List<(ViewModelBase Item, Mod Version)>(candidates.Length);
                foreach (var candidate in candidates)
                {
                    token.ThrowIfCancellationRequested();
                    var mod = candidate.Version;
                    var availableTags = ModTags.GetBrowserTags(mod).ToArray();
                    if (!showHidden && (hiddenIds?.Contains(mod.id) == true ||
                        availableTags.Contains(nameof(ModTags.Filters.Hidden), StringComparer.OrdinalIgnoreCase))) continue;
                    if (term.Length != 0 && mod.title?.Contains(term, StringComparison.CurrentCultureIgnoreCase) != true &&
                        !ModTags.MatchesTagSearch(availableTags, term)) continue;
                    if (tags.Length != 0 && !tags.Any(tag => availableTags.Contains(tag, StringComparer.OrdinalIgnoreCase))) continue;
                    matches.Add(candidate);
                }
                // OrderBy is stable, keeping the existing order for matching sort keys.
                return matches.OrderBy(match => match.Version, Comparer<Mod>.Create((a, b) => Mod.SortMods(a, b, sort)))
                    .Select(match => match.Item).ToArray();
            }, token);

            if (!token.IsCancellationRequested && !Results.SequenceEqual(results)) Results = results;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Add(Log.LogSeverity.Error, nameof(RefreshAsync), ex);
        }
        finally
        {
            if (refresh == request) refresh = null;
            OnPropertyChanged(nameof(HasNoResults));
        }
    }

    internal void LoadDisplayPreferences()
    {
        ListMode = Knossos.globalSettings.modBrowserListMode ?? KnUtils.IsAndroid;
        OptionsExpanded = Knossos.globalSettings.modBrowserOptionsExpanded;
    }

    internal void ToggleOptions()
    {
        var settings = Knossos.globalSettings;
        OptionsExpanded = settings.modBrowserOptionsExpanded = !OptionsExpanded;
        if (MainViewModel.Instance is { } main)
        {
            if (main.InstalledModsView is { } play) play.OptionsExpanded = OptionsExpanded;
            if (main.NebulaModsView is { } nebula) nebula.OptionsExpanded = OptionsExpanded;
        }
        _ = Task.Run(() => settings.Save(writeIni: false));
    }

    internal void SetLayout(bool list)
    {
        if (ListMode == list) return;
        ListMode = list;
        var settings = Knossos.globalSettings;
        settings.modBrowserListMode = list;
        if (MainViewModel.Instance is { } main)
        {
            if (main.InstalledModsView is { } play) play.ListMode = list;
            if (main.NebulaModsView is { } nebula) nebula.ListMode = list;
        }
        _ = Task.Run(() => settings.Save(writeIni: false));
    }

    internal async void InstallFS2Command()
    {
        var dialog = new Fs2InstallerView();
        dialog.DataContext = new Fs2InstallerViewModel(dialog);
        await dialog.ShowDialog<Fs2InstallerView?>(KnUtils.GetActiveWindow());
        UpdateFS2InstallButton();
    }

    public void UpdateFS2InstallButton() => Fs2Present = Knossos.retailFs2RootFound;
}
