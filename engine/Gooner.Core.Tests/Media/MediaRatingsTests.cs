using Gooner.Core.Data;
using Gooner.Core.Media;
using Gooner.Core.Settings;
using Gooner.Core.Tests.Support;

namespace Gooner.Core.Tests.Media;

// What the app learns from what the user does anyway: a skip, a rewind, and the two keys that say
// it outright. Fingerprints stand in for media here - the store never sees a file.
public sealed class MediaRatingsTests : IDisposable
{
    private const double Day = 24 * 3600;
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("gooner-ratings-");
    private readonly FakeTime _time = new();
    private readonly UserDataStore _data;

    public MediaRatingsTests() => _data = new UserDataStore(_tmp.FullName);

    public void Dispose() => _tmp.Delete(recursive: true);

    private MediaRatings Ratings(string? learning = null)
    {
        var settings = new JsonSettingsStore(new UserDataStore(Path.Combine(_tmp.FullName, "settings")));
        if (learning is not null)
            settings.SetValue($"{MediaRatings.SettingsGroup}/learning", learning);
        return new MediaRatings(_data, settings, _time);
    }

    // Sessions in which the user did skip something - what the threshold counts.
    private static void SessionsWithASignal(MediaRatings ratings, int count)
    {
        for (var i = 0; i < count; i++)
        {
            ratings.Shown("filler", "filler.png");
            ratings.Skipped("filler", 1);
            ratings.SessionEnded();
        }
    }

    private static void ShownAndSkipped(MediaRatings ratings, string fp, int shown, int skipped, double secondsUp = 1)
    {
        for (var i = 0; i < shown; i++)
        {
            ratings.Shown(fp, $"{fp}.png");
            if (i < skipped) ratings.Skipped(fp, secondsUp);
        }
    }

    // --- before anything is known ---

    [Fact]
    public void an_unknown_medium_weighs_one()
    {
        Assert.Equal(1.0, Ratings().Weight("never-seen"));
    }

    [Fact]
    public void learning_is_on_by_default_and_gentle()
    {
        Assert.Equal("gentle", Ratings().Learning);
    }

    [Fact]
    public void the_counts_of_a_medium_can_be_read_back()
    {
        var ratings = Ratings();
        ShownAndSkipped(ratings, "a", shown: 4, skipped: 1);
        ratings.Skipped("a", MediaRatings.LateSkipSec);
        ratings.Rewound("a");
        ratings.MarkedHot("a");

        Assert.Equal(new MediaCounts(4, 1, 1, 1, 1, 0), ratings.Counts("a"));
        Assert.Equal(new MediaCounts(0, 0, 0, 0, 0, 0), ratings.Counts("unknown"));
    }

    // Until it would change anything, the player casts no die for it.
    [Fact]
    public void it_has_an_effect_once_past_the_threshold_or_once_a_key_was_pressed()
    {
        var ratings = Ratings();
        ShownAndSkipped(ratings, "a", shown: 4, skipped: 1);
        Assert.False(ratings.HasEffect);

        ratings.MarkedHot("a");
        Assert.True(ratings.HasEffect);

        var other = new MediaRatings(new UserDataStore(Path.Combine(_tmp.FullName, "other")), null, _time);
        SessionsWithASignal(other, 11);
        Assert.True(other.HasEffect);
        Assert.False(Ratings("off").HasEffect);
    }

    // --- the threshold ---

    [Fact]
    public void skips_have_no_effect_before_ten_sessions_with_a_signal()
    {
        var ratings = Ratings();
        ShownAndSkipped(ratings, "a", shown: 10, skipped: 5);
        SessionsWithASignal(ratings, 9);

        Assert.Equal(1.0, ratings.Weight("a"));
    }

    [Fact]
    public void the_effect_is_ramped_in_over_the_ten_sessions_after_that()
    {
        var ratings = Ratings();
        ShownAndSkipped(ratings, "a", shown: 10, skipped: 1);

        SessionsWithASignal(ratings, 15);
        var halfway = ratings.Weight("a");
        SessionsWithASignal(ratings, 5);
        var full = ratings.Weight("a");

        Assert.InRange(halfway, full + 0.01, 0.99);
        Assert.Equal(1.0, ratings.Ramp);
    }

    [Fact]
    public void a_session_without_a_skip_or_rewind_does_not_count_towards_the_threshold()
    {
        var ratings = Ratings();
        for (var i = 0; i < 25; i++)
        {
            ratings.Shown("a", "a.png");
            ratings.SessionEnded();
        }

        Assert.Equal(0.0, ratings.Ramp);
    }

    // --- skips and rewinds ---

    [Fact]
    public void a_medium_skipped_more_often_is_shown_less()
    {
        var ratings = Ratings();
        ShownAndSkipped(ratings, "rarely", shown: 10, skipped: 1);
        ShownAndSkipped(ratings, "often", shown: 10, skipped: 2);
        SessionsWithASignal(ratings, 20);

        Assert.True(ratings.Weight("often") < ratings.Weight("rarely"));
        Assert.True(ratings.Weight("rarely") < 1.0);
    }

