namespace Deguffer.App.Tests;

public class ThreadPoolFloorTests
{
    /// <summary>
    /// Every test that runs at once can hold a worker and still have one for the work it waits on,
    /// without the pool having to decide to add it.
    /// </summary>
    [Fact]
    public void ThePoolHasAWorkerForWhatEachTestWaitsOnBesideTheOneItHolds()
    {
        ThreadPool.GetMinThreads(out var workers, out _);

        Assert.True(workers >= 2 * Environment.ProcessorCount, $"The pool starts with {workers} workers for {Environment.ProcessorCount} tests at once.");
    }
}
