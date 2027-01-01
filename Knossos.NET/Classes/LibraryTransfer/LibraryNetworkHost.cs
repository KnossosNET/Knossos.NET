using Avalonia.Threading;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.Tasks;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.LibraryTransfer;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.LibraryTransfer;

internal static class LibraryNetworkHost
{
    private static readonly object gate = new();
    private static LibraryNetworkServer? server;
    internal static string Pin { get; } = RandomNumberGenerator.GetInt32(1000, 10000).ToString(CultureInfo.InvariantCulture);
    internal static string? Error { get; private set; }

    internal static string Addresses
    {
        get
        {
            var addresses = GetLocalAddresses().Select(address => new IPEndPoint(address, LibraryNetworkProtocol.Port).ToString()).ToArray();
            return addresses.Length > 0 ? string.Join(", ", addresses) : "Port " + LibraryNetworkProtocol.Port;
        }
    }

    internal static IPAddress[] GetLocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
                .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses).Select(entry => entry.Address)
                .Where(address => !IPAddress.IsLoopback(address) && LibraryNetworkProtocol.IsLocal(address)).Distinct().ToArray();
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException) { return []; }
    }

    internal static void Configure(bool enabled, bool requirePin)
    {
        lock (gate)
        {
            Error = null;
            if (!enabled || KnUtils.IsBrowser)
            {
                server?.Dispose();
                server = null;
                return;
            }
            if (server != null)
            {
                server.RequiresPin = requirePin;
                return;
            }
            try { server = new LibraryNetworkServer(Pin, requirePin, CaptureAsync, SendAsync, canAcceptRequests: CanAcceptRequests); }
            catch (Exception ex)
            {
                Error = "Knossos Network could not listen on port " + LibraryNetworkProtocol.Port + ".";
                Log.Add(Log.LogSeverity.Warning, nameof(LibraryNetworkHost), ex);
            }
        }
    }

    private static bool CanAcceptRequests() => !KnUtils.IsAndroid || AndroidHelper.LauncherVisible;

    private static async Task<LibraryExportInventory> CaptureAsync(CancellationToken token)
    {
        await Knossos.WaitForInitialLibraryScanAsync().WaitAsync(token).ConfigureAwait(false);
        return await Dispatcher.UIThread.InvokeAsync(LibraryExportInventory.Capture, DispatcherPriority.Normal, token);
    }

    internal static Task<bool> SendAsync(LibraryExportPlan plan, Stream stream, IPAddress peer, LibraryArchiveCompression compression,
        Func<CancellationToken, Task> beginWrite, CancellationToken token)
        => Dispatcher.UIThread.InvokeAsync(async () =>
        {
            token.ThrowIfCancellationRequested();
            // Check again on the UI thread before registering work with the Android task service.
            if (!CanAcceptRequests()) throw new InvalidDataException(LibraryNetworkServer.HostPausedMessage);
            var tasks = TaskViewModel.Instance ?? throw new InvalidOperationException("The task manager is unavailable.");
            using var operation = new ModInstallOperation(_ => { }, plan.Items.Select(item => item.Mod));
            return await tasks.RunTaskAsync("Sending library content to " + peer, queued: true, (task, cancellation) =>
                Task.Run(async () =>
                {
                    await LibraryTransferArchive.WriteAsync(stream, plan, compression, LibraryTransferWorkflow.CreateProgressReporter(task),
                        cancellation.Token, beginWrite: beginWrite);
                    return true;
                }, cancellation.Token), result => result, false, operation, token: token);
        });
}
