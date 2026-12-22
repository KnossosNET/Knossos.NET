using Knossos.NET.ViewModels;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.Tasks
{
    /// <summary>Demonstrates a queued task that reports progress and lets the runner handle outcomes.</summary>
    internal static class ExampleTask
    {
        internal static Task<bool> RunAsync(TaskViewModel tasks, Func<CancellationToken, Task> step) =>
            tasks.RunTaskAsync("Example task", queued: true, async (item, cancellation) =>
            {
                var token = cancellation.Token;
                if (!await item.WaitForQueueAsync(token)) return item.CompleteTaskCancellation();
                item.ProgressBarMax = 1;
                item.Info = "Running example";
                await step(token);
                if (token.IsCancellationRequested) return item.CompleteTaskCancellation();

                item.ProgressCurrent = 1;
                item.Info = "Example finished";
                return true;
            }, result => result, false);
    }
}
