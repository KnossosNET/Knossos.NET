using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Knossos.NET.Classes.Mods;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.Templates.Mods;

namespace Knossos.NET.Views.Templates.Mods;

public sealed record ModCardStrip(ArraySegment<ViewModelBase> Cards);

public partial class ModBrowserResults : UserControl
{
    public static readonly StyledProperty<ViewModelBase[]?> ResultsProperty =
        AvaloniaProperty.Register<ModBrowserResults, ViewModelBase[]?>(nameof(Results));

    public static readonly StyledProperty<bool> ListModeProperty =
        AvaloniaProperty.Register<ModBrowserResults, bool>(nameof(ListMode));

    public ViewModelBase[]? Results
    {
        get => GetValue(ResultsProperty);
        set => SetValue(ResultsProperty, value);
    }

    public bool ListMode
    {
        get => GetValue(ListModeProperty);
        set => SetValue(ListModeProperty, value);
    }

    private int columns;
    private long scrollQuietAfter;
    private NebulaThumbnailCache? nebulaThumbnails;
    private NebulaThumbnailCache? waitingForNebulaViewport;

    public ModBrowserResults()
    {
        InitializeComponent();
        ResultsList.AddHandler(ScrollViewer.ScrollChangedEvent, OnScrollChanged);
        ResultsList.AddHandler(InputElement.PointerWheelChangedEvent, OnPointerWheelChanged, RoutingStrategies.Tunnel);
        ResultsList.ContainerPrepared += (_, _) =>
        {
            if (nebulaThumbnails != null) DeferArtwork();
        };
        SizeChanged += (_, _) =>
        {
            UpdateItems(force: false);
            if (nebulaThumbnails != null) DeferArtwork();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateNebulaThumbnailCache();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ReleaseNebulaThumbnails();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree()) UpdateNebulaThumbnailCache();
    }

    private void UpdateNebulaThumbnailCache()
    {
        if (DataContext is not NebulaModListViewModel)
        {
            ReleaseNebulaThumbnails();
            return;
        }

        nebulaThumbnails ??= new NebulaThumbnailCache();
        DeferArtwork();
    }

    private void ReleaseNebulaThumbnails()
    {
        nebulaThumbnails?.Dispose();
        nebulaThumbnails = null;
    }

    private async Task LoadNebulaViewportAsync(NebulaThumbnailCache cache)
    {
        waitingForNebulaViewport = cache;
        var token = cache.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await WaitForScrollIdleAsync(token);
                // Let the virtualizing panel finish recycling before taking the snapshot.
                await Dispatcher.Yield(DispatcherPriority.Background);
                token.ThrowIfCancellationRequested();
                if (Volatile.Read(ref scrollQuietAfter) > Environment.TickCount64) continue;

                cache.LoadViewport(ResultsList.GetVisualDescendants()
                    .OfType<NebulaModCardView>()
                    .Select(card => card.DataContext).OfType<NebulaModCardViewModel>().Distinct().ToArray());
                return;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(waitingForNebulaViewport, cache)) waitingForNebulaViewport = null;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if ((change.Property == ResultsProperty || change.Property == ListModeProperty) && ResultsList != null)
        {
            UpdateItems(force: true);
            if (nebulaThumbnails != null) DeferArtwork();
        }
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.OffsetDelta.X != 0 || e.OffsetDelta.Y != 0)
            DeferArtwork();
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.X != 0 || e.Delta.Y != 0) DeferArtwork();
    }

    private void DeferArtwork()
    {
        Volatile.Write(ref scrollQuietAfter, Environment.TickCount64 + 150);
        if (nebulaThumbnails is not { } cache) return;
        cache.ViewportMoving();
        if (!ReferenceEquals(waitingForNebulaViewport, cache)) _ = LoadNebulaViewportAsync(cache);
    }

    internal async Task WaitForScrollIdleAsync(CancellationToken token)
    {
        while (Volatile.Read(ref scrollQuietAfter) - Environment.TickCount64 is > 0 and var delay)
            await Task.Delay((int)delay, token).ConfigureAwait(false);
    }

    private void UpdateItems(bool force)
    {
        // Virtualize complete rows in both layouts. Each card row references a slice
        // of the same result array and contains only as many cards as fit on screen.
        var count = ListMode ? 0 : Math.Max(1, (int)((Bounds.Width - 14 - 8 + 6) / (154 + 6)));
        if (!force && columns == count) return;
        columns = count;
        var items = Results ?? [];
        if (ListMode)
        {
            ResultsList.ItemsSource = items;
            return;
        }

        var strips = new ModCardStrip[(items.Length + columns - 1) / columns];
        for (var index = 0; index < strips.Length; index++)
        {
            var start = index * columns;
            strips[index] = new ModCardStrip(new ArraySegment<ViewModelBase>(items, start, Math.Min(columns, items.Length - start)));
        }
        ResultsList.ItemsSource = strips;
    }
}
