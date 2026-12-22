namespace Deguffer.App.Tests;

/// <summary>
/// The compositor's thread every composition test hands its work to, held to what a test waiting on a
/// commit needs of it: to hear the commit, and to be handed back somewhere it can carry on.
/// </summary>
public class CompositionThreadTests
{
    /// <summary>
    /// A test that has already resumed once has no context to return to, so a commit heard inside the
    /// compositor's callback would carry it on there, where its next piece of work for the compositor
    /// waits on the thread it is itself holding.
    ///
    /// <para>Each commit is awaited from a fresh thread-pool task with no context, and checked before
    /// anything else is handed to the compositor, so a test carried on inside the callback fails here
    /// rather than hanging.</para>
    /// </summary>
    [Fact]
    public async Task ACommitIsHeardOffTheCompositorsThreadByATestWithNoContextToReturnTo()
    {
        var compositorThread = CompositionThread.Run(() => Environment.CurrentManagedThreadId);

        for (var commit = 0; commit < 20; commit++)
        {
            var resumedOn = await Task.Run(async () =>
            {
                Assert.Null(SynchronizationContext.Current);
                await CompositionThread.CommitAsync();

                return Environment.CurrentManagedThreadId;
            });

            Assert.NotEqual(compositorThread, resumedOn);
        }
    }

    /// <summary>
    /// The compositor reports a commit once its thread runs out of work, so work that other tests hand that
    /// thread while a commit is awaited must wait until the commit has been heard.
    ///
    /// <para>The compositor's thread is held until the commit has been asked for and the work has been
    /// handed over, so the order between them is settled whatever the machine is doing. The work then
    /// waits for the commit on the compositor's own thread, where a commit not yet reported cannot be.</para>
    /// </summary>
    [Fact]
    public async Task WorkHandedOverWhileACommitIsAwaitedRunsOnceTheCommitIsHeard()
    {
        using var release = new ManualResetEventSlim();
        using var heard = new ManualResetEventSlim();
        var heardFirst = false;

        async Task HearAsync()
        {
            await CompositionThread.CommitAsync();
            heard.Set();
        }

        Assert.True(CompositionThread.Queue.TryEnqueue(() => release.Wait()));

        Task? hearing = null;
        Task asking;
        Task handing;

        try
        {
            asking = await BlockedAsync(() => hearing = HearAsync());
            handing = await BlockedAsync(
                () => heardFirst = CompositionThread.Run(() => heard.Wait(TimeSpan.FromSeconds(5))));
        }
        finally
        {
            release.Set();
        }

        await asking;
        await handing;
        await hearing!;

        Assert.True(heardFirst, "The work ran while the commit was still awaited.");
    }

    /// <summary>Start <paramref name="work"/> on a thread of its own, and answer with it once that thread waits for something.</summary>
    private static async Task<Task> BlockedAsync(Action work)
    {
        Thread? thread = null;
        var started = Task.Factory.StartNew(
            () =>
            {
                Volatile.Write(ref thread, Thread.CurrentThread);
                work();
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        await Eventually.HoldsAsync(
            () => Volatile.Read(ref thread)?.ThreadState.HasFlag(ThreadState.WaitSleepJoin) ?? false,
            "the thread waits for the compositor's thread");

        return started;
    }

    /// <summary>
    /// Work handed to the compositor from its own thread is queued behind the work doing the handing, and
    /// waiting for it there waits forever. It is refused instead, so the test that did it fails.
    /// </summary>
    [Fact]
    public void WorkHandedToTheCompositorFromItsOwnThreadIsRefusedRatherThanWaitedOn()
    {
        var refused = CompositionThread.Run(() => Record.Exception(() => CompositionThread.Run(() => 0)));

        Assert.IsType<InvalidOperationException>(refused);
    }
}
