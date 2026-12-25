using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Windows.Foundation;

namespace Deguffer.App.Tests;

/// <summary>
/// A compositor on a thread with a dispatcher queue, as the window's is, for a test of what the shell
/// draws through composition. One for the test run, made the first time it is asked for and never shut
/// down, so the tests that draw through it share the one device the compositor has, as the maps do.
///
/// <para>Each thread that hands the compositor work has <see cref="AppActivation"/>, before its first
/// piece.</para>
/// </summary>
internal static class CompositionThread
{
    private static readonly Lazy<(DispatcherThread Thread, Compositor Compositor)> Shared = new(Start);

    /// <summary>Guards <see cref="_commits"/>, and is pulsed when the last commit awaited has been heard.</summary>
    private static readonly object Intake = new();

    /// <summary>How many commits are being awaited. See <see cref="CommitAsync"/>.</summary>
    private static int _commits;

    public static Compositor Compositor => Shared.Value.Compositor;

    /// <summary>
    /// The dispatcher queue of the compositor's thread, for what draws through it. A test that waits for a
    /// timer takes a <see cref="DispatcherThread"/> of its own.
    /// </summary>
    public static DispatcherQueue Queue => Shared.Value.Thread.Queue;

    /// <summary>Run <paramref name="work"/> on the compositor's thread, and return what it returns or rethrow what it threw.</summary>
    public static T Run<T>(Func<T> work)
    {
        // Before waiting for a commit, which would never come on the compositor's own thread.
        Shared.Value.Thread.RefuseItsOwnThread();

        lock (Intake)
        {
            while (_commits > 0)
            {
                Monitor.Wait(Intake);
            }
        }

        return Shared.Value.Thread.Run(work);
    }

    /// <summary>
    /// Ask the compositor for a commit, and finish once it has made it and the compositor's thread has
    /// run what the commit handed it, on the thread pool.
    ///
    /// <para>What hears the commit is attached on the compositor's thread, in the piece of work that asks
    /// for it, because the commit is made only once that work has returned. A handler attached from
    /// another thread, through <c>AsTask</c>, can miss the completion, and a test awaiting it then never
    /// finishes.</para>
    ///
    /// <para>What the commit handed the thread, such as an interaction tracker's reports to its owner,
    /// runs before this finishes, because each report holds its owner while it runs, and a test that
    /// asks whether the owner can be collected must not ask while one is running. The finish is queued
    /// behind that work at a lower priority.</para>
    ///
    /// <para>The compositor reports a commit only once its thread runs out of work, and every composition
    /// test hands work to that one thread. So <see cref="Run"/> takes no new work while a commit is
    /// awaited, or the other tests decide how long this one waits.</para>
    ///
    /// <para>The test resumes on the thread pool rather than inside the compositor's callback: a test that
    /// has already resumed once has no context to return to, and inside the callback its next
    /// <see cref="Run"/> would wait on the thread it is itself holding.</para>
    /// </summary>
    /// <exception cref="TimeoutException">The compositor did not report the commit within <see cref="CommitPatience"/>.</exception>
    public static async Task CommitAsync()
    {
        lock (Intake)
        {
            _commits++;
        }

        try
        {
            await RequestCommit().WaitAsync(CommitPatience).ConfigureAwait(false);
        }
        finally
        {
            lock (Intake)
            {
                _commits--;
                Monitor.PulseAll(Intake);
            }
        }
    }

    private static Task RequestCommit()
    {
        var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _ = Shared.Value.Thread.Run(() =>
        {
            var commit = Compositor.RequestCommitAsync();
            commit.Completed = (action, status) =>
            {
                if (status != AsyncStatus.Completed)
                {
                    committed.TrySetException(new InvalidOperationException($"The compositor's commit ended {status}.", action.ErrorCode));
                }
                else if (!Queue.TryEnqueue(DispatcherQueuePriority.Low, () => committed.TrySetResult()))
                {
                    committed.TrySetException(new InvalidOperationException("The compositor's thread has stopped taking work."));
                }
            };

            return commit;
        });

        return committed.Task;
    }

    /// <summary>Far longer than a commit takes, so a commit not reported fails its test rather than holding the run.</summary>
    private static readonly TimeSpan CommitPatience = TimeSpan.FromSeconds(10);

    private static (DispatcherThread, Compositor) Start()
    {
        var thread = new DispatcherThread();

        return (thread, thread.Run(() => new Compositor()));
    }
}