    [Fact]
    public void a_late_skip_counts_less_than_an_early_one()
    {
        var ratings = Ratings();
        ShownAndSkipped(ratings, "early", shown: 10, skipped: 1, secondsUp: 2);
        ShownAndSkipped(ratings, "late", shown: 10, skipped: 1, secondsUp: MediaRatings.LateSkipSec);
        SessionsWithASignal(ratings, 20);

        Assert.True(ratings.Weight("early") < ratings.Weight("late"));
    }

    [Fact]
    public void skipped_three_times_and_never_rewound_it_almost_never_comes()
    {
        var ratings = Ratings();
        ShownAndSkipped(ratings, "a", shown: 3, skipped: 3);
        SessionsWithASignal(ratings, 20);

        Assert.Equal(MediaRatings.AlmostNever, ratings.Weight("a"));
        Assert.True(MediaRatings.AlmostNever > 0);
    }

    [Fact]
    public void a_medium_seen_fewer_than_three_times_stays_neutral()
    {
        var ratings = Ratings();
        ShownAndSkipped(ratings, "a", shown: 2, skipped: 2);
        SessionsWithASignal(ratings, 20);

        Assert.Equal(1.0, ratings.Weight("a"));
    }

    [Fact]
    public void a_rewound_medium_comes_more_often_up_to_twice()
    {
        var ratings = Ratings();
        for (var i = 0; i < 6; i++)
        {
            ratings.Shown("a", "a.png");
            ratings.Rewound("a");
        }
        SessionsWithASignal(ratings, 20);

        Assert.True(ratings.Weight("a") > 1.0);
        Assert.True(ratings.Weight("a") <= 2.0);
        Assert.Equal(2.0, ratings.MaxWeight);
    }

    [Fact]
    public void strong_reaches_further_both_ways_than_gentle()
    {
        var gentle = Ratings("gentle");
        var strong = new MediaRatings(new UserDataStore(Path.Combine(_tmp.FullName, "other")), null, _time) { Learning = "strong" };
        foreach (var ratings in new[] { gentle, strong })
        {
            ShownAndSkipped(ratings, "skipped", shown: 10, skipped: 2);
            for (var i = 0; i < 6; i++)
            {
                ratings.Shown("rewound", "rewound.png");
                ratings.Rewound("rewound");
            }
            SessionsWithASignal(ratings, 20);
        }

        Assert.True(strong.Weight("skipped") < gentle.Weight("skipped"));
        Assert.True(strong.Weight("rewound") > gentle.Weight("rewound"));
    }

    // --- up and down ---

    [Fact]
    public void up_and_down_act_at_once_without_waiting_for_the_threshold()
    {
        var ratings = Ratings();
        ratings.Shown("hot", "hot.png");
        ratings.MarkedHot("hot");
        ratings.Shown("never", "never.png");
        ratings.MarkedNever("never");

        Assert.True(ratings.Weight("hot") > 1.0);
        Assert.Equal(MediaRatings.AlmostNever, ratings.Weight("never"));
    }

    [Fact]
    public void the_last_word_counts_up_takes_back_a_down_and_down_an_up()
    {
        var ratings = Ratings();
        ratings.Shown("a", "a.png");
        ratings.MarkedNever("a");
        ratings.MarkedHot("a");
        Assert.True(ratings.Weight("a") > 1.0);

        ratings.MarkedNever("a");
        Assert.Equal(MediaRatings.AlmostNever, ratings.Weight("a"));
    }

    // --- time ---

    [Fact]
    public void skips_and_rewinds_fade_but_what_was_said_outright_does_not()
    {
        var ratings = Ratings();
        ShownAndSkipped(ratings, "skipped", shown: 10, skipped: 2);
        ratings.Shown("never", "never.png");
        ratings.MarkedNever("never");
        SessionsWithASignal(ratings, 20);
        var now = ratings.Weight("skipped");

        _time.Now += 2 * MediaRatings.HalfLifeDays * Day;

        Assert.True(ratings.Weight("skipped") > now);
        Assert.Equal(MediaRatings.AlmostNever, ratings.Weight("never"));
    }

    // --- off ---

    [Fact]
    public void off_learns_nothing_and_weighs_everything_alike()
    {
        var ratings = Ratings("off");
        ratings.Shown("a", "a.png");
        ratings.MarkedNever("a");
        SessionsWithASignal(ratings, 20);

        Assert.Equal(1.0, ratings.Weight("a"));
        Assert.Equal(0, ratings.Count);
        Assert.Null(_data.Load(MediaRatings.DataKey));
    }

    // --- kept on disk ---

