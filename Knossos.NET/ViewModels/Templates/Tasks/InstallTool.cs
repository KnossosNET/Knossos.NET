using Avalonia.Threading;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Threading;
using Knossos.NET.Classes.ModEditor;
using System.Diagnostics;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        public async Task<bool> InstallTool(Tool tool, Tool? updateFrom, Action<bool> finishedCallback, CancellationTokenSource? cancelSource = null)
        {
            using var ownedCancellation = cancelSource == null ? new CancellationTokenSource() : null;
            try
            {
                if (!TaskIsSet)
                {
                    TaskIsSet = true;
                    ProgressBarMax = 2;
                    ProgressCurrent = 0;
                    ShowProgressText = false;
                    CancelButtonVisible = true;
                    IsTextTask = false;
                    Name = "Install Tool: " + tool.name;
                    if (updateFrom != null)
                    {
                        Name = "Update Tool: " + tool.name;
                    }

                    cancellationTokenSource = cancelSource ?? ownedCancellation!;

                    Info = "In Queue";
                    if (!await WaitForQueueAsync(cancellationTokenSource.Token)) return CompleteTaskCancellation();

                    var libPath = Knossos.GetKnossosLibraryPath();

                    if (string.IsNullOrEmpty(libPath))
                        throw new IOException("Choose a library in Settings before installing tools.");

                    var toolPath = Path.Combine(libPath, "tools", tool.name);
                    if (updateFrom != null)
                    {
                        toolPath += "_tool_update";
                    }

                    Directory.CreateDirectory(toolPath);

                    try
                    {
                        File.Create(toolPath + Path.DirectorySeparatorChar + "knossos_net_download.token").Close();
                    }
                    catch { }


                    //Download
                    if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();

                    Info = "Tasks: " + ProgressCurrent + "/" + ProgressBarMax;

                    var url = tool.GetDownloadURL();

                    if (url == null)
                        throw new InvalidOperationException("There is no download for this tool on this platform.");

                    var fileName = Path.GetFileName(url);
                    var fileFullPath = toolPath + Path.DirectorySeparatorChar + fileName;
                    var fileTask = new TaskItemViewModel();
                    await Dispatcher.UIThread.InvokeAsync(() => TaskList.Insert(0, fileTask));
                    var result = await fileTask.DownloadFile(url, fileFullPath, "Downloading " + fileName, false, null, cancellationTokenSource);
                    if (cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();
                    if (result != true) throw new IOException(fileName + ": " + fileTask.Info);

                    ProgressCurrent++;

                    Info = "Tasks: " + ProgressCurrent + "/" + ProgressBarMax;

                    var extracted = await ExtractChildArchiveAsync(fileFullPath, fileName, toolPath, cancellationTokenSource);
                    if (!extracted || cancellationTokenSource.IsCancellationRequested) return CompleteTaskCancellation();

                    File.Delete(fileFullPath);

                    try
                    {
                        File.Delete(toolPath + Path.DirectorySeparatorChar + "knossos_net_download.token");
                    }
                    catch { }

                    if (updateFrom != null)
                    {
                        updateFrom.Delete();
                        await Task.Delay(300);
                        var newPath = Path.Combine(libPath, "tools", tool.name);
                        Directory.Move(toolPath, newPath);
                        tool.isFavorite = updateFrom.isFavorite;
                        toolPath = newPath;
                        tool.SaveJson(newPath);
                    }
                    else
                    {
                        tool.SaveJson(toolPath);
                    }

                    Knossos.AddTool(tool);

                    if (KnUtils.IsMacOS)
                    {
                        // Binaries on macOS must be signed as of BigSur (11.0) in order to run
                        // on Apple Silicon. So make sure that at least the main executable is
                        // signed ad-hoc after install.
                        //
                        // NOTE: This will *not* replace an existing signature.
                        // NOTE: This will *not* sign libraries or frameworks! The assumption
                        //       is that more complicated tools will already be signed.

                        var executablePath = tool.GetBestPackage()?.executablePath;

                        if (!string.IsNullOrEmpty(executablePath))
                        {
                            var execPath = Path.Combine(toolPath, executablePath);

                            try
                            {
                                using var process = new Process();
                                process.StartInfo.FileName = "codesign";
                                process.StartInfo.Arguments = $"-s - \"{execPath}\"";
                                process.StartInfo.CreateNoWindow = true;
                                process.Start();
                            }
                            catch (Exception ex)
                            {
                                Log.Add(Log.LogSeverity.Error, "TaskItemViewModel.InstallTool()", ex);
                            }
                        }
                    }

                    ProgressCurrent++;

                    Info = "Tasks: " + ProgressCurrent + "/" + ProgressBarMax;

                    CompleteTaskSuccess();
                    ProgressCurrent = ProgressBarMax;


                    return true;
                }
                else
                {
                    throw new Exception("The task is already set, it cant be changed or re-assigned.");
                }
            }
            catch (OperationCanceledException) when (cancellationTokenSource?.IsCancellationRequested == true)
            {
                return CompleteTaskCancellation();
            }
            catch (Exception ex)
            {
                return CompleteTaskFailure(ex, nameof(InstallTool));
            }
            finally
            {
                CancelButtonVisible = false;
                await Dispatcher.UIThread.InvokeAsync(() => finishedCallback(true));
            }
        }
    }
}
