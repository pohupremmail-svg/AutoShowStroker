using Gooner.Core.App;
using Gooner.Core.Data;
using Gooner.Core.Logging;
using Gooner.Core.Media;
using Gooner.Core.Settings;
using Gooner.Core.Tests.Support;
using Gooner.Core.Timing;

namespace Gooner.Core.Tests.App;

// What the conductor tells MediaRatings: a skip, a rewind and the two keys, each about the medium
// on screen when it happened - and nothing while the user is not looking.
public sealed class GoonerAppRatingsTests : IDisposable
{
    private const double Start = 1_800_000_000.0;
    private static readonly string[] Names = ["a.png", "b.png", "c.png", "d.png"];
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("gooner-app-ratings-");
    private readonly FrameClock _clock = new(Start);
    private readonly FakeTime _wall = new();
    private readonly FakeStage _stage = new();
    private readonly UserDataStore _data;
    private readonly JsonSettingsStore _settings;
    private readonly List<string> _files;
    private GoonerApp? _app;

    public GoonerAppRatingsTests()
    {
        _data = new UserDataStore(Path.Combine(_tmp.FullName, "data"));
        _settings = new JsonSettingsStore(new UserDataStore(Path.Combine(_tmp.FullName, "settings")));
        _settings.SetValue("ClimaxHandler/fake_climax_active", false);
        _settings.SetValue("ClimaxHandler/climax_active", false);
        var media = Directory.CreateDirectory(Path.Combine(_tmp.FullName, "media"));
        _files = [.. Names.Select(name =>
        {
            var path = Path.Combine(media.FullName, name);
            File.WriteAllText(path, "content of " + name);
            return path;
        })];
    }

    public void Dispose()
    {
        AppLog.Configure(false, null);
        _tmp.Delete(recursive: true);
    }

    private GoonerApp App => _app ??= new GoonerApp(_stage, _clock, new GoonerAppOptions
    {
        Settings = _settings,
        DataStore = _data,
        Random = new ScriptedRandom(1),
        WallClock = _wall,
    });

    private string Fp(int file) => App.Ratings.Fingerprint(_files[file])!;

    private MediaCounts Counts(int file) => App.Ratings.Counts(Fp(file));

    private void StartSession()
    {
        App.Player.SetPlaylist(_files);
        App.Start();
    }

    private void Wait(double seconds) => _clock.Now += seconds;

    [Fact]
    public void a_skip_counts_against_the_medium_on_screen_not_the_one_after_it()
    {
        StartSession();
        Wait(1);

        App.Next();

        Assert.Equal(1, Counts(0).EarlySkips);
        Assert.Equal(0, Counts(1).EarlySkips);
        Assert.Equal(1, Counts(1).Shows);
    }

    [Fact]
    public void a_skip_after_ten_seconds_is_a_late_one()
    {
        StartSession();
        Wait(MediaRatings.LateSkipSec);

        App.Next();

        Assert.Equal(new MediaCounts(1, 0, 1, 0, 0, 0), Counts(0));
    }

    [Fact]
    public void a_rewind_counts_for_the_medium_brought_back()
    {
        StartSession();
        App.Next();

        App.Previous();

        Assert.Equal(1, Counts(0).Rewinds);
        Assert.Equal(0, Counts(1).Rewinds);
    }

    [Fact]
    public void the_picture_moving_on_by_itself_is_no_skip()
    {
        StartSession();

        App.Player.ShowNext();

        Assert.Equal(0, Counts(0).EarlySkips);
    }

    [Fact]
    public void up_marks_the_medium_on_screen_hot_once_per_showing()
    {
        StartSession();
        var marked = 0;
        App.MarkedHot += () => marked++;

        App.MarkHot();
        App.MarkHot();

        Assert.Equal(1, Counts(0).Hot);
        Assert.Equal(1, marked);
    }

    [Fact]
    public void down_rules_the_medium_out_and_moves_on_without_counting_a_skip()
    {
        StartSession();
        var marked = 0;
        App.MarkedNever += () => marked++;

        App.MarkNever();

        Assert.Equal(1, Counts(0).Never);
        Assert.Equal(0, Counts(0).EarlySkips);
        Assert.Equal(1, Counts(1).Shows);
        Assert.Equal(1, marked);
    }

    [Fact]
    public void the_keys_say_nothing_outside_a_session()
    {
        App.Player.SetPlaylist(_files);

        App.MarkHot();
        App.MarkNever();
        App.Next();

        Assert.Equal(0, App.Ratings.Count);
    }

    // Away - the window minimised or behind another - a showing is not one the user saw.
    [Fact]
    public void nothing_counts_as_seen_while_the_user_is_away()
    {
        StartSession();
        App.SetAttention(false);

        App.Player.ShowNext();
        App.Player.ShowNext();

        Assert.Equal(0, Counts(1).Shows);
        App.SetAttention(true);
        App.Player.ShowNext();
        Assert.Equal(1, Counts(3).Shows);
    }

