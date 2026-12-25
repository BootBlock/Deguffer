using Microsoft.UI.Dispatching;

namespace Deguffer.App.Tests;

/// <summary>
/// A thread with a dispatcher queue, and only the work its owner hands it.
///
/// <para>A dispatcher timer ticks only when the queue has no other work. On the compositor's thread, which
/// every composition test hands work to, the other tests decide when it does: a timer of 40 ms has waited
/// for longer than any test will. So a test of a timer that draws nothing takes a thread of its own.</para>
/// </summary>
internal sealed class DispatcherThread : IDisposable
{
    private readonly DispatcherQueueController _controller;

    public DispatcherThread()
    {
        // The thread takes the activation context of the one that starts it.
        AppActivation.Activate();
        _controller = DispatcherQueueController.CreateOnDedicatedThread();
        Queue = _controller.DispatcherQueue;
    }

    /// <summary>The thread's queue, for a timer that runs on it.</summary>
    public DispatcherQueue Queue { get; }

    /// <summary>Ask the thread to end once it has run what it was handed. Nothing waits for it, because no test can still be using it.</summary>
    public void Dispose() => _ = _controller.ShutdownQueueAsync();

    /// <summary>Run <paramref name="work"/> on the thread, and return what it returns or rethrow what it threw.</summary>
    public T Run<T>(Func<T> work)
    {
        RefuseItsOwnThread();
        AppActivation.Activate();

        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (!Queue.TryEnqueue(() =>
        {
            // Every failure is handed to the test thread, where the test reports it.
            try
            {
                done.SetResult(work());
            }
            catch (Exception exception)
            {
                done.SetException(exception);
            }
        }))
        {
            throw new InvalidOperationException("The dispatcher's thread has stopped taking work.");
        }

        return done.Task.GetAwaiter().GetResult();
    }

    /// <summary>Work handed over from the thread itself is queued behind the work doing the asking, so waiting for it would wait for ever.</summary>
    public void RefuseItsOwnThread()
    {
        if (Queue.HasThreadAccess)
        {
            throw new InvalidOperationException("Work was handed to a dispatcher's thread from that thread, where waiting for it never ends.");
        }
    }
}
