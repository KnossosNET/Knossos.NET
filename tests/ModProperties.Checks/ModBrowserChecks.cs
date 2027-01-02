using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Knossos.NET.Classes.Settings;
using System.Text.Json;
using Avalonia.VisualTree;
using Knossos.NET.Classes.Mods;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.Templates.Mods;
using Knossos.NET.Views;
using Knossos.NET.Views.Templates.Mods;

static partial class Program
{
    private static void ModBrowserChecks()
    {
        var catalog = new NebulaModListViewModel();
        var mods = Enumerable.Range(0, 200).Select(index => Make($"Catalog mod {index:000}", "1.0.0")).ToList();
        foreach (var mod in mods) mod.tile = "avares://Knossos.NET/Assets/general/NebulaDefault.png";
        catalog.AddMods(mods);
        catalog.OpenTab();

        var view = new NebulaModListView { DataContext = catalog };
        var host = new Window { Width = 340, Height = 660, Content = view };
        try
        {
            host.Show();
            catalog.ListMode = true;
            WaitForBrowser(() => catalog.Results.Length == mods.Count);
            var rows = view.GetVisualDescendants().OfType<NebulaModCardView>().ToArray();
            var list = view.GetVisualDescendants().OfType<ListBox>().Single();
            Check(rows.Length > 0 && rows.Length < mods.Count && rows.All(row => row.ListMode),
                $"phone-width list realizes only nearby mod rows ({rows.Length} of {catalog.Results.Length} matches, viewport {list.Bounds.Size}, panel {list.ItemsPanelRoot?.GetType().Name})");

            var initialViewport = rows.Select(row => (NebulaModCardViewModel)row.DataContext!).ToHashSet();
            var firstMod = (NebulaModCardViewModel)rows[0].DataContext!;
            WaitForBrowser(() => firstMod.Thumbnail != null);
            var firstThumbnail = firstMod.Thumbnail;
            Check(firstThumbnail != null, "Nebula loads the first settled viewport");
            var firstTile = rows[0].FindControl<NebulaThumbnail>("Cover")!;
            firstTile.SetCurrentValue(NebulaThumbnail.SourceProperty, null);
            Check(firstTile.IsMeasureValid, "changing a Nebula thumbnail invalidates rendering without remeasuring the row");
            firstTile.SetCurrentValue(NebulaThumbnail.SourceProperty, firstThumbnail);

            var results = view.GetVisualDescendants().OfType<ModBrowserResults>().Single();
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().Single();
            var properties = rows[0].GetVisualDescendants().OfType<Button>()
                .Single(button => Equals(button.Content, "Properties"));
            var buttonEdge = properties.TranslatePoint(new Point(properties.Bounds.Width, 0), scroll)!.Value.X;
            Check(buttonEdge <= scroll.Bounds.Width - 17, "list actions leave a gutter for the scroll bar");

            scroll.Offset = new Vector(0, 400);
            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            NebulaModCardViewModel[] RealizedMods() => view.GetVisualDescendants().OfType<NebulaModCardView>()
                .Select(card => (NebulaModCardViewModel)card.DataContext!).ToArray();
            Check(RealizedMods().Any(mod => !initialViewport.Contains(mod) && mod.Thumbnail == null),
                "recycling a Nebula row does not start its thumbnail");
            using (var thumbnail = new CancellationTokenSource())
            {
                var idle = results.WaitForScrollIdleAsync(thumbnail.Token);
                Check(!idle.IsCompleted && scroll.Offset.X == 0, "scrolling holds artwork requests and keeps the catalog in a vertical viewport");
                thumbnail.Cancel();
                Pump();
                Check(idle.IsCanceled, "a scroll-idle wait honors cancellation");
            }

            host.MouseWheel(new Point(180, 520), new Vector(1, 0));
            var horizontalIdle = results.WaitForScrollIdleAsync(CancellationToken.None);
            Check(!horizontalIdle.IsCompleted && scroll.Offset.X == 0,
                "a horizontal wheel gesture holds artwork without creating horizontal scroll");
            Pump(horizontalIdle);
            WaitForBrowser(() => RealizedMods().Any(mod => mod.Thumbnail != null && !initialViewport.Contains(mod)));
            var scrolledMod = RealizedMods().FirstOrDefault(mod => mod.Thumbnail != null && !initialViewport.Contains(mod));
            Check(scrolledMod != null, "Nebula loads the new viewport after scrolling stops");
            scroll.Offset = default;
            host.UpdateLayout();
            Pump();
            Check(ReferenceEquals(firstMod.Thumbnail, firstThumbnail) && view.GetVisualDescendants()
                    .OfType<NebulaModCardView>().Any(card => ReferenceEquals(card.DataContext, firstMod) &&
                        ReferenceEquals(card.FindControl<NebulaThumbnail>("Cover")?.Source, firstThumbnail)),
                "returning to a Nebula row reuses its decoded thumbnail");

            var toolbar = view.GetVisualDescendants().OfType<ModBrowserToolbar>().Single();
            var options = toolbar.FindControl<StackPanel>("ViewOptions")!;
            catalog.OptionsExpanded = false;
            Pump();
            Check(!options.IsEffectivelyVisible && toolbar.GetVisualDescendants().OfType<TextBox>().Single().IsEffectivelyVisible,
                "collapsing the options preserves the search and filters row");
            catalog.OptionsExpanded = true;
            Pump();

            var showFilters = toolbar.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Filters"));
            showFilters.Flyout!.ShowAt(showFilters);
            Pump();
            var tags = toolbar.FindControl<WrapPanel>("TagChoices")!;
            Check(tags.Children.OfType<Button>().Select(button => button.Bounds.Y).Distinct().Count() > 1,
                "filter tags wrap inside the phone flyout");
            var filterScroll = toolbar.FindControl<ScrollViewer>("FilterScroll")!;
            Check(tags.Children.OfType<Button>().All(button => button.Bounds.Right <= filterScroll.Viewport.Width + 1),
                "wrapped filter tags stay inside the popup viewport");
            var phoneFilterWidth = tags.Bounds.Width;
            showFilters.Flyout.Hide();

            var search = view.GetVisualDescendants().OfType<TextBox>().Single();
            search.Text = "Catalog mod 02";
            search.Text = "Catalog mod 057";
            WaitForBrowser(() => catalog.Results.Length == 1);
            Check(((NebulaModCardViewModel)catalog.Results.Single()).ID == "Catalog mod 057",
                "the shared search box publishes the latest title match");

            catalog.ListMode = false;
            Pump();
            var card = view.GetVisualDescendants().OfType<NebulaModCardView>().Single();
            var reveal = card.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("catalogReveal"));
            var origin = reveal.TranslatePoint(new Point(reveal.Bounds.Width / 2, reveal.Bounds.Height / 2), host)!.Value;
            var menu = (MenuFlyout)reveal.Flyout!;
            void CheckMenuAnchor(Point point, string source)
            {
                var presenter = menu.Items.OfType<MenuItem>().First().FindAncestorOfType<MenuFlyoutPresenter>()!;
                var actual = presenter.PointToScreen(default);
                var expected = host.PointToScreen(point);
                Check(Math.Abs(actual.X - expected.X) <= 2 && Math.Abs(actual.Y - expected.Y) <= 2,
                    $"the card menu opens at the {source} position ({actual} vs {expected})");
            }

            void Tap(Point point)
            {
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                Pump();
            }

            host.MouseMove(origin);
            Pump();
            var frame = card.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("catalogFrame"));
            Check(frame.BoxShadow.Count > 0 &&
                !reveal.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Actions") &&
                card.FindControl<NebulaThumbnail>("Cover") is { },
                "hover emphasizes the whole card while preserving the full artwork");
            Tap(origin);
            Check(reveal.Flyout?.IsOpen == true, "the first card click opens its actions");
            CheckMenuAnchor(origin, "mouse release");
            Tap(new Point(3, 3));
            Check(reveal.Flyout?.IsOpen == false, "clicking outside closes the card actions");
            Tap(origin);
            Check(reveal.Flyout?.IsOpen == true, "clicking the artwork again only reopens the actions");
            reveal.Flyout?.Hide();
            Pump();
            var touchPoint = reveal.TranslatePoint(new Point(29, 70), host)!.Value;
            using (var touch = host.TouchBegin(touchPoint))
                host.TouchEnd(touch, touchPoint);
            Pump();
            CheckMenuAnchor(touchPoint, "touch");
            menu.Hide();
            Pump();

