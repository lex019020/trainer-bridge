namespace TrainerBridge.Core;

/// <summary>
/// What the drops of one Bluetooth link mean, fed with its status changes. A drop shorter than the grace is left to the
/// system, which reconnects by itself; a longer one makes a link that was ready lost. During the set-up a drop loses
/// nothing (the set-up fails or goes on by itself), but it spoils the question that was on its way.
/// </summary>
public sealed class LinkWatch(TimeSpan grace, Action lost, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    readonly Lock _lock = new();
    bool _ready;
    /// <summary>The grace running now: every change of the connection ends it, so it fires only after a drop that lasted.</summary>
    CancellationTokenSource? _grace;
    Question? _question;

    sealed class Question
    {
        public bool Dropped;
        public readonly TaskCompletionSource Relinked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>The system says the link is up or down.</summary>
    public void Changed(bool connected)
    {
        lock (_lock)
        {
            EndGrace();
            if (!connected)
            {
                if (_question is { } q) q.Dropped = true;
                if (_ready) StartGrace();
            }
            else if (_question is { Dropped: true } q) q.Relinked.TrySetResult();
        }
    }

    /// <summary>
    /// The set-up is done (or the link is let go). Only from here on a drop counts: on 2026-12-23 the grace of a drop
    /// during the set-up ran out before the D500 came back (it takes 9.6 s), and the good link was thrown away the
    /// moment it was ready, twice.
    /// </summary>
    public void SetReady(bool ready, bool connected)
    {
        lock (_lock)
        {
            EndGrace();
            _ready = ready;
            if (ready && !connected) StartGrace();
        }
    }

    /// <summary>
    /// Asks the device something, and asks again when the link drops and comes back before the answer: Windows keeps the
    /// question of the old link waiting for seconds, although the new link would answer at once (the D500 drops its first
    /// link after 1.7 s and is often back within 0.1 s; the old question took 3 to 4.5 s more to fail).
    /// </summary>
    public async Task<T> AskAsync<T>(Func<CancellationToken, Task<T>> ask, CancellationToken ct, Action? again = null)
    {
        while (true)
        {
            var q = new Question();
            lock (_lock) _question = q;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                var answer = ask(cts.Token);
                if (await Task.WhenAny(answer, q.Relinked.Task) == answer) return await answer;
                cts.Cancel();
                _ = answer.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
            }
            finally { lock (_lock) if (_question == q) _question = null; }
            ct.ThrowIfCancellationRequested();
            again?.Invoke();
        }
    }

    void StartGrace()
    {
        var cts = _grace = new CancellationTokenSource();
        _ = _delay(grace, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) return;
            lock (_lock) if (_grace != cts) return;
            lost();
        }, TaskScheduler.Default);
    }

    void EndGrace()
    {
        _grace?.Cancel();
        _grace?.Dispose();
        _grace = null;
    }
}
