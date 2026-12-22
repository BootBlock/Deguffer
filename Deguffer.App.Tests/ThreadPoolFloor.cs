using System.Runtime.CompilerServices;

namespace Deguffer.App.Tests;

/// <summary>
/// Gives the thread pool enough workers for tests that hold one while they wait.
///
/// <para><see cref="UiThread.Run"/> and <see cref="CompositionThread"/> block the pool worker the test
/// runs on, and xUnit runs as many tests at once as there are processors, which is also how many workers
/// the pool starts with. With every worker held, the background work those tests wait for waits for the
/// pool to add another. The pool adds them one at a time, and more slowly the busier the machine is, so
/// a test then runs out of patience for work that never started.</para>
/// </summary>
internal static class ThreadPoolFloor
{
    /// <summary>One worker for the test to hold, and three for what it waits on.</summary>
    private const int WorkersPerTest = 4;

    [ModuleInitializer]
    internal static void Raise()
    {
        ThreadPool.GetMinThreads(out var workers, out var completions);

        if (!ThreadPool.SetMinThreads(Math.Max(workers, Environment.ProcessorCount * WorkersPerTest), completions))
        {
            throw new InvalidOperationException("The thread pool refused the number of workers the tests need.");
        }
    }
}
