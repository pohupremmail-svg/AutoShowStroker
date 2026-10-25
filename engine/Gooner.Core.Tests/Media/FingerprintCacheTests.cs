using System.Collections.Concurrent;
using Gooner.Core.Media;

namespace Gooner.Core.Tests.Media;

// The fingerprints of the playlist, worked out off the window's thread - three reads of a file are
// not something a frame should wait for (CLAUDE.md: a picture is never read on the main thread).
public sealed class FingerprintCacheTests
{
    private readonly ConcurrentQueue<string> _hashed = new();
    private readonly ConcurrentQueue<Action> _posted = new();

    private string? Fingerprint(string path)
    {
        _hashed.Enqueue(path);
        return path.StartsWith("gone", StringComparison.Ordinal) ? null : "fp-" + path;
    }

    // What the window's thread would run, until `until` holds or a second has passed.
    private void Pump(Func<bool> until)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!until() && DateTime.UtcNow < deadline)
        {
            while (_posted.TryDequeue(out var action)) action();
            Thread.Sleep(1);
        }
        while (_posted.TryDequeue(out var action)) action();
    }

    // --- without a worker (a test, the harness) ---

    [Fact]
    public void without_a_worker_a_fingerprint_is_worked_out_when_asked_for_and_kept()
    {
        using var cache = new FingerprintCache(Fingerprint);

        Assert.Equal("fp-a", cache.Known("a"));
        Assert.Equal("fp-a", cache.Known("a"));
        Assert.Single(_hashed);
    }

    [Fact]
    public void without_a_worker_what_waits_for_a_fingerprint_runs_at_once()
    {
        using var cache = new FingerprintCache(Fingerprint);
        string? got = null;

        cache.WhenKnown("a", fp => got = fp);

        Assert.Equal("fp-a", got);
    }

    [Fact]
    public void a_file_without_a_fingerprint_runs_nothing()
    {
        using var cache = new FingerprintCache(Fingerprint);
        var ran = false;

        cache.WhenKnown("gone.png", _ => ran = true);

        Assert.False(ran);
        Assert.Null(cache.Known("gone.png"));
    }

    // --- with a worker (the engine) ---

    [Fact]
    public void with_a_worker_the_playlist_is_worked_through_in_its_order_off_the_calling_thread()
    {
        var caller = Environment.CurrentManagedThreadId;
        var threads = new ConcurrentBag<int>();
        using var tracked = new FingerprintCache(path => { threads.Add(Environment.CurrentManagedThreadId); return Fingerprint(path); }, _posted.Enqueue);

        tracked.Want(["a", "b", "c"]);
        // Not by asking Known, which would put the one asked for first.
        Pump(() => _hashed.Count == 3);

        Assert.Equal(["a", "b", "c"], _hashed);
        Assert.DoesNotContain(caller, threads);
    }

    [Fact]
    public void with_a_worker_nothing_is_read_on_the_calling_thread_when_asked_for()
    {
        using var cache = new FingerprintCache(Fingerprint, _posted.Enqueue);

        Assert.Null(cache.Known("a"));
        Pump(() => cache.Known("a") is not null);
        Assert.Equal("fp-a", cache.Known("a"));
    }

    [Fact]
    public void what_waits_for_a_fingerprint_runs_on_the_window_thread_once_it_is_there()
    {
        using var cache = new FingerprintCache(Fingerprint, _posted.Enqueue);
        string? got = null;

        cache.WhenKnown("a", fp => got = fp);
        Assert.Null(got);
        Pump(() => got is not null);

        Assert.Equal("fp-a", got);
    }

    [Fact]
    public void forgetting_everything_works_it_out_again()
    {
        using var cache = new FingerprintCache(Fingerprint);
        cache.Known("a");

        cache.Clear();
        cache.Known("a");

        Assert.Equal(2, _hashed.Count);
    }
}
