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
    /// The compositor reports a commit once its thread runs out of work, so a commit asked for while other
    /// tests hand that thread one piece after another is heard only if their work waits for it.
    /// </summary>
    [Fact]
    public async Task ACommitIsHeardWhileOtherTestsKeepTheThreadAtWork()
    {
        var ct = TestContext.Current.CancellationToken;
        var heard = false;
        using var started = new CountdownEvent(4);

        var others = Enumerable.Range(0, started.InitialCount).Select(_ => Task.Run(
            () =>
            {
                CompositionThread.Run(started.Signal);

                while (!Volatile.Read(ref heard))
                {
                    CompositionThread.Run(() =>
                    {
                        Thread.SpinWait(20_000);

                        return 0;
                    });
                }
            },
            ct)).ToArray();

        started.Wait(ct);

        try
        {
            await CompositionThread.CommitAsync();
        }
        finally
        {
            Volatile.Write(ref heard, true);
            await Task.WhenAll(others);
        }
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
