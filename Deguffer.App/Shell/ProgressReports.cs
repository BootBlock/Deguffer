namespace Deguffer.App.Shell;

/// <summary>
/// Awaits work that reports through <see cref="Progress{T}"/>, so that every report the work made has
/// been heard before the code after the await runs.
///
/// <para><see cref="Progress{T}"/> posts each report to the thread it was made on. A plain await gives
/// no such order: work that has already ended when it is awaited does not give the thread up, so the
/// code after the await runs first, and reads a page its last reports have not reached, or has its own
/// final sentence written over by one of them.</para>
/// </summary>
internal static class ProgressReports
{
    /// <summary>
    /// Wait for <paramref name="work"/> to end, then for the reports it posted to be heard, however it
    /// ended. Called on the thread the reports are posted to.
    /// </summary>
    public static async Task AfterReportsAsync(this Task work)
    {
        try
        {
            await work;
        }
        finally
        {
            // Posted to the same context as the reports and at the same priority, so it runs behind all
            // of them. ForceYielding on the await would not do: work whose last step ran on this thread
            // continues here inline, ahead of what that step posted.
            await Task.Yield();
        }
    }

    /// <inheritdoc cref="AfterReportsAsync(Task)"/>
    public static async Task<T> AfterReportsAsync<T>(this Task<T> work)
    {
        await AfterReportsAsync((Task)work);

        return await work;
    }
}
