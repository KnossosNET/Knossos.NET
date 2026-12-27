using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Knossos.NET.ViewModels.Templates.Mods;

namespace Knossos.NET.Classes.Mods;

/// <summary>Owns one Nebula view's thumbnails. Only a settled viewport can start or publish loads.</summary>
internal sealed class NebulaThumbnailCache : IDisposable
{
    private const int MaxEntries = 256;
    private const int DecodeWidth = 150;
    private readonly long byteLimit = (KnUtils.IsAndroid ? 12L : 24L) * 1024 * 1024;
    private readonly CancellationTokenSource lifetime = new();
    private readonly LinkedList<Entry> leastRecent = new();
    private readonly Dictionary<NebulaModCardViewModel, LinkedListNode<Entry>> entries = new();
    private NebulaModCardViewModel[]? pendingViewport;
    private Entry? deferred;
    private long cachedBytes;
    private int viewportRevision;
    private bool loading;
    private bool disposed;

    internal CancellationToken Token { get; }

    public NebulaThumbnailCache() => Token = lifetime.Token;

    private sealed record Entry(NebulaModCardViewModel Card, Bitmap? Bitmap)
    {
        public long Bytes => Bitmap is { PixelSize: var size } ? (long)size.Width * size.Height * 4 : 0;
    }

    internal void ViewportMoving()
    {
        viewportRevision++;
        pendingViewport = null;
    }

    internal void LoadViewport(NebulaModCardViewModel[] cards)
    {
        pendingViewport = cards;
        if (!loading) _ = LoadPendingAsync();
    }

    private async Task LoadPendingAsync()
    {
        loading = true;
        var token = Token;
        try
        {
            while (!token.IsCancellationRequested && pendingViewport is { } cards)
            {
                pendingViewport = null;
                var revision = viewportRevision;

                // Keep the current viewport's cached cards ahead of off-screen cards.
                foreach (var card in cards) MarkUsed(card);

                if (deferred is { } completed)
                {
                    deferred = null;
                    Store(completed);
                }

                foreach (var card in cards)
                {
                    if (revision != viewportRevision || token.IsCancellationRequested) break;
                    if (entries.ContainsKey(card) || card.Artwork is not { } artwork) continue;

                    var bitmap = await ReadAsync(artwork, token);
                    if (token.IsCancellationRequested)
                    {
                        bitmap?.Dispose();
                        break;
                    }

                    var entry = new Entry(card, bitmap);
                    if (revision != viewportRevision)
                    {
                        // Let the single ongoing load finish, but don't update images or
                        // evict anything while the user is moving through the catalog.
                        deferred = entry;
                        break;
                    }

                    Store(entry);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Add(Log.LogSeverity.Warning, nameof(NebulaThumbnailCache), ex);
        }
        finally
        {
            loading = false;
            if (disposed) lifetime.Dispose();
        }
    }

    private async Task<Bitmap?> ReadAsync(ModArtwork artwork, CancellationToken token)
    {
        try
        {
            return await Task.Run(() => artwork.DecodeBitmapAsync(DecodeWidth, token), token);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Log.Add(Log.LogSeverity.Warning, nameof(NebulaThumbnailCache), ex);
            return null;
        }
    }

    private void MarkUsed(NebulaModCardViewModel card)
    {
        if (!entries.TryGetValue(card, out var node)) return;
        leastRecent.Remove(node);
        leastRecent.AddLast(node);
    }

    private void Store(Entry entry)
    {
        if (entry.Bytes > byteLimit)
        {
            entry.Bitmap?.Dispose();
            entry = entry with { Bitmap = null };
        }

        while (entries.Count >= MaxEntries || cachedBytes + entry.Bytes > byteLimit)
            EvictOldest();

        entries.Add(entry.Card, leastRecent.AddLast(entry));
        cachedBytes += entry.Bytes;
        entry.Card.Thumbnail = entry.Bitmap;
    }

    private void EvictOldest()
    {
        var node = leastRecent.First!;
        var entry = node.Value;
        leastRecent.RemoveFirst();
        entries.Remove(entry.Card);
        cachedBytes -= entry.Bytes;
        if (ReferenceEquals(entry.Card.Thumbnail, entry.Bitmap)) entry.Card.Thumbnail = null;
        entry.Bitmap?.Dispose();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        lifetime.Cancel();
        pendingViewport = null;
        deferred?.Bitmap?.Dispose();
        deferred = null;
        while (leastRecent.Count > 0) EvictOldest();
        if (!loading) lifetime.Dispose();
    }
}
