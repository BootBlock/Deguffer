using Deguffer.App.Shell;

namespace Deguffer.App.Tests;

/// <summary>
/// The code after an awaited piece of work reads a page that every report the work made has reached,
/// however quickly the work ended and however it ended.
/// </summary>
public sealed class ProgressReportsTests
{
    private readonly List<string> _heard = [];

    [Fact]
    public void WorkThatHadEndedWhenItWasAwaitedIsHeardFirst() => UiThread.Run(async () =>
    {
        IProgress<string> progress = new Progress<string>(_heard.Add);
        progress.Report("reported");

        await Task.CompletedTask.AfterReportsAsync();

        Assert.Equal(["reported"], _heard);
    });

    /// <summary>
    /// The work ends on the page's own thread, straight after its last report, so the code awaiting it
    /// would continue there and then, ahead of that report.
    /// </summary>
    [Fact]
    public void WorkThatEndsOnThePagesThreadIsHeardFirst() => UiThread.Run(async () =>
    {
        IProgress<string> progress = new Progress<string>(_heard.Add);

        async Task WorkAsync()
        {
            await Task.Yield();
            progress.Report("reported");
        }

        await WorkAsync().AfterReportsAsync();

        Assert.Equal(["reported"], _heard);
    });

    [Fact]
    public void WorkThatFailedIsHeardBeforeItsFailure() => UiThread.Run(async () =>
    {
        IProgress<string> progress = new Progress<string>(_heard.Add);
        progress.Report("reported");

        var failure = await Assert.ThrowsAsync<IOException>(
            () => Task.FromException<int>(new IOException("gone")).AfterReportsAsync());

        Assert.Equal("gone", failure.Message);
        Assert.Equal(["reported"], _heard);
    });

    [Fact]
    public void WorkThatWasCancelledIsHeardBeforeItsCancellation() => UiThread.Run(async () =>
    {
        IProgress<string> progress = new Progress<string>(_heard.Add);
        progress.Report("reported");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Task.FromCanceled(new CancellationToken(canceled: true)).AfterReportsAsync());

        Assert.Equal(["reported"], _heard);
    });

    [Fact]
    public void WhatTheWorkReturnedIsReturned() => UiThread.Run(async () =>
        Assert.Equal(7, await Task.FromResult(7).AfterReportsAsync()));
}
