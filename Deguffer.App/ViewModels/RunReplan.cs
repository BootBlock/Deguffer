namespace Deguffer.App.ViewModels;

/// <summary>
/// The re-plan after a clean, of the rows it changed, and what stops it.
///
/// <para>Under a token of its own, which the clean's token stops too while that one is live. A clean the
/// user cancelled, part-way or after its last deletion, has spent its token, and what it changed still has
/// to be planned again. A re-plan measures whole trees, so pressing Cancel again has to work, and an
/// action that ends Deguffer has to end it.</para>
///
/// <para>A re-plan stopped that way leaves the preview withdrawn, so Clean stays off until a scan. The
/// run's own sentence still stands, a §5.6 alarm included, which is why the cancellation is caught here
/// rather than reported over it.</para>
/// </summary>
internal sealed class RunReplan
{
    private CancellationTokenSource? _underway;

    /// <summary>
    /// Runs <paramref name="replan"/>, and returns once it has ended or been stopped. Any other failure of
    /// it is thrown.
    /// </summary>
    public async Task RunAsync(Func<CancellationToken, Task> replan, CancellationToken clean)
    {
        using var stop = clean.IsCancellationRequested
            ? new CancellationTokenSource()
            : CancellationTokenSource.CreateLinkedTokenSource(clean);

        _underway = stop;

        try
        {
            await replan(stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Stopped on purpose. The rows stay withdrawn, and the caller reports the run.
        }
        finally
        {
            _underway = null;
        }
    }

    /// <summary>Stops the re-plan under way, or does nothing where none is.</summary>
    public void Stop() => _underway?.Cancel();
}
