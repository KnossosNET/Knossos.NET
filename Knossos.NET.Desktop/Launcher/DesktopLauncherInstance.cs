using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Knossos.NET.Classes.Launcher;
using Microsoft.Win32.SafeHandles;

namespace Knossos.NET.Launcher;

internal sealed class DesktopLauncherInstance : IDisposable
{
    private readonly string name;
    private readonly Mutex mutex;
    private readonly CancellationTokenSource stopping = new();
    private readonly Action<string?> activate;
    private Task? listener;

    internal DesktopLauncherInstance(string profile, Action<string?> activate)
    {
        this.activate = activate;
        if (OperatingSystem.IsWindows()) profile = profile.ToUpperInvariant();
        name = "knet-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(profile)))[..32];
        mutex = new Mutex(false, name, new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false });
    }

    internal bool StartOrForward(string? link)
    {
        var timeout = Stopwatch.StartNew();
        do
        {
            if (TryAcquire())
            {
                listener = Task.Run(ListenAsync);
                return true;
            }

            if (TryForwardAsync(link).GetAwaiter().GetResult()) return false;
        }
        while (timeout.Elapsed < TimeSpan.FromSeconds(5));

        Log.Add(Log.LogSeverity.Warning, nameof(DesktopLauncherInstance), "The running Knossos.NET instance did not respond.");
        return false;
    }

    private bool TryAcquire()
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    private async Task<bool> TryForwardAsync(string? link)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await client.ConnectAsync(timeout.Token).ConfigureAwait(false);
            if (OperatingSystem.IsWindows() && GetNamedPipeServerProcessId(client.SafePipeHandle, out var processId))
                AllowSetForegroundWindow(processId);

            var payload = Encoding.UTF8.GetBytes(link ?? "");
            var frame = new byte[sizeof(ushort) + payload.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(frame, (ushort)payload.Length);
            payload.CopyTo(frame, sizeof(ushort));
            await client.WriteAsync(frame, timeout.Token).ConfigureAwait(false);
            var reply = new byte[1];
            await client.ReadExactlyAsync(reply, timeout.Token).ConfigureAwait(false);
            return reply[0] == 1;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            return false;
        }
    }

    private async Task ListenAsync()
    {
        var token = stopping.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
                request.CancelAfter(TimeSpan.FromSeconds(1));
                var header = new byte[sizeof(ushort)];
                await server.ReadExactlyAsync(header, request.Token).ConfigureAwait(false);
                var length = BinaryPrimitives.ReadUInt16LittleEndian(header);
                if (length > LauncherLink.MaxLength) continue;

                var payload = new byte[length];
                await server.ReadExactlyAsync(payload, request.Token).ConfigureAwait(false);
                var link = length == 0 ? null : Encoding.UTF8.GetString(payload);
                if (link != null && !LauncherLink.TryParse(link, out _)) continue;

                await server.WriteAsync(new byte[] { 1 }, request.Token).ConfigureAwait(false);
                activate(link);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                // The next activation gets its own connection.
                if (!token.IsCancellationRequested) await Task.Delay(25).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        stopping.Cancel();
        if (listener != null)
        {
            try { listener.GetAwaiter().GetResult(); }
            finally { mutex.ReleaseMutex(); }
        }
        mutex.Dispose();
        stopping.Dispose();
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