    [Fact]
    public void after_panic_nothing_counts_as_seen_until_the_user_is_back()
    {
        StartSession();

        App.Panic();
        App.Player.ShowNext();

        Assert.Equal(0, Counts(1).Shows);
        App.SetAttention(true);
        App.Player.ShowNext();
        Assert.Equal(1, Counts(2).Shows);
    }

    [Fact]
    public void the_end_of_a_session_writes_down_what_was_learned()
    {
        StartSession();
        App.Next();

        App.Stop();
        App.AnswerHowItEnded(null);

        Assert.True(File.Exists(_data.PathFor(MediaRatings.DataKey)));
    }

    // Before it would change anything, the player casts no die for it - so a seed plays what it
    // always played.
    [Fact]
    public void the_player_gets_the_weights_only_once_they_have_an_effect()
    {
        StartSession();
        Assert.Null(App.Player.Weight);

        App.MarkHot();

        Assert.NotNull(App.Player.Weight);
        Assert.Equal(App.Ratings.MaxWeight, App.Player.MaxWeight);
        Assert.True(App.Player.Weight!(_files[0]) > 1.0);
    }

    // --- the run-in to a climax: the top shows ---

    private void ClimaxAfter(double seconds)
    {
        _settings.SetValue("ClimaxHandler/climax_active", true);
        _settings.SetValue("ClimaxHandler/climax_only_after_ramp", false);
        _settings.SetValue("ClimaxHandler/min_climax_after", seconds);
        _settings.SetValue("ClimaxHandler/max_climax_after", seconds);
    }

    // Past the threshold, with the files `top` shown far more often than the rest.
    private void Learned(params int[] top)
    {
        for (var i = 0; i < 20; i++)
        {
            App.Ratings.Shown("filler", "filler.png");
            App.Ratings.Skipped("filler", 1);
            App.Ratings.SessionEnded();
        }
        foreach (var file in top)
            for (var i = 0; i < 20; i++)
                App.Ratings.Shown(Fp(file), _files[file]);
    }

    private void MoreFiles(int count)
    {
        var folder = Path.GetDirectoryName(_files[0])!;
        for (var i = 0; i < count; i++)
        {
            var path = Path.Combine(folder, $"more{i:00}.png");
            File.WriteAllText(path, "content of more " + i);
            _files.Add(path);
        }
    }

    // However large the folder: a tenth of a few thousand pictures would be hundreds, and the run-in
    // no different from the rest of the session.
    [Fact]
    public void the_run_in_prefers_the_ten_shown_most_however_large_the_playlist()
    {
        ClimaxAfter(90);
        MoreFiles(56);
        Learned([.. Enumerable.Range(0, 12)]);
        StartSession();

        var shown = ShownWhileRunning(89);

        var runIn = shown.Where(s => s.At > 90 - GoonerApp.RunInSec).Skip(1).Select(s => s.Path).ToList();
        Assert.True(runIn.Count > 8);
        Assert.All(runIn, path => Assert.Contains(path, _files.Take(12)));
        Assert.InRange(runIn.Distinct().Count(), 7, 10);
    }

    private List<(double At, string Path)> ShownWhileRunning(double seconds)
    {
        var shown = new List<(double, string)>();
        App.Player.MediaShown += path => shown.Add((_clock.Now - Start, path));
        var end = _clock.Now + seconds;
        while (_clock.Now < end && App.IsRunning)
        {
            _clock.Now += 1 / 60.0;
            App.Frame();
        }
        return shown;
    }

    [Fact]
    public void before_the_threshold_the_run_in_is_like_any_other_stretch()
    {
        ClimaxAfter(90);
        for (var i = 0; i < 20; i++)
            App.Ratings.Shown(Fp(2), _files[2]);
        StartSession();

        var shown = ShownWhileRunning(89);

        Assert.Contains(shown.Where(s => s.At > 90 - GoonerApp.RunInSec + 5), s => s.Path != _files[2]);
    }

    // Or the top shows would only climb higher for being the top shows.
    [Fact]
    public void a_showing_the_run_in_chose_is_not_counted_as_one()
    {
        ClimaxAfter(90);
        Learned(top: 2);
        var before = App.Ratings.Counts(Fp(2)).Shows;
        StartSession();

        var shown = ShownWhileRunning(89);

        var outside = shown.Count(s => s.Path == _files[2] && s.At <= 90 - GoonerApp.RunInSec);
        Assert.InRange(App.Ratings.Counts(Fp(2)).Shows - before, outside, outside + 1);
    }

    [Fact]
    public void with_learning_off_nothing_is_counted_or_written()
    {
        _settings.SetValue("MediaRatings/learning", "off");
        StartSession();
        App.Next();
        App.MarkHot();

        App.Stop();
        App.AnswerHowItEnded(null);

        Assert.Equal(0, App.Ratings.Count);
        Assert.False(File.Exists(_data.PathFor(MediaRatings.DataKey)));
    }
}
