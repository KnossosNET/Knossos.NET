using Knossos.NET.Classes.ModEditor;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        private async Task<string> ReleaseMod(Mod mod, bool metaUpdate, CancellationTokenSource? cancelSource = null)
        {
            using var ownedCancellation = cancelSource == null ? new CancellationTokenSource() : null;
            try
            {
                if (!TaskIsSet)
                {
                    TaskIsSet = true;
                    ProgressBarMax = 0;
                    ProgressCurrent = 0;
                    ShowProgressText = false;
                    CancelButtonVisible = false;
                    IsTextTask = false;
                    IsFileDownloadTask = false;

                    if (metaUpdate)
                        Name = "Metadata Update";
                    else
                        Name = "Release Mod";

                    cancellationTokenSource = cancelSource ?? ownedCancellation!;

                    if (cancellationTokenSource.IsCancellationRequested)
                    {
                        CompleteTaskCancellation();
                        return "fail";
                    }

                    var cleanMod = new Mod();
                    cleanMod.id = mod.id;
                    cleanMod.title = mod.title;
                    cleanMod.firstRelease = mod.firstRelease;
                    cleanMod.tile = mod.tile;
                    cleanMod.tileAlt = mod.tileAlt;
                    cleanMod.version = mod.version;
                    if (mod.SupportsTags)
                    {
                        cleanMod.tags = mod.tags;
                    }
                    if (mod.type == ModType.dlc)
                    {
                        cleanMod.type = mod.type;
                        cleanMod.parent = mod.parent;
                    }

                    //Update title and tile image
                    var identityUpdate = await Nebula.UpdateMod(cleanMod);
                    if (cancellationTokenSource.IsCancellationRequested)
                    {
                        CompleteTaskCancellation();
                        return "fail";
                    }
                    if ((mod.type == ModType.dlc || cleanMod.tags != null || cleanMod.tileAlt != null) && identityUpdate != "ok")
                        throw new InvalidOperationException("Mod metadata update failed. " + (identityUpdate ?? "Nebula did not respond."));

                    cleanMod.type = mod.type;
                    cleanMod.parent = mod.parent;
                    cleanMod.cmdline = mod.cmdline == null ? "" : mod.cmdline;
                    cleanMod.description = mod.description == null ? "" : mod.description;
                    cleanMod.lastUpdate = mod.lastUpdate;
                    cleanMod.isPrivate = mod.isPrivate;
                    cleanMod.videos = mod.videos == null ? new string[0] : mod.videos;
                    cleanMod.packages = mod.packages;
                    cleanMod.stability = mod.stability;
                    cleanMod.releaseThread = mod.releaseThread;
                    cleanMod.modFlag = mod.modFlag;
                    cleanMod.banner = mod.banner == null ? "" : mod.banner;
                    cleanMod.screenshots = mod.screenshots == null ? new string[0] : mod.screenshots;
                    cleanMod.attachments = new string[0];
                    cleanMod.members = new List<ModMember>();
                    cleanMod.notes = mod.notes == null ? "" : mod.notes;

                    if (cleanMod.packages != null && cleanMod.packages.Any())
                    {
                        foreach (var pkg in cleanMod.packages)
                        {
                            if (pkg.dependencies == null)
                                pkg.dependencies = new ModDependency[0];
                        }
                    }

                    string? result;

                    if (!metaUpdate)
                    {
                        result = await Nebula.ReleaseMod(cleanMod);
                    }
                    else
                    {
                        result = await Nebula.UpdateMetaData(cleanMod);
                    }

                    if (cancellationTokenSource.IsCancellationRequested)
                    {
                        CompleteTaskCancellation();
                        return "fail";
                    }
                    if (result == null || result != "ok")
                    {
                        if (result != null)
                        {
                            throw new InvalidOperationException("Release Mod failed. Reason: " + result);
                        }
                        else
                        {
                            throw new InvalidOperationException("Release Mod failed for unknown reasons.");
                        }
                    }
                    Info = result;
                    CompleteTaskSuccess();
                    ProgressCurrent = ProgressBarMax;
                    return result;
                }
                else
                {
                    throw new Exception("The task is already set, it cant be changed or re-assigned.");
                }
            }
            catch (OperationCanceledException) when (cancellationTokenSource?.IsCancellationRequested == true)
            {
                CompleteTaskCancellation();
                return "fail";
            }
            catch (Exception ex)
            {
                CompleteTaskFailure(ex, nameof(ReleaseMod));
                return "fail";
            }
        }
    }
}
