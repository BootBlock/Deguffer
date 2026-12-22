using Deguffer.Core.Scanning;

namespace Deguffer.Core.Tests;

/// <summary>
/// The race itself, with each route a task the test completes by hand, so which finishes first is
/// the test's choice rather than the machine's.
/// </summary>
public class RouteRaceTests
{
    private sealed record Answer(string From, bool Reached = true);

    /// <summary>
    /// A route that answers when the test says, and notes whether it was told to stop. Once told, it
    /// stops at once, or when the test lets it where it was built to stop slowly, as a walk part way
    /// through a listing does.
    /// </summary>
    private sealed class Route<T>(bool stopsSlowly = false)
        where T : class
    {
        private readonly TaskCompletionSource<T> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _mayStop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes once the route has been told to stop.</summary>
        public Task WhenStopped => _stopped.Task;

        public void LetStop() => _mayStop.TrySetResult();

        public bool Stopped { get; private set; }

        public bool Finished { get; private set; }

        /// <summary>
        /// The task the race was handed for this route as the table, set once the race has started
        /// it, so a test can wait until the race has seen the table finish before the walk answers.
        /// </summary>
        public Task? Running { get; private set; }

        public void Answer(T value) => _answer.TrySetResult(value);

        /// <summary>Run as the table runs, whose answer is null where it declines.</summary>
        public Task<T?> RunAsTable(CancellationToken stop)
        {
            var running = AsTable(stop);
            Running = running;

            return running;

            async Task<T?> AsTable(CancellationToken token) => await Run(token);
        }

        public void Fail(Exception failure) => _answer.TrySetException(failure);

        public async Task<T> Run(CancellationToken stop)
        {
            try
            {
                return await _answer.Task.WaitAsync(stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                Stopped = true;
                _stopped.TrySetResult();

                if (stopsSlowly)
                {
                    await _mayStop.Task;
                }

                throw;
            }
            finally
            {
                Finished = true;
            }
        }
    }

    private static Task<Raced<Answer>> Race(Route<Answer> table, Route<Answer> walk, CancellationToken ct = default, Action? tableAlone = null) =>
        RouteRace.FirstAsync<Answer>(table.RunAsTable, walk.Run, answer => answer.Reached, tableAlone ?? (() => { }), ct);

    /// <summary>
    /// The walk is not left reading the disk, or reporting progress, after its question has been
    /// answered. The race returns only once the walk has stopped, however long stopping takes.
    /// </summary>
    [Fact]
    public async Task TheTableAnsweringFirstStopsTheWalkAndWaitsForItToStop()
    {
        var table = new Route<Answer>();
        var walk = new Route<Answer>(stopsSlowly: true);
        var racing = Race(table, walk, TestContext.Current.CancellationToken);

        table.Answer(new Answer("table"));
        await walk.WhenStopped.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        // Room for a race that did not wait to have returned. One that waits never can, whatever the
        // machine's load, so this cannot fail the correct code.
        await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        Assert.False(racing.IsCompleted);

        walk.LetStop();
        var raced = await racing;

        Assert.Equal(RaceOutcome.TableAnswered, raced.Outcome);
        Assert.Equal("table", raced.Answer.From);
        Assert.True(walk.Finished);
    }

    [Fact]
    public async Task TheWalkAnsweringFirstStopsTheTablesWait()
    {
        var table = new Route<Answer>();
        var walk = new Route<Answer>();
        var racing = Race(table, walk, TestContext.Current.CancellationToken);

        walk.Answer(new Answer("walk"));
        var raced = await racing;

        Assert.Equal(RaceOutcome.WalkAnsweredFirst, raced.Outcome);
        Assert.Equal("walk", raced.Answer.From);
        Assert.True(table.Stopped);
    }

    /// <summary>A walk that never reached its path has not answered, so the table is waited for.</summary>
    [Fact]
    public async Task AWalkThatDidNotReachItsPathWaitsForTheTable()
    {
        var table = new Route<Answer>();
        var walk = new Route<Answer>();
        var racing = Race(table, walk, TestContext.Current.CancellationToken);

        walk.Answer(new Answer("walk", Reached: false));
        await Task.Yield();
        Assert.False(racing.IsCompleted);

        table.Answer(new Answer("table"));
        var raced = await racing;

        Assert.Equal(RaceOutcome.TableAnswered, raced.Outcome);
        Assert.Equal("table", raced.Answer.From);
    }

    /// <summary>
    /// A walk that did not reach its path leaves the table as the only route answering, and the race
    /// says so before it waits, so a build read at low priority beside the walk is raised for the wait.
    /// </summary>
    [Fact]
    public async Task AWalkThatDidNotReachItsPathLeavesTheTableAloneBeforeItIsWaitedFor()
    {
        var table = new Route<Answer>();
        var walk = new Route<Answer>();
        var alone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var racing = Race(table, walk, tableAlone: () =>
        {
            Interlocked.Increment(ref calls);
            alone.TrySetResult();
        }, ct: TestContext.Current.CancellationToken);

        walk.Answer(new Answer("walk", Reached: false));
        await alone.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.False(racing.IsCompleted);

        table.Answer(new Answer("table"));
        await racing;

        Assert.Equal(1, calls);
    }

    /// <summary>A walk that answers leaves the build speculative, still reading for later questions.</summary>
    [Fact]
    public async Task AWalkThatAnswersNeverLeavesTheTableAlone()
    {
        var table = new Route<Answer>();
        var walk = new Route<Answer>();
        var calls = 0;
        var racing = Race(table, walk, tableAlone: () => Interlocked.Increment(ref calls), ct: TestContext.Current.CancellationToken);

        walk.Answer(new Answer("walk"));
        await racing;

        Assert.Equal(0, calls);
    }

    /// <summary>A table that answers first has nothing left to read for the question.</summary>
    [Fact]
    public async Task ATableThatAnswersFirstIsNeverLeftAlone()
    {
        var table = new Route<Answer>();
        var walk = new Route<Answer>();
        var calls = 0;
        var racing = Race(table, walk, tableAlone: () => Interlocked.Increment(ref calls), ct: TestContext.Current.CancellationToken);

        table.Answer(new Answer("table"));
        await racing;

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task ATableThatDeclinesLeavesTheWalksAnswer()
    {
        var table = new Route<Answer>();
        var walk = new Route<Answer>();
        var racing = Race(table, walk, TestContext.Current.CancellationToken);

        table.Answer(null!);

        // The table's route resumes on the thread pool, so the walk answering at once could finish
        // first under load. The race sees the table decline before the walk answers only once the
        // task it was handed has finished.
        await table.Running!;
        Assert.False(racing.IsCompleted);

        walk.Answer(new Answer("walk"));
        var raced = await racing;

        Assert.Equal(RaceOutcome.TableDeclined, raced.Outcome);
        Assert.Equal("walk", raced.Answer.From);
    }

    /// <summary>Unreached and declined both: the walk's answer is all there is, and says so.</summary>
    [Fact]
    public async Task AnUnreachedWalkStandsWhereTheTableDeclines()
    {
        var table = new Route<Answer>();
        var walk = new Route<Answer>();
        var racing = Race(table, walk, TestContext.Current.CancellationToken);

        walk.Answer(new Answer("walk", Reached: false));
        table.Answer(null!);
        var raced = await racing;

        Assert.Equal(RaceOutcome.TableDeclined, raced.Outcome);
        Assert.False(raced.Answer.Reached);
    }

    /// <summary>A table that fails has not declined: the failure is a fault, and the walk does not hide it.</summary>
    [Fact]
    public async Task ATableThatFailsIsAFaultRatherThanADecline()
    {
        var table = new Route<Answer>();
        var walk = new Route<Answer>();
        var racing = Race(table, walk, TestContext.Current.CancellationToken);

        table.Fail(new InvalidOperationException("the table is broken"));

        // As in the decline above: the failure reaches the race on the thread pool, so a walk answering
        // at once could be seen first under load, and the table, stopped by then, would never have
        // failed as far as the race knows. The race sees the failure first once the task it was handed
        // has faulted.
        await Task.WhenAny(table.Running!);
        walk.Answer(new Answer("walk"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => racing);
    }

    /// <summary>
    /// A table that fails still leaves no walk running behind the race: the walk is stopped and waited
    /// for before the failure reaches the caller, as it is behind an answer.
    /// </summary>
    [Fact]
    public async Task ATableThatFailsStopsTheWalkAndWaitsForItToStop()
    {
        var table = new Route<Answer>();
        var walk = new Route<Answer>(stopsSlowly: true);
        var racing = Race(table, walk, TestContext.Current.CancellationToken);

        table.Fail(new InvalidOperationException("the table is broken"));
        await walk.WhenStopped.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        // As above: a race that waits for the walk cannot have ended here, whatever the machine's load.
        await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        Assert.False(racing.IsCompleted, "The race ended with its walk still running.");

        walk.LetStop();

        await Assert.ThrowsAsync<InvalidOperationException>(() => racing);
        Assert.True(walk.Finished);
    }

    [Fact]
    public async Task TheCallersCancellationStopsBothRoutes()
    {
        using var cancel = new CancellationTokenSource();
        var table = new Route<Answer>();
        var walk = new Route<Answer>();
        var racing = Race(table, walk, cancel.Token);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => racing);
        Assert.True(table.Stopped);
        Assert.True(walk.Stopped);
    }
}
