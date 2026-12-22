using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// Keeps the placements <see cref="ClaudeCodeTranscriptAnswers"/> read from one launch to the next, in
/// <c>%LOCALAPPDATA%\Deguffer\claude-code-placements.bin</c>, so the first scan of a launch opens only
/// the transcripts that changed since the last one.
///
/// <para><b>A project's path and a start, and never a title.</b> A title is the user's words, and this
/// would be a second copy of them on the disk, which outlives the conversation until the next scan.</para>
///
/// <para><b>A store that cannot be read is empty.</b> Missing, refused, damaged or of another version, it
/// costs one scan the reads it would have saved (<see cref="ClaudeCodePlacementFormat"/>).</para>
///
/// <para><b>Written behind the pass.</b> A scan never waits for a write
/// (<see cref="WriteInBackground"/>). One runs at a time, of the placements as they are when it starts,
/// and the app writes what is still owed before it closes or relaunches (<see cref="Write"/>).</para>
/// </summary>
internal sealed class ClaudeCodePlacementStore
{
    private const string FileName = "claude-code-placements.bin";

    /// <summary>Several hundred thousand transcripts' worth. A longer file is not one this wrote.</summary>
    private const long LongestStore = 128 * 1024 * 1024;

    private readonly string _file;
    private readonly Action<string, Action<Stream>> _replace;

    /// <summary>Taken for the whole of a write, so a second one waits for it and then finds nothing owed.</summary>
    private readonly Lock _writing = new();

    /// <summary>Whether the placements changed since a write last took them.</summary>
    private int _changed;

    /// <param name="replace">Writes the store's file: the seam a test counts writes through, or holds one with.</param>
    public ClaudeCodePlacementStore(IUserEnvironment environment, Action<string, Action<Stream>>? replace = null)
    {
        _file = FileOf(environment);
        _replace = replace ?? StoreFile.Replace;
    }

    internal static string FileOf(IUserEnvironment environment) => OwnDataFolder.FileFor(environment, FileName);

    /// <summary>Every placement stored, or none where the store cannot be read whole.</summary>
    public IReadOnlyList<ClaudeCodeStoredPlacement> Load()
    {
        try
        {
            // Shared for a delete as well, so a second Deguffer replacing the store is not refused.
            using var stream = new FileStream(
                LongPath.Extended(_file), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

            if (stream.Length > LongestStore)
            {
                return [];
            }

            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);

            return ClaudeCodePlacementFormat.Read(bytes) ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not written yet, refused, or cut short as it was read.
            return [];
        }
    }

    /// <summary>Say that the placements are no longer the ones the store holds.</summary>
    public void Changed() => Volatile.Write(ref _changed, 1);

    /// <summary>
    /// Start writing what <paramref name="placements"/> answers, where anything changed since the last
    /// write, and return without waiting for it.
    /// </summary>
    public void WriteInBackground(Func<IReadOnlyCollection<ClaudeCodeStoredPlacement>> placements)
    {
        if (Volatile.Read(ref _changed) != 0)
        {
            // Not awaited: a write that ends in any fault is still owed, so the app's exit makes it again
            // and meets the fault itself.
            Task.Run(() => Write(placements));
        }
    }

    /// <summary>
    /// Write what <paramref name="placements"/> answers, where anything changed since the last write, once
    /// any write under way has ended.
    /// </summary>
    public void Write(Func<IReadOnlyCollection<ClaudeCodeStoredPlacement>> placements)
    {
        lock (_writing)
        {
            // Cleared before the placements are taken, so one that changes while they are marks the store
            // changed again.
            if (Interlocked.Exchange(ref _changed, 0) == 0)
            {
                return;
            }

            var written = false;

            try
            {
                _replace(_file, stream => ClaudeCodePlacementFormat.Write(stream, placements()));
                written = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A full disk, a refused folder, or another copy of Deguffer writing the store. The next
                // pass or the app's exit tries again.
            }
            finally
            {
                if (!written)
                {
                    Changed();
                }
            }
        }
    }
}