            using (var swipe = host.TouchBegin(touchPoint))
            {
                var end = touchPoint + new Vector(55, 0);
                host.TouchMove(swipe, end);
                host.TouchEnd(swipe, end);
            }
            Pump();
            Check(!menu.IsOpen, "a swipe inside one card does not open its actions");

            host.Width = 980;
            search.Text = string.Empty;
            WaitForBrowser(() => catalog.Results.Length == mods.Count);
            var cards = view.GetVisualDescendants().OfType<NebulaModCardView>().ToArray();
            Check(cards.Length > rows.Length && cards.Length < mods.Count && cards.All(item => !item.ListMode),
                "desktop cards wrap in rows and virtualize the catalog");
            showFilters.Flyout.ShowAt(showFilters);
            Pump();
            Check(tags.Bounds.Width > phoneFilterWidth, "desktop filters take advantage of the wider viewport");
            showFilters.Flyout.Hide();
            host.Content = null;
            Pump();
            Check(firstMod.Thumbnail == null && scrolledMod?.Thumbnail == null, "leaving Nebula releases its thumbnail cache");
        }
        finally
        {
            catalog.CloseTab();
            host.Close();
        }

        AlternateTileChecks();
        PlayFilterChecks();
        FreespaceLayoutChecks();
    }

    private static void AlternateTileChecks()
    {
        var mod = Make("alternate-tile", "1.0.0");
        mod.tile = "avares://Knossos.NET/Assets/general/NebulaDefault.png";
        mod.tileAlt = mod.tile;
        var play = new ModCardView { DataContext = new ModCardViewModel(mod) };
        var nebula = new NebulaModCardView { DataContext = new NebulaModCardViewModel(mod) };
        var cards = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10 };
        cards.Children.Add(play);
        cards.Children.Add(nebula);
        var host = new Window { Width = 420, Height = 350, Content = cards };
        try
        {
            host.Show();
            Pump();
            foreach (var card in new UserControl[] { play, nebula })
            {
                var alternate = card.FindControl<AlternateModTile>("AlternateTile")!;
                var primary = card.FindControl<Control>("Cover")!;
                Check(alternate.Artwork != null && alternate.Source == null && primary.Opacity == 1,
                    "the alternate tile stays unloaded while the card is idle");

                host.MouseMove(card.TranslatePoint(new Point(30, 40), host)!.Value);
                WaitForBrowser(() => alternate.Source != null);
                Check(alternate.Source != null && primary.Opacity == 0,
                    "mouseover loads the alternate tile and covers the primary tile");

                host.MouseMove(new Point(390, 120));
                Pump();
                Check(alternate.Source == null && primary.Opacity == 1,
                    "leaving the card releases the alternate bitmap and restores the primary tile");
            }
        }
        finally
        {
            host.Close();
        }
    }

    private static void PlayFilterChecks()
    {
        var defaults = JsonSerializer.Deserialize<GlobalSettings>("{}")!;
        var collapsed = JsonSerializer.Deserialize<GlobalSettings>("""{"mod_browser_options_expanded":false}""")!;
        Check(defaults.modBrowserOptionsExpanded && !collapsed.modBrowserOptionsExpanded,
            "settings retain the collapsed toolbar and expand it for older settings files");

        var retail = Make("FS2", "1.20.0");
        retail.title = "Retail FS2";
        retail.modSource = ModSource.local;
        retail.parent = "FS2";
        var fate = Make("FotG_R", "1.1.3");
        fate.title = "Fate of the Galaxy";
        var local = Make("local-example", "1.0.0");
        local.type = ModType.mod;
        local.title = "Long development title for the two-line caption";
        local.tags = "Multiplayer";
        local.devMode = true;

        var model = new ModListViewModel();
        model.AddMod(retail);
        model.AddMod(fate);
        model.AddMod(local);
        model.OpenTab();
        model.CompleteLoad();
        var view = new ModListView { DataContext = model };
        var host = new Window { Width = 850, Height = 630, Content = view };
        try
        {
            host.Show();
            model.OptionsExpanded = true;
            model.ListMode = false;
            WaitForBrowser(() => model.Results.Length == 3);
            var versionPositions = view.GetVisualDescendants().OfType<ModCardView>()
                .Select(card => card.FindControl<TextBlock>("VersionLabel")!.TranslatePoint(default, host)!.Value.Y).ToArray();
            Check(versionPositions.Length == 3 && versionPositions.Max() - versionPositions.Min() < 1,
                "one-line and two-line card titles leave their version and status line aligned");

            var localModel = model.GetModCardByID(local.id)!;
            localModel.IsCustomConfig = true;
            localModel.UpdateAvailable = true;
            localModel.HasMissingDependencies = true;
            Pump();
            var localCard = view.GetVisualDescendants().OfType<ModCardView>().Single(card => card.DataContext == localModel);
            var badges = localCard.GetVisualDescendants().OfType<Border>()
                .Where(border => border.Classes.Contains("catalogStatusBadge") && border.IsEffectivelyVisible).ToArray();
            var tips = new List<string?>();
            foreach (var badge in badges)
            {
                var center = badge.TranslatePoint(new Point(badge.Bounds.Width / 2, badge.Bounds.Height / 2), host)!.Value;
                host.MouseMove(center);
                Pump();
                if (badge.IsPointerOver) tips.Add(ToolTip.GetTip(badge) as string);
            }
            Check(tips.SequenceEqual(new[] { "Custom launch settings", "Development mod", "Update available", "Missing dependencies" }),
                "each status icon exposes its own tooltip above the card action surface");
            var title = localCard.FindControl<TextBlock>("CardTitle")!;
            var titlePoint = title.TranslatePoint(new Point(12, 6), host)!.Value;
            host.MouseMove(titlePoint);
            Pump();
            host.MouseDown(titlePoint, MouseButton.Left);
            host.MouseUp(titlePoint, MouseButton.Left);
            Pump();
            var cardActions = localCard.GetVisualDescendants().OfType<CardActionsButton>().Single();
            Check(cardActions.Flyout?.IsOpen == true, "the card title still opens actions after exposing the status icons");
            cardActions.Flyout?.Hide();
            localModel.UpdateAvailable = false;
            localModel.HasMissingDependencies = false;

            model.ToggleFilter(nameof(ModTags.Filters.Retail_FS2));
            WaitForBrowser(() => model.Results.Length == 1);
            Check(((ModCardViewModel)model.Results.Single()).ID == "FS2", "Retail FS2 matches without a Nebula catalog entry");

            model.ResetFilters();
            model.ToggleFilter(nameof(ModTags.Filters.Total_Conversion));
            WaitForBrowser(() => model.Results is [ModCardViewModel { ID: "FotG_R" }]);
            Check(model.Results is [ModCardViewModel { ID: "FotG_R" }], "an untagged Fate of the Galaxy matches Standalone Game");

            model.ResetFilters();
            model.ToggleFilter(nameof(ModTags.Filters.Multiplayer));
            WaitForBrowser(() => model.Results is [ModCardViewModel { ID: "local-example" }]);
            Check(model.Results is [ModCardViewModel { ID: "local-example" }], "Play also matches tags from the installed metadata");

            model.ResetFilters();
            model.UpdateIsAvailable(fate.id, true);
            var legend = view.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Status filters"));
            legend.Flyout!.ShowAt(legend);
            Pump();
            var toggles = ((StackPanel)((Flyout)legend.Flyout).Content!).Children.OfType<ToggleButton>().ToArray();
            toggles[0].IsChecked = true;
            WaitForBrowser(() => model.Results.Length == 1);
            Check(model.Results is [ModCardViewModel { ID: "local-example" }], "the development status chip filters Play");
            toggles[1].IsChecked = true;
            WaitForBrowser(() => model.Results.Length == 2);
            Check(model.Results.Length == 2, "multiple status chips include matching cards from either status");
            model.UpdateIsAvailable(fate.id, false);
            WaitForBrowser(() => model.Results.Length == 1);
            Check(model.Results is [ModCardViewModel { ID: "local-example" }], "active status filtering reacts to state changes");
            legend.Flyout.Hide();
        }
        finally
        {
            model.ResetFilters();
            model.CloseTab();
            host.Close();
        }
    }

    private static void FreespaceLayoutChecks()
    {
        var view = new FreespaceView { DataContext = new FreespaceViewModel() };
        var host = new Window { Width = 340, Height = 700, Content = view };
        try
        {
            host.Show();
            Pump();
            Point[] Positions() => view.GetVisualDescendants().OfType<FreespaceModCardView>()
                .Take(3).Select(card => card.TranslatePoint(default, view)!.Value).ToArray();

            var phone = Positions();
            Check(phone.Length == 3 && Math.Abs(phone[0].X - 12) < 1 &&
                phone[0].X == phone[1].X && phone[0].Y < phone[1].Y,
                "FreeSpace starts at the left edge with one column on a phone");

            host.Width = 2400;
            Pump();
            var desktop = Positions();
            Check(desktop.Length == 3 && Math.Abs(desktop[0].X - 12) < 1 &&
                desktop[0].X < desktop[1].X && desktop[0].Y == desktop[1].Y &&
                desktop[0].X == desktop[2].X && desktop[0].Y < desktop[2].Y,
                "FreeSpace uses two left-aligned columns even on a very wide desktop");
        }
        finally
        {
            host.Close();
        }
    }

    private static void WaitForBrowser(Func<bool> ready)
    {
        for (int attempt = 0; attempt < 40 && !ready(); attempt++) Pump();
        Pump();
    }
}
