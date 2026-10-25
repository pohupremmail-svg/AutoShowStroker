using System.Text.Json;
using System.Text.Json.Nodes;
using Gooner.Core.Data;
using Gooner.Core.Localization;
using Gooner.Core.Settings;

namespace Gooner.Core.Media;

// One of the media shown most often, and where it was last seen.
public sealed record TopShow(string Fingerprint, string Path, double Shows);

// What is known about one medium, faded to now.
public sealed record MediaCounts(double Shows, double EarlySkips, double LateSkips, double Rewinds, double Hot, double Never);

// What the app learns about the user's media from what they do anyway: a medium skipped is one
// they did not want, one brought back with a rewind one they did, and the two keys say it outright
// - up for hot, down for never again. Nothing else counts: an edge or a climax is about the last ten
// seconds and mostly about the rhythm, so it says too little about any one picture (the user's
// call, 2026-10-25).
//
// A medium is known by its fingerprint (MediaFingerprint), never by its path. What is kept are the
// raw counts, not a score: the weights are a first guess, and counts let a better guess apply to
// the whole history. Skips and rewinds fade with a half-life, so the list follows a changing taste;
// what was said outright with a key does not.
//
// It takes effect only once there is enough to go on - from the tenth session in which the user
// skipped or rewound anything, ramped in over the ten after it, and for a medium only once it has
// been seen three times. Up and down need no such patience: they were said on purpose.
//
// Two files: the counts (media_ratings), and the last known paths of the media shown most often
// (top_show_paths) - the top fifty only, for the long-term statistics, never the whole library,
// which would be an inventory of the collection. Both are shown and deleted under Privacy & Data.
public sealed class MediaRatings : ISettingsOwner
{
    public static string SettingsGroup => "MediaRatings";

    public const string DataKey = "media_ratings";
    public const string PathsKey = "top_show_paths";

    public const double HalfLifeDays = 120;
    public const int SessionsBeforeEffect = 10;
    public const int RampSessions = 10;
    public const int MinViews = 3;
    public const int TopPaths = 50;
    // A skip after this long on screen is boredom with a long clip rather than a no.
    public const double LateSkipSec = 10;
    // What a medium ruled out comes down to - never nothing, or it could not come back.
    public const double AlmostNever = 0.05;

    private const double EarlySkipPoints = -2;
    private const double LateSkipPoints = -1;
    private const double RewindPoints = 2;
    private const double HotPoints = 3;
    // Views a medium is assumed to have had with nothing said, so one lucky skip tips nothing.
    private const double PriorViews = 5;
    private const double SkippedOutAfter = 2.5;

    public static IReadOnlyDictionary<string, object> Defaults { get; } = new Dictionary<string, object>
    {
        ["learning"] = "gentle",
    };

    public static IReadOnlyList<(string Value, string Label)> LearningChoices { get; } =
    [
        ("off", L10n.N("Off")),
        ("gentle", L10n.N("Gentle")),
        ("strong", L10n.N("Strong")),
    ];

    private sealed class Entry
    {
        public double At;
        public double Shows;
        public double Early;
        public double Late;
        public double Rewinds;
        public double Hot;
        public double Never;
    }

    private readonly UserDataStore? _data;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, Entry> _media = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _paths = new(StringComparer.Ordinal);
    private int _sessionsWithASignal;
    private bool _signalThisSession;

    public MediaRatings(UserDataStore? data, ISettingsStore? settings, TimeProvider? time = null)
    {
        _data = data;
        _time = time ?? TimeProvider.System;
        var fallback = (string)Defaults["learning"];
        var stored = settings?.GetString($"{SettingsGroup}/learning", fallback) ?? fallback;
        Learning = LearningChoices.Any(c => c.Value == stored) ? stored : fallback;
        Key = MediaFingerprint.NewKey();
        Load();
    }

    // off, gentle or strong.
    public string Learning { get; set; }

    private bool On => Learning != "off";

    // This install's key for MediaFingerprint.
    public byte[] Key { get; private set; }

    public string? Fingerprint(string path) => MediaFingerprint.Of(path, Key);

    // How many media anything is known about, and how many of them have a path kept.
    public int Count => _media.Count;
    public int PathCount => _paths.Count;

    // 0 until ten sessions with a signal, 1 ten sessions later.
    public double Ramp => Math.Clamp((_sessionsWithASignal - SessionsBeforeEffect) / (double)RampSessions, 0, 1);

