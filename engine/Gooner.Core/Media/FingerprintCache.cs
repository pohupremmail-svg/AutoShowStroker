namespace Gooner.Core.Media;

// The fingerprints of the media in the playlist, by path, in memory only.
//
// With `post` - the engine's way onto the window's thread - they are worked out on a worker of
// their own, the playlist in its order and whatever is asked for first: three reads of a file are
// not something a frame waits for, least of all from a slow drive. Until one is there, Known says
// null and the medium counts as one nothing is known about. Without `post` (a test, the harness)
// each is worked out when it is first asked for.
public sealed class FingerprintCache : IDisposable
{
    private readonly Func<string, string?> _fingerprint;
    private readonly Action<Action>? _post;
    // Only ever touched on the window's thread.
    private readonly Dictionary<string, string?> _known = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Action<string>>> _waiting = new(StringComparer.Ordinal);

    // The worker's side, under _lock - a plain object, as the worker waits on it (Monitor.Wait).
    private readonly object _lock = new();
    private readonly LinkedList<string> _queue = new();
    private readonly HashSet<string> _queued = new(StringComparer.Ordinal);
    private readonly Thread? _worker;
    private int _generation;
    private bool _stopping;

    public FingerprintCache(Func<string, string?> fingerprint, Action<Action>? post = null)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        _fingerprint = fingerprint;
        _post = post;
        if (post is null) return;
        _worker = new Thread(Work) { IsBackground = true, Name = "Media fingerprints", Priority = ThreadPriority.BelowNormal };
        _worker.Start();
    }

    // The fingerprint, or null - not worked out yet, or a file that cannot be read.
    public string? Known(string path)
    {
        if (_known.TryGetValue(path, out var fingerprint)) return fingerprint;
        if (_worker is null) return _known[path] = _fingerprint(path);
        Enqueue(path, first: true);
        return null;
    }

    // Runs `then` with the fingerprint as soon as there is one - at once if it is known - and never
    // for a file that has none.
    public void WhenKnown(string path, Action<string> then)
    {
        ArgumentNullException.ThrowIfNull(then);
        if (_known.TryGetValue(path, out var known) || _worker is null)
        {
            if ((known ?? Known(path)) is { } fingerprint) then(fingerprint);
            return;
        }
        if (!_waiting.TryGetValue(path, out var waiting)) _waiting[path] = waiting = [];
        waiting.Add(then);
        Enqueue(path, first: true);
    }

    // The playlist, worked through in its order behind whatever is asked for.
    public void Want(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (_worker is null) return;
        lock (_lock)
        {
            foreach (var path in paths)
                if (!_known.ContainsKey(path) && _queued.Add(path))
                    _queue.AddLast(path);
            Monitor.PulseAll(_lock);
        }
    }

    // Everything forgotten: the key changed, and with it what every fingerprint is.
    public void Clear()
    {
        _known.Clear();
        _waiting.Clear();
        lock (_lock)
        {
            _queue.Clear();
            _queued.Clear();
            _generation++;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _stopping = true;
            Monitor.PulseAll(_lock);
        }
    }

    private void Enqueue(string path, bool first)
    {
        lock (_lock)
        {
            if (_queued.Contains(path))
            {
                if (!first) return;
                _queue.Remove(path);
            }
            _queued.Add(path);
            if (first) _queue.AddFirst(path);
            else _queue.AddLast(path);
            Monitor.PulseAll(_lock);
        }
    }

    private void Work()
    {
        while (true)
        {
            string path;
            int generation;
            lock (_lock)
            {
                while (_queue.Count == 0 && !_stopping) Monitor.Wait(_lock);
                if (_stopping) return;
                path = _queue.First!.Value;
                _queue.RemoveFirst();
                generation = _generation;
            }
            var fingerprint = _fingerprint(path);
            _post!(() => Arrived(path, fingerprint, generation));
        }
    }

    // On the window's thread.
    private void Arrived(string path, string? fingerprint, int generation)
    {
        lock (_lock)
        {
            if (generation != _generation) return;
            _queued.Remove(path);
        }
        _known[path] = fingerprint;
        if (!_waiting.Remove(path, out var waiting) || fingerprint is null) return;
        foreach (var then in waiting) then(fingerprint);
    }
}
