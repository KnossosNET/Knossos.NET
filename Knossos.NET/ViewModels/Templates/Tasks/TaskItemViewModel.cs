using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Knossos.NET.Classes.Tasks;
using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.ViewModels.Templates.Tasks
{
    public partial class TaskItemViewModel : ViewModelBase
    {
        private bool TaskIsSet { get; set; }
        [ObservableProperty] internal bool cancelButtonVisible;
        [ObservableProperty] internal string? tooltip;
        [ObservableProperty, NotifyPropertyChangedFor(nameof(Detail))] internal string info = string.Empty;
        [ObservableProperty, NotifyPropertyChangedFor(nameof(Detail))] internal bool isQueued;
        [ObservableProperty] internal float progressBarMin;
        [ObservableProperty, NotifyPropertyChangedFor(nameof(HasProgress))] internal float progressBarMax;
        [ObservableProperty] internal float progressCurrent;
        [ObservableProperty] internal string name = string.Empty;
        [ObservableProperty, NotifyPropertyChangedFor(nameof(Status), nameof(ShowDownloadActions), nameof(CanPauseDownload), nameof(CanResumeDownload), nameof(HasCurrentMirror))]
        internal bool cancellationPending;
        [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowDownloadActions), nameof(CanPauseDownload), nameof(CanResumeDownload), nameof(HasCurrentMirror))] internal bool isFileDownloadTask;
        [ObservableProperty] internal bool showProgressText = true;
        [ObservableProperty] internal bool progressIsIndeterminate;
        [ObservableProperty, NotifyPropertyChangedFor(nameof(HasCurrentMirror))] internal string currentMirror = string.Empty;
        [ObservableProperty] internal IBrush? textColor;
        [ObservableProperty, NotifyPropertyChangedFor(nameof(Status))] internal bool isTextTask;
        [ObservableProperty, NotifyPropertyChangedFor(nameof(CanPauseDownload), nameof(CanResumeDownload))]
        internal bool resumeButtonVisible;

        internal bool HasCurrentMirror => ShowDownloadActions && CurrentMirror.Length != 0;
        internal string Detail => showSuccessSummary ? string.Empty : IsQueued ? "In Queue" : Info;
        internal string InstallStatus => InstallCancellationRequested ? "Cancelling…" : IsQueued ? Detail : "Installing…";
        internal bool CanCancelInstall => !IsFinished && !InstallCancellationRequested;
        private bool InstallCancellationRequested => CancellationPending || IsCancelled || ExecutionCancellation?.IsCancellationRequested == true;
        private enum Outcome { Pending, Completed, Cancelled, Failed }

        private Outcome outcome;
        private bool showSuccessSummary;
        internal bool IsCompleted => outcome == Outcome.Completed;
        internal bool IsCancelled => outcome == Outcome.Cancelled;
        internal bool IsFailed => outcome == Outcome.Failed;
        internal bool IsFinished => outcome != Outcome.Pending;
        internal bool HasProgress => !IsFinished && ProgressBarMax > ProgressBarMin;
        internal bool ShowDownloadActions => IsFileDownloadTask && !IsFinished && !CancellationPending;
        internal bool CanPauseDownload => ShowDownloadActions && !ResumeButtonVisible;
        internal bool CanResumeDownload => ShowDownloadActions && ResumeButtonVisible;
        internal string Status => IsFailed ? "Failed" : IsCancelled ? "Cancelled" :
            IsCompleted && !IsTextTask ? "Completed" : CancellationPending ? "Cancelling…" : string.Empty;

        // Child collections belong to the UI thread.
        public ObservableCollection<TaskItemViewModel> TaskList { get; } = new();
        internal Task QueueTurn { get; set; } = Task.CompletedTask;
        internal async Task<bool> WaitForQueueAsync(CancellationToken token)
        {
            if (token.IsCancellationRequested) return false;
            return await WaitForTaskCompletionAsync(QueueTurn.WaitAsync(token), token) && !token.IsCancellationRequested;
        }

        private static async Task<bool> WaitForTaskCompletionAsync(Task work, CancellationToken token)
        {
            await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (work.IsCanceled && token.IsCancellationRequested) return false;

            // Observe faults and cancellation that did not come from this operation.
            await work.ConfigureAwait(false);
            return true;
        }

        private CancellationTokenSource? cancellationTokenSource;
        internal CancellationTokenSource? ExecutionCancellation { get; set; }
        internal string? InstallId { get; init; }
        internal string? InstallVersion { get; init; }
        internal bool ShowsModInstallStatus { get; init; }
        private volatile bool pauseDownload;

        internal void PostProgress(Action update)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsFinished && !CancellationPending) update();
            }, DispatcherPriority.Background);
        }

        private void multiuploaderCallback(string text, int currentPart, int maxParts) => PostProgress(() =>
        {
            ProgressBarMax = maxParts;
            ProgressCurrent = currentPart;
            Info = text;
        });

        private void deCompressionCallback(int progress) => PostProgress(() => ProgressCurrent = progress);
        private void copyCallback(string filename) => PostProgress(() => ReportFileProgress(filename));
        private void compressionCallback(string filename, int maxFiles) => PostProgress(() =>
        {
            ProgressBarMax = maxFiles;
            ReportFileProgress(filename);
        });
        private void extractCallback(string filename, int _, int maxFiles) => compressionCallback(filename, maxFiles);

        private void AdvanceTaskProgress() => AdvanceTaskProgress(1);

        private void AdvanceTaskProgress(int steps)
        {
            ProgressCurrent += steps;
            Info = "Tasks: " + ProgressCurrent + "/" + ProgressBarMax;
        }

        private void ReportFileProgress(string filename)
        {
            ProgressCurrent = filename.Length == 0 ? 0 : ProgressCurrent + 1;
            Info = $"{ProgressCurrent} / {ProgressBarMax}  -  {filename}";
        }

        internal bool CompleteTaskSuccess()
        {
            SetOutcome(Outcome.Completed);
            return true;
        }

        internal void SummarizeSuccess()
        {
            Dispatcher.UIThread.VerifyAccess();
            showSuccessSummary = true;
            OnPropertyChanged(nameof(Detail));
            if (TaskList.Count != 0) TaskList.Clear();
        }

        internal bool CompleteTaskCancellation(string message = "")
        {
            Info = message;
            SetOutcome(Outcome.Cancelled);
            return false;
        }

        internal bool CompleteTaskFailure(string message)
        {
            Info = message;
            SetOutcome(Outcome.Failed);
            return false;
        }

        private void SetOutcome(Outcome value)
        {
            outcome = value;
            IsQueued = false;
            CancelButtonVisible = false;
            CancellationPending = false;
            OnPropertyChanged(nameof(IsCompleted));
            OnPropertyChanged(nameof(IsCancelled));
            OnPropertyChanged(nameof(IsFailed));
            OnPropertyChanged(nameof(IsFinished));
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(HasProgress));
            OnPropertyChanged(nameof(ShowDownloadActions));
            OnPropertyChanged(nameof(CanPauseDownload));
            OnPropertyChanged(nameof(CanResumeDownload));
            OnPropertyChanged(nameof(HasCurrentMirror));
        }

        internal bool CompleteTaskFailure(Exception error, string operation)
        {
            Log.Add(Log.LogSeverity.Error, operation, error.ToString());
            return CompleteTaskFailure(TaskError.Describe(error));
        }

        internal static void RequestCancellation(CancellationTokenSource? source)
        {
            try
            {
                source?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // A directly invoked operation can finish while its cancellation button is still visible.
            }
            catch (AggregateException error)
            {
                Log.Add(Log.LogSeverity.Error, nameof(RequestCancellation), error);
            }
        }

        public void CancelTaskCommand()
        {
            var cancellation = ExecutionCancellation ?? cancellationTokenSource;
            if (IsFinished || CancellationPending || cancellation == null) return;

            CancellationPending = true;
            CancelButtonVisible = false;
            RequestCancellation(cancellation);
        }

        internal void PauseDownloadCommand()
        {
            pauseDownload = true;
            ResumeButtonVisible = true;
        }

        internal void ResumeDownloadCommand()
        {
            pauseDownload = false;
            ResumeButtonVisible = false;
        }

        internal void RestartDownloadCommand()
        {
            var attempt = restartCancellation;
            ResumeDownloadCommand();
            RequestCancellation(attempt);
        }
    }
}