    private double Now => _time.GetUtcNow().ToUnixTimeMilliseconds() / 1000.0;

    // --- what happened ---

    public void Shown(string fingerprint, string path)
    {
        if (!On) return;
        Touch(fingerprint).Shows++;
        _paths[fingerprint] = path;
    }

    public void Skipped(string fingerprint, double secondsUp)
    {
        if (!On) return;
        var entry = Touch(fingerprint);
        if (secondsUp >= LateSkipSec) entry.Late++;
        else entry.Early++;
        _signalThisSession = true;
    }

    public void Rewound(string fingerprint)
    {
        if (!On) return;
        Touch(fingerprint).Rewinds++;
        _signalThisSession = true;
    }

    // The last word counts: up takes back a down, down an up.
    public void MarkedHot(string fingerprint)
    {
        if (!On) return;
        var entry = Touch(fingerprint);
        entry.Hot++;
        entry.Never = 0;
        _signalThisSession = true;
    }

    public void MarkedNever(string fingerprint)
    {
        if (!On) return;
        var entry = Touch(fingerprint);
        entry.Never = 1;
        entry.Hot = 0;
        _signalThisSession = true;
    }

    // Counts the session towards the threshold if anything was said in it, and writes it all down.
    public void SessionEnded()
    {
        if (!On) return;
        if (_signalThisSession) _sessionsWithASignal++;
        _signalThisSession = false;
        Save();
    }

    // --- what it means ---

    public MediaCounts Counts(string fingerprint)
    {
        if (!_media.TryGetValue(fingerprint, out var stored)) return new MediaCounts(0, 0, 0, 0, 0, 0);
        var e = Faded(stored);
        return new MediaCounts(e.Shows, e.Early, e.Late, e.Rewinds, e.Hot, e.Never);
    }

    // Whether any medium would come more or less often than another: past the threshold, or once a
    // key has said so.
    public bool HasEffect => On && (Ramp > 0 || _media.Values.Any(e => e.Hot > 0 || e.Never > 0));

    public double MaxWeight => Learning == "strong" ? 3.0 : 2.0;
    private double MinWeight => Learning == "strong" ? 0.125 : 0.25;
    private double Steepness => Learning == "strong" ? 8.0 : 4.0;

    // How much more or less often than an ordinary one this medium should come: 1 for one nothing
    // is known about.
    public double Weight(string fingerprint)
    {
        if (!On || !_media.TryGetValue(fingerprint, out var stored)) return 1.0;
        var entry = Faded(stored);
        if (entry.Never > 0) return AlmostNever;
        var ramp = Ramp;
        var passive = 0.0;
        if (entry.Shows >= MinViews)
        {
            if (ramp > 0 && entry.Early + entry.Late >= SkippedOutAfter && entry.Rewinds + entry.Hot == 0)
                return AlmostNever;
            passive = EarlySkipPoints * entry.Early + LateSkipPoints * entry.Late + RewindPoints * entry.Rewinds;
        }
        var points = ramp * passive + HotPoints * entry.Hot;
        if (points == 0) return 1.0;
        var score = points / (entry.Shows + PriorViews);
        return Math.Clamp(Math.Exp(Steepness * score), MinWeight, MaxWeight);
    }

    // How often a medium was shown - leaving out the showings it was skipped from at once, and
    // nothing at all for one ruled out with down.
    public double TopShowScore(string fingerprint)
    {
        if (!_media.TryGetValue(fingerprint, out var stored)) return 0;
        var entry = Faded(stored);
        return entry.Never > 0 ? 0 : Math.Max(0, entry.Shows - entry.Early);
    }

    // The media shown most often whose last path is known, most first.
    public IReadOnlyList<TopShow> TopShows(int count) =>
    [
        .. _paths
            .Select(p => new TopShow(p.Key, p.Value, TopShowScore(p.Key)))
            .Where(t => t.Shows > 0)
            .OrderByDescending(t => t.Shows)
            .ThenBy(t => t.Fingerprint, StringComparer.Ordinal)
            .Take(count),
    ];

    // Whether the kept path still leads to that medium - reads the file, so off the window's thread.
    public bool StillLeadsTo(TopShow show)
    {
        ArgumentNullException.ThrowIfNull(show);
        return MediaFingerprint.Of(show.Path, Key) == show.Fingerprint;
    }

