using Deguffer.App.Shell;

namespace Deguffer.App.Tests;

/// <summary>
/// How the About page's starfield hears that windows moved: a drag raises a move for every frame, and
/// the field asks again whether it is covered once for the burst, not once for each move, and never
/// misses the last.
/// </summary>
public sealed class ThrottleTests : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(40);

    /// <summary>Its own, because the other tests' work would decide when a timer on the compositor's thread runs.</summary>
    private readonly DispatcherThread _thread = new();

    public void Dispose() => _thread.Dispose();

    [Fact]
    public async Task ABurstOfPokesRunsOnce()
    {
        var runs = 0;
        var throttle = Make(() => Interlocked.Increment(ref runs));

        Poke(throttle, times: 50);

        await Eventually.HoldsAsync(() => Volatile.Read(ref runs) == 1, "the burst ran");
        await AnyRunStillToComeAsync();

        Assert.Equal(1, Volatile.Read(ref runs));
        GC.KeepAlive(throttle);
    }

    /// <summary>A poke after a run is not swallowed by it: the windows moved again, so the field asks again.</summary>
    [Fact]
    public async Task APokeAfterARunRunsAgain()
    {
        var runs = 0;
        var throttle = Make(() => Interlocked.Increment(ref runs));

        Poke(throttle, times: 1);
        await Eventually.HoldsAsync(() => Volatile.Read(ref runs) == 1, "the first poke ran");

        Poke(throttle, times: 1);
        await Eventually.HoldsAsync(() => Volatile.Read(ref runs) == 2, "the second poke ran");
        GC.KeepAlive(throttle);
    }

    /// <summary>
    /// A window dragged over the field moves for as long as the drag lasts, and the field asks again
    /// during the drag, not only once it ends, so it pauses as soon as it is covered. Ten seconds of
    /// pokes every few milliseconds give a throttle on a loaded machine room to run twice.
    /// </summary>
    [Fact]
    public async Task AStreamOfPokesRunsWhileItLasts()
    {
        var runs = 0;
        var throttle = Make(() => Interlocked.Increment(ref runs));
        var end = DateTime.UtcNow + TimeSpan.FromSeconds(10);

        // Poked far more often than the interval for as long as it takes, so a throttle that waited
        // for the pokes to stop would never run, however slow the machine.
        while (Volatile.Read(ref runs) < 2 && DateTime.UtcNow < end)
        {
            Poke(throttle, times: 1);
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.True(Volatile.Read(ref runs) >= 2, $"Ran {runs} times during the stream.");
        GC.KeepAlive(throttle);
    }

    /// <summary>
    /// A field unloaded calls off the run it asked for. Poked and stopped in one piece of work, because the
    /// run cannot come between the two there, however long the thread is kept from its next piece.
    /// </summary>
    [Fact]
    public async Task AStoppedThrottleDoesNotRun()
    {
        var runs = 0;
        var throttle = Make(() => Interlocked.Increment(ref runs));

        _thread.Run(() =>
        {
            throttle.Poke();
            throttle.Stop();
            return true;
        });
        await AnyRunStillToComeAsync();

        Assert.Equal(0, Volatile.Read(ref runs));
        GC.KeepAlive(throttle);
    }

    /// <summary>
    /// Wait until a run on its way when this is called has come: a throttle of twice the interval, poked now, is
    /// due after it on the same thread. A wait of a fixed time could end before a late run.
    /// </summary>
    private async Task AnyRunStillToComeAsync()
    {
        var came = 0;
        var later = _thread.Run(() => new Throttle(_thread.Queue, Interval * 2, () => Interlocked.Increment(ref came)));

        Poke(later, times: 1);
        await Eventually.HoldsAsync(() => Volatile.Read(ref came) == 1, "the later throttle ran");
        GC.KeepAlive(later);
    }

    private Throttle Make(Action action) =>
        _thread.Run(() => new Throttle(_thread.Queue, Interval, action));

    private void Poke(Throttle throttle, int times) =>
        _thread.Run(() =>
        {
            for (var i = 0; i < times; i++)
            {
                throttle.Poke();
            }

            return true;
        });
}
