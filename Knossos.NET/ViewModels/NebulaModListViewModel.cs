using System;
using System.Collections.Generic;
using Knossos.NET.Classes.Mods;
using Knossos.NET.ViewModels.Templates.Mods;

namespace Knossos.NET.ViewModels;

public partial class NebulaModListViewModel : ModBrowserViewModel
{
    private readonly Dictionary<string, NebulaModCardViewModel> mods = new(StringComparer.Ordinal);

    protected override IEnumerable<(ViewModelBase Item, Mod Version)> GetCandidates()
    {
        foreach (var card in mods.Values)
            if (card.modJson is { } version) yield return (card, version);
    }

    public void ReloadRepoCommand() => Knossos.ResetBasePath();

    public void ClearView()
    {
        IsLoading = true;
        mods.Clear();
        ClearResults();
    }

    public void AddMod(Mod modJson)
    {
        if (mods.ContainsKey(modJson.id)) return;
        mods.Add(modJson.id, new NebulaModCardViewModel(modJson));
        if (TaskViewModel.Instance is { HasBackgroundWork: true } tasks) RefreshModInstallStatus(tasks, modJson.id);
        ApplyFilters();
    }

    public void AddMods(List<Mod> modList)
    {
        foreach (var mod in modList)
        {
            if (mods.ContainsKey(mod.id)) continue;
            mods.Add(mod.id, new NebulaModCardViewModel(mod));
            if (TaskViewModel.Instance is { HasBackgroundWork: true } tasks) RefreshModInstallStatus(tasks, mod.id);
        }
        IsLoading = false;
        ApplyFilters();
    }

    internal void RefreshModInstallStatus(TaskViewModel tasks, string id)
    {
        if (!mods.TryGetValue(id, out var card)) return;
        var task = tasks.GetModInstallTask(id, card.ModVersion);
        card.InstallStatus = task?.InstallStatus;
        card.CanCancelInstall = task?.CanCancelInstall == true;
    }

    public void RemoveMod(string id)
    {
        if (mods.Remove(id)) ApplyFilters();
    }

    public NebulaModCardViewModel? GetModCardByID(string modId) => mods.GetValueOrDefault(modId);
}