    // A path that no longer leads to the medium: the file is gone or something else is there now.
    public void ForgetPath(string fingerprint) => _paths.Remove(fingerprint);

    // --- deleting ---

    // Everything, and a new key - the old fingerprints mean nothing any more.
    public void Clear()
    {
        _media.Clear();
        _paths.Clear();
        _sessionsWithASignal = 0;
        _signalThisSession = false;
        Key = MediaFingerprint.NewKey();
        _data?.Delete(DataKey);
        _data?.Delete(PathsKey);
    }

    public void ClearPaths()
    {
        _paths.Clear();
        _data?.Delete(PathsKey);
    }

    // --- the counts over time ---

    private double Factor(double since) => Math.Pow(0.5, Math.Max(0, Now - since) / (HalfLifeDays * 24 * 3600));

    private Entry Faded(Entry entry)
    {
        var factor = Factor(entry.At);
        return new Entry
        {
            At = Now,
            Shows = entry.Shows * factor,
            Early = entry.Early * factor,
            Late = entry.Late * factor,
            Rewinds = entry.Rewinds * factor,
            Hot = entry.Hot,
            Never = entry.Never,
        };
    }

    // The entry, faded to now and kept, ready to be counted on.
    private Entry Touch(string fingerprint)
    {
        var entry = _media.TryGetValue(fingerprint, out var stored) ? Faded(stored) : new Entry { At = Now };
        _media[fingerprint] = entry;
        return entry;
    }

    // --- on disk ---

    private void Load()
    {
        if (_data?.Load(DataKey) is JsonObject root)
        {
            try
            {
                if (root["key"]?.GetValue<string>() is { } key) Key = Convert.FromBase64String(key);
                _sessionsWithASignal = root["sessions_with_a_signal"]?.GetValue<int>() ?? 0;
                if (root["media"] is JsonObject media)
                    foreach (var (fingerprint, node) in media)
                        if (node is JsonObject e)
                            _media[fingerprint] = new Entry
                            {
                                At = Read(e, "at"),
                                Shows = Read(e, "shows"),
                                Early = Read(e, "early_skips"),
                                Late = Read(e, "late_skips"),
                                Rewinds = Read(e, "rewinds"),
                                Hot = Read(e, "hot"),
                                Never = Read(e, "never"),
                            };
            }
            catch (Exception e) when (e is FormatException or InvalidOperationException)
            {
                // A file this build cannot read starts the learning afresh rather than the app not
                // starting at all.
                _media.Clear();
                _sessionsWithASignal = 0;
                Key = MediaFingerprint.NewKey();
            }
        }
        if (_data?.Load(PathsKey) is JsonObject paths)
            foreach (var (fingerprint, node) in paths)
                if (_media.ContainsKey(fingerprint) && node?.GetValueKind() == JsonValueKind.String)
                    _paths[fingerprint] = node.GetValue<string>();
    }

    private static double Read(JsonObject entry, string name) => entry[name]?.GetValue<double>() ?? 0;

    private void Save()
    {
        if (_data is null) return;
        var media = new JsonObject();
        foreach (var (fingerprint, entry) in _media.OrderBy(m => m.Key, StringComparer.Ordinal))
        {
            var e = new JsonObject { ["at"] = Math.Round(entry.At) };
            Write(e, "shows", entry.Shows);
            Write(e, "early_skips", entry.Early);
            Write(e, "late_skips", entry.Late);
            Write(e, "rewinds", entry.Rewinds);
            Write(e, "hot", entry.Hot);
            Write(e, "never", entry.Never);
            media[fingerprint] = e;
        }
        _data.Save(DataKey, new JsonObject
        {
            ["version"] = 1,
            ["key"] = Convert.ToBase64String(Key),
            ["sessions_with_a_signal"] = _sessionsWithASignal,
            ["media"] = media,
        });

        var kept = TopShows(TopPaths).Select(t => t.Fingerprint).ToHashSet(StringComparer.Ordinal);
        foreach (var fingerprint in _paths.Keys.Where(f => !kept.Contains(f)).ToList())
            _paths.Remove(fingerprint);
        var paths = new JsonObject();
        foreach (var (fingerprint, path) in _paths.OrderBy(p => p.Key, StringComparer.Ordinal))
            paths[fingerprint] = path;
        _data.Save(PathsKey, paths);
    }

    private static void Write(JsonObject entry, string name, double value)
    {
        if (value != 0) entry[name] = Math.Round(value, 4);
    }
}
