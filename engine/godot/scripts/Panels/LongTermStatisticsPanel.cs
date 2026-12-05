using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Gooner.Core.App;
using Gooner.Core.Localization;
using Gooner.Core.Media;
using Gooner.Core.Panels;
using Gooner.Core.Timing;
using Gooner.Engine.Stage;
using Gooner.Engine.Ui;
using Godot;

namespace Gooner.Engine.Panels;

// LongTermStatisticsDialog: the history across the app's lifetime, from the Statistics menu only - the
// bests as tiles, the chart in a section of its own with its metric picked above it, and the media
// shown most often (MediaRatings' top shows).
public partial class LongTermStatisticsPanel : AppPanel
{
    private const int TopShowTiles = 8;
    private static readonly Vector2 TileSize = new(196, 132);

    private readonly MediaRatings _ratings;
    private readonly VideoThumbnailer _thumbnails;

    public LongTermStatisticsPanel(LongTermStatistics view, MediaRatings ratings, ClockScheduler scheduler)
        : base(L10n.T("Your Long-term Statistics"), new Vector2(960, ratings.TopShows(1).Count > 0 ? 900 : 740))
    {
        _ratings = ratings;
        _thumbnails = new VideoThumbnailer(() =>
        {
            var grabber = new FrameGrabber();
            AddChild(grabber);
            return grabber;
        }, scheduler);
        Body.AddThemeConstantOverride("separation", 12);
        var (bests, bestRows) = Widgets.Section(L10n.T("Your bests"), view.SessionsPlayed);
        var tiles = Widgets.Tiles(view.Bests.Count);
        foreach (var best in view.Bests.Values) tiles.AddChild(Widgets.Tile(best.Label, best.Value));
        bestRows.AddChild(tiles);
        Body.AddChild(bests);

        var chart = new LineChart();
        var selector = new OptionButton { FocusMode = FocusModeEnum.None };
        foreach (var metric in LongTermStatistics.Metrics)
            selector.AddItem(metric.Label);
        void Show(long index)
        {
            var metric = LongTermStatistics.Metrics[(int)index];
            chart.Plot(view.Series(metric.Metric), $"{metric.Label} ({metric.Unit})");
        }
        selector.ItemSelected += Show;
        var (history, rows) = Widgets.Section(L10n.T("Session by session"), trailing: selector);
        var top = ratings.TopShows(TopShowTiles);
        // The chart takes what is left - unless the top shows need the room below it.
        if (top.Count == 0)
        {
            history.SizeFlagsVertical = SizeFlags.ExpandFill;
            rows.SizeFlagsVertical = SizeFlags.ExpandFill;
        }
        rows.AddChild(chart);
        Body.AddChild(history);
        Show(0);

        if (top.Count > 0)
            Body.AddChild(TopShows(top));

        Closed += _thumbnails.CancelAll;
        AddButton(L10n.T("Close"), Close, primary: true);
    }

    // A tile per medium, filled in as its picture is read - off the window's thread, after checking
    // that its path still leads to it. One that does not is dropped, and its path forgotten.
    private PanelContainer TopShows(IReadOnlyList<TopShow> top)
    {
        var (section, rows) = Widgets.Section(L10n.T("Top shows"),
            L10n.T("What came up most often. The less you skip something and the more you rewind to it, the higher it climbs."));
        var grid = new GridContainer { Columns = 4 };
        grid.AddThemeConstantOverride("h_separation", 10);
        grid.AddThemeConstantOverride("v_separation", 10);
        foreach (var show in top)
        {
            var cell = new PanelContainer { ThemeTypeVariation = "Well", CustomMinimumSize = TileSize, TooltipText = Path.GetFileName(show.Path) };
            var picture = new TextureRect
            {
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = MouseFilterEnum.Ignore,
            };
            cell.AddChild(picture);
            grid.AddChild(cell);
            Load(show, cell, picture);
        }
        rows.AddChild(grid);
        return section;
    }

    private void Load(TopShow show, PanelContainer cell, TextureRect picture)
    {
        var video = MediaKinds.Of(show.Path) == MediaKind.Video;
        Task.Run(() =>
        {
            if (!_ratings.StillLeadsTo(show))
            {
                Callable.From(() =>
                {
                    _ratings.ForgetPath(show.Fingerprint);
                    if (IsInstanceValid(cell)) cell.QueueFree();
                }).CallDeferred();
                return;
            }
            if (video)
            {
                Callable.From(() =>
                {
                    if (IsInstanceValid(cell)) _thumbnails.Request(show.Path, (_, image) => Fill(picture, image as Image));
                }).CallDeferred();
                return;
            }
            var image = Stills.Load(show.Path, TileSize);
            Callable.From(() => Fill(picture, image)).CallDeferred();
        });
    }

    private static void Fill(TextureRect picture, Image? image)
    {
        if (!IsInstanceValid(picture) || image is null) return;
        Stills.FitInto(image, TileSize);
        picture.Texture = ImageTexture.CreateFromImage(image);
    }
}