    [Fact]
    public void what_was_learned_is_still_there_at_the_next_start_under_the_same_key()
    {
        var ratings = Ratings();
        ShownAndSkipped(ratings, "a", shown: 10, skipped: 3);
        SessionsWithASignal(ratings, 20);
        var weight = ratings.Weight("a");

        var again = Ratings();

        Assert.Equal(weight, again.Weight("a"), precision: 9);
        Assert.Equal(ratings.Key, again.Key);
    }

    [Fact]
    public void the_ratings_file_holds_no_path()
    {
        var ratings = Ratings();
        ratings.Shown("a", Path.Combine("C:", "secret", "folder", "a.png"));
        ratings.Skipped("a", 1);
        ratings.SessionEnded();

        Assert.DoesNotContain("secret", File.ReadAllText(_data.PathFor(MediaRatings.DataKey)), StringComparison.Ordinal);
    }

    // --- top shows ---

    [Fact]
    public void top_shows_are_the_media_shown_most_often()
    {
        var ratings = Ratings();
        ShownAndSkipped(ratings, "five", shown: 5, skipped: 0);
        ShownAndSkipped(ratings, "seven", shown: 7, skipped: 0);
        ShownAndSkipped(ratings, "two", shown: 2, skipped: 0);

        Assert.Equal(["seven", "five", "two"], ratings.TopShows(3).Select(t => t.Fingerprint));
        Assert.Equal("seven.png", ratings.TopShows(1)[0].Path);
    }

    [Fact]
    public void an_early_skip_is_not_a_showing_and_a_down_takes_a_medium_off_the_list()
    {
        var ratings = Ratings();
        ShownAndSkipped(ratings, "skipped", shown: 9, skipped: 6);
        ShownAndSkipped(ratings, "kept", shown: 4, skipped: 0);
        ShownAndSkipped(ratings, "ruled-out", shown: 9, skipped: 0);
        ratings.MarkedNever("ruled-out");

        Assert.Equal(["kept", "skipped"], ratings.TopShows(5).Select(t => t.Fingerprint));
    }

    [Fact]
    public void only_the_top_fifty_paths_are_kept_and_in_a_file_of_their_own()
    {
        var ratings = Ratings();
        for (var i = 0; i < 60; i++)
            ShownAndSkipped(ratings, $"m{i:00}", shown: i + 1, skipped: 0);
        ratings.Skipped("m00", 1);
        ratings.SessionEnded();

        var again = Ratings();

        Assert.Equal(MediaRatings.TopPaths, again.PathCount);
        Assert.Equal("m59.png", again.TopShows(1)[0].Path);
        Assert.DoesNotContain("m05.png", File.ReadAllText(_data.PathFor(MediaRatings.PathsKey)), StringComparison.Ordinal);
    }

    [Fact]
    public void a_forgotten_path_leaves_the_list_until_the_medium_is_shown_again()
    {
        var ratings = Ratings();
        ShownAndSkipped(ratings, "a", shown: 3, skipped: 0);

        ratings.ForgetPath("a");
        Assert.Empty(ratings.TopShows(5));

        ratings.Shown("a", "moved.png");
        Assert.Equal("moved.png", ratings.TopShows(5)[0].Path);
    }

    // Checked before a top show is shown: the file at its path may be gone, or another one now.
    [Fact]
    public void a_kept_path_is_checked_against_the_file_it_leads_to_now()
    {
        var ratings = Ratings();
        var path = Path.Combine(_tmp.FullName, "top.png");
        File.WriteAllText(path, "the picture");
        var fingerprint = ratings.Fingerprint(path)!;
        ratings.Shown(fingerprint, path);
        var top = ratings.TopShows(1)[0];

        Assert.True(ratings.StillLeadsTo(top));
        File.WriteAllText(path, "something else now");
        Assert.False(ratings.StillLeadsTo(top));
        File.Delete(path);
        Assert.False(ratings.StillLeadsTo(top));
    }

    // --- deleting ---

    [Fact]
    public void clearing_deletes_both_files_and_draws_a_new_key()
    {
        var ratings = Ratings();
        ShownAndSkipped(ratings, "a", shown: 3, skipped: 1);
        ratings.SessionEnded();
        var key = ratings.Key;

        ratings.Clear();

        Assert.Equal(0, ratings.Count);
        Assert.Empty(ratings.TopShows(5));
        Assert.False(File.Exists(_data.PathFor(MediaRatings.DataKey)));
        Assert.False(File.Exists(_data.PathFor(MediaRatings.PathsKey)));
        Assert.NotEqual(key, ratings.Key);
    }

    [Fact]
    public void clearing_the_paths_keeps_what_was_learned()
    {
        var ratings = Ratings();
        ShownAndSkipped(ratings, "a", shown: 3, skipped: 1);
        ratings.SessionEnded();

        ratings.ClearPaths();

        Assert.Equal(0, ratings.PathCount);
        Assert.Equal(1, ratings.Count);
        Assert.False(File.Exists(_data.PathFor(MediaRatings.PathsKey)));
        Assert.Empty(Ratings().TopShows(5));
    }
}
