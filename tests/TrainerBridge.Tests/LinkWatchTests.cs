using TrainerBridge.Core;

namespace TrainerBridge.Tests;

/// <summary>Drops of a Bluetooth link, as the D500 made them on 2026-12-11 and 2026-12-23.</summary>
public class LinkWatchTests
{
    static readonly TimeSpan Grace = TimeSpan.FromSeconds(8);

    /// <summary>Graces that run out when the test says so.</summary>
    sealed class Timers
    {
        readonly List<(TaskCompletionSource Done, CancellationToken Ct)> _all = [];
        public Task Delay(TimeSpan t, CancellationToken ct)
        {
            Assert.Equal(Grace, t);
            var done = new TaskCompletionSource();
            ct.Register(() => done.TrySetCanceled(ct));
            _all.Add((done, ct));
            return done.Task;
        }
        public int Running => _all.Count(t => !t.Done.Task.IsCompleted);
        public void RunOut() { foreach (var (done, _) in _all) done.TrySetResult(); }
    }

    static (LinkWatch Watch, Timers Timers, SemaphoreSlim Lost) Make()
    {
        var timers = new Timers();
        var lost = new SemaphoreSlim(0);
        return (new LinkWatch(Grace, () => lost.Release(), timers.Delay), timers, lost);
    }

    [Fact]
    public async Task ALongDropLosesALinkThatWasReady()
    {
        var (watch, timers, lost) = Make();
        watch.Changed(true);
        watch.SetReady(true, connected: true);
        watch.Changed(false);
        Assert.Equal(1, timers.Running);
        timers.RunOut();
        Assert.True(await lost.WaitAsync(5000));
    }

    [Fact]
    public void AShortDropDoesNot()
    {
        var (watch, timers, _) = Make();
        watch.SetReady(true, connected: true);
        watch.Changed(false);
        watch.Changed(true);
        Assert.Equal(0, timers.Running);
    }

    /// <summary>13:42:53 dropped, back after 9.7 s, ready at 13:43:16 and thrown away in the same millisecond.</summary>
    [Fact]
    public void ALongDropDuringTheSetUpDoesNotLoseTheLinkThatCameAfterIt()
    {
        var (watch, timers, _) = Make();
        watch.Changed(true);
        watch.Changed(false);
        Assert.Equal(0, timers.Running);
        watch.Changed(true);
        watch.SetReady(true, connected: true);
        Assert.Equal(0, timers.Running);
    }

    [Fact]
    public async Task ALinkThatIsDownWhenTheSetUpEndsHasTheGraceToComeBack()
    {
        var (watch, timers, lost) = Make();
        watch.Changed(false);
        watch.SetReady(true, connected: false);
        Assert.Equal(1, timers.Running);
        timers.RunOut();
        Assert.True(await lost.WaitAsync(5000));
    }

    [Fact]
    public void LettingTheLinkGoEndsTheGrace()
    {
        var (watch, timers, _) = Make();
        watch.SetReady(true, connected: true);
        watch.Changed(false);
        watch.SetReady(false, connected: false);
        Assert.Equal(0, timers.Running);
    }

    /// <summary>16:57:31.722 dropped, 31.786 back: the question of the first link never got its answer.</summary>
    [Fact]
    public async Task AQuestionIsAskedAgainOnTheNextLink()
    {
        var (watch, _, _) = Make();
        var asked = new List<(TaskCompletionSource<string> Answer, CancellationToken Ct)>();
        int again = 0;
        var secondAsked = new TaskCompletionSource();
        var ask = watch.AskAsync(ct =>
        {
            asked.Add((new TaskCompletionSource<string>(), ct));
            if (asked.Count == 2) secondAsked.SetResult();
            return asked[^1].Answer.Task;
        }, CancellationToken.None, () => again++);

        watch.Changed(true);                                    // the question itself made the first link: still the same one
        Assert.Single(asked);
        watch.Changed(false);
        Assert.False(asked[0].Ct.IsCancellationRequested);      // down: nothing to ask yet
        watch.Changed(true);
        await secondAsked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(asked[0].Ct.IsCancellationRequested);
        asked[1].Answer.SetResult("1826");
        Assert.Equal("1826", await ask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, again);
    }

    [Fact]
    public async Task AFailedAnswerComesBackAsItIs()
    {
        var (watch, _, _) = Make();
        await Assert.ThrowsAsync<IOException>(() => watch.AskAsync<int>(_ => throw new IOException("gone"), CancellationToken.None));
        Assert.Equal(7, await watch.AskAsync(_ => Task.FromResult(7), CancellationToken.None));
    }

    [Fact]
    public async Task GivingUpEndsTheQuestion()
    {
        var (watch, _, _) = Make();
        using var cts = new CancellationTokenSource();
        var ask = watch.AskAsync(async ct => { await Task.Delay(Timeout.Infinite, ct); return 0; }, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ask.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
