using System.Collections.Concurrent;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;

namespace Deguffer.Core.Providers;

/// <summary>
/// What <see cref="ClaudeCodeTranscriptReader"/> answered about each transcript, kept from one planning
/// pass to the next while the transcript stays as it was read.
///
/// <para><b>Kept past the operation, deliberately.</b> G4 keeps a filesystem answer for the life of the
/// operation, because a tool's answer can change without notice. A transcript's cannot: its project and
/// start are on its first lines and its title on its last, and none of them changes unless the file is
/// written, which moves its last-write time and, as Claude Code only appends, its length. The listing
/// that found each transcript already holds both, so checking them costs nothing. Without this, every
/// preview read the head and tail of each of the thousands of conversations older than
/// <see cref="ClaudeCodeSessionRegistry.RecentWindow"/>, hundreds of megabytes, for the answers the last
/// preview had.</para>
///
/// <para><b>For the life of the app, and a placement for longer.</b> Every planning pass and every Explore
/// policy builds its providers again, so the answers are kept here rather than on a provider
/// (<see cref="For"/>). The placements are also kept from one launch to the next
/// (<see cref="ClaudeCodePlacementStore"/>), or the first scan of every launch would open every
/// conversation again. A title is kept only while the app runs.</para>
///
/// <para><b>The same answer a read would give.</b> A placement decides which project a conversation is
/// in, and so whether a running session occupies it, but a kept placement is served only for a file
/// unchanged since it was read. Which conversations are recent, running or occupied is still decided
/// each pass, from the live listing and the live list of running sessions, and §5.6 asserts what is
/// left alone as before.</para>
///
/// <para><b>Only an answer is kept.</b> A read that failed, or found nothing it could use, is read again
/// next time: a locked file is not locked for good, and a conversation that cannot be placed is not
/// offered either way.</para>
///
/// <para><b>Bounded by the listing.</b> <see cref="Retain"/> drops every transcript a listing no longer
/// holds, so what is kept never outgrows the transcripts the last listing found.</para>
/// </summary>
public sealed class ClaudeCodeTranscriptAnswers
{
    /// <summary>
    /// Lazy, so that only a process that asks about a conversation reads the store.
    /// </summary>
    private static readonly Lazy<ClaudeCodeTranscriptAnswers> Machine =
        new(() => new(ClaudeCodeTranscriptReader.Default, new ClaudeCodePlacementStore(UserEnvironment.Current)));

    private readonly ClaudeCodeTranscriptReader _reader;
    private readonly ClaudeCodePlacementStore? _store;
    private readonly Lazy<ConcurrentDictionary<string, Kept>> _kept;

    /// <summary>The planning passes under way.</summary>
    private int _holds;

    /// <param name="reader">Where a transcript is read when nothing is kept for it as it is now.</param>
    public ClaudeCodeTranscriptAnswers(ClaudeCodeTranscriptReader reader)
        : this(reader, store: null)
    {
    }

    /// <param name="store">Where the placements are kept between launches, or null to keep them only here.</param>
    internal ClaudeCodeTranscriptAnswers(ClaudeCodeTranscriptReader reader, ClaudeCodePlacementStore? store)
    {
        _reader = reader;
        _store = store;
        _kept = new(Load);
    }

    /// <summary>
    /// The answers about the machine <paramref name="environment"/> describes. One shared instance for this
    /// machine, for every pass in the app. Any other environment is a machine of its caller's own and gets
    /// answers of its own, kept nowhere else.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// This machine's, in a process that has closed <see cref="MachineScanFence"/>.
    /// </exception>
    public static ClaudeCodeTranscriptAnswers For(IUserEnvironment environment)
    {
        if (environment is not UserEnvironment)
        {
            return new ClaudeCodeTranscriptAnswers(ClaudeCodeTranscriptReader.Default);
        }

        MachineScanFence.Pass();

        return Machine.Value;
    }

    /// <summary>
    /// Where and when the session of each of <paramref name="transcripts"/> was held, in their order. See
    /// <see cref="ClaudeCodeTranscriptReader.Place"/>.
    /// </summary>
    /// <param name="tuning">What the walks of each volume run with. See <see cref="DiskBoundWork"/>.</param>
    internal IReadOnlyList<ClaudeCodePlacement?> PlaceEach(
        IReadOnlyList<ClaudeCodeTranscript> transcripts, ScanTuner tuning, CancellationToken ct) =>
        Each(
            transcripts,
            transcript => transcript.Path,
            transcript => Current(transcript)?.Placement,
            transcript => Place(transcript, ct),
            tuning,
            ct);

    /// <summary>
    /// Each of <paramref name="offers"/>' conversation, in their order. See
    /// <see cref="ClaudeCodeTranscriptReader.Describe"/>.
    /// </summary>
    /// <param name="tuning">What the walks of each volume run with. See <see cref="DiskBoundWork"/>.</param>
    internal IReadOnlyList<ClaudeCodeConversation?> DescribeEach(
        IReadOnlyList<ClaudeCodeConversationOffer> offers, ScanTuner tuning, CancellationToken ct) =>
        Each(
            offers,
            offer => offer.Transcript.Path,
            offer => KeptConversation(offer.Transcript, offer.Placement),
            offer => Describe(offer.Transcript, offer.Placement, ct),
            tuning,
            ct);

    /// <summary>
    /// Where and when <paramref name="transcript"/>'s session was held. See
    /// <see cref="ClaudeCodeTranscriptReader.Place"/>.
    /// </summary>
    public ClaudeCodePlacement? Place(ClaudeCodeTranscript transcript, CancellationToken ct)
    {
        if (Current(transcript)?.Placement is { } kept)
        {
            return kept;
        }

        var placement = _reader.Place(transcript.Path, ct);

        if (placement is not null)
        {
            Keep(transcript, kept => kept with { Placement = placement });
            _store?.Changed();
        }

        return placement;
    }

    /// <summary>
    /// <paramref name="transcript"/>'s conversation, placed as <paramref name="placement"/> says. See
    /// <see cref="ClaudeCodeTranscriptReader.Describe"/>.
    /// </summary>
    public ClaudeCodeConversation? Describe(ClaudeCodeTranscript transcript, ClaudeCodePlacement placement, CancellationToken ct)
    {
        if (KeptConversation(transcript, placement) is { } kept)
        {
            return kept;
        }

        var conversation = _reader.Describe(transcript.Path, placement, ct);

        if (conversation is not null)
        {
            Keep(transcript, kept => kept with { Titled = true, Title = conversation.Title });
        }

        return conversation;
    }

    /// <summary>Forgets every transcript that is not in <paramref name="listed"/>, the transcripts a listing found.</summary>
    public void Retain(IEnumerable<ClaudeCodeTranscript> listed)
    {
        var paths = new HashSet<string>(listed.Select(transcript => transcript.Path), StringComparer.OrdinalIgnoreCase);

        foreach (var path in _kept.Value.Keys)
        {
            if (!paths.Contains(path) && _kept.Value.TryRemove(path, out _))
            {
                _store?.Changed();
            }
        }
    }

    /// <summary>
    /// Hold the store's write until the planning pass that takes this ends, so it runs once and beside no
    /// part of the pass.
    /// </summary>
    internal PassHold Hold()
    {
        Interlocked.Increment(ref _holds);

        return new PassHold(() =>
        {
            Interlocked.Decrement(ref _holds);
            StoreUnlessHeld();
        });
    }

    /// <summary>
    /// Start writing the placements that changed, unless a planning pass is under way, whose end writes
    /// them. For a look with no pass around it, as Explore's declaration makes.
    /// </summary>
    internal void StoreUnlessHeld()
    {
        if (Volatile.Read(ref _holds) == 0)
        {
            _store?.WriteInBackground(Placements);
        }
    }

    /// <summary>
    /// Get the placements onto disk now, once any write under way has ended. For the app's exit and its
    /// relaunch.
    /// </summary>
    public void Save() => _store?.Write(Placements);

    /// <summary>
    /// What <paramref name="kept"/> answers for each of <paramref name="items"/>, and what
    /// <paramref name="read"/> answers for the rest, read several at once as the disk allows. What is kept
    /// needs no disk, so it takes no place among the disk's own work.
    /// </summary>
    private static TResult?[] Each<TItem, TResult>(
        IReadOnlyList<TItem> items,
        Func<TItem, string> pathOf,
        Func<TItem, TResult?> kept,
        Func<TItem, TResult?> read,
        ScanTuner tuning,
        CancellationToken ct)
        where TResult : class
    {
        var answers = new TResult?[items.Count];
        var unread = new List<int>();

        for (var index = 0; index < items.Count; index++)
        {
            answers[index] = kept(items[index]);

            if (answers[index] is null)
            {
                unread.Add(index);
            }
        }

        var found = DiskBoundWork.Each(
            unread, index => pathOf(items[index]), tuning.For, ListingBudget.Shared, index => read(items[index]), ct);

        for (var next = 0; next < unread.Count; next++)
        {
            answers[unread[next]] = found[next];
        }

        return answers;
    }

    private ConcurrentDictionary<string, Kept> Load()
    {
        var kept = new ConcurrentDictionary<string, Kept>(StringComparer.OrdinalIgnoreCase);

        foreach (var stored in _store?.Load() ?? [])
        {
            kept[stored.Path] = new Kept(stored.Length, stored.LastWrittenUtc, stored.Placement, false, null);
        }

        return kept;
    }

    private List<ClaudeCodeStoredPlacement> Placements()
    {
        var placements = new List<ClaudeCodeStoredPlacement>(_kept.Value.Count);

        foreach (var (path, kept) in _kept.Value)
        {
            if (kept.Placement is { } placement)
            {
                placements.Add(new ClaudeCodeStoredPlacement(path, kept.Length, kept.LastWrittenUtc, placement));
            }
        }

        return placements;
    }

    /// <summary>The conversation where <paramref name="transcript"/>'s title is kept for it as it is now, or null.</summary>
    private ClaudeCodeConversation? KeptConversation(ClaudeCodeTranscript transcript, ClaudeCodePlacement placement) =>
        Current(transcript) is { Titled: true } kept
            ? new ClaudeCodeConversation(placement.Project, placement.Started, kept.Title)
            : null;

    /// <summary>What is kept for <paramref name="transcript"/>, or null where nothing is kept for it as it is now.</summary>
    private Kept? Current(ClaudeCodeTranscript transcript) =>
        _kept.Value.TryGetValue(transcript.Path, out var kept) && kept.Describes(transcript) ? kept : null;

    /// <summary>
    /// Keeps what <paramref name="add"/> adds, beside whatever is already kept for the transcript as it is
    /// now, and in place of anything kept for it as it was before.
    /// </summary>
    private void Keep(ClaudeCodeTranscript transcript, Func<Kept, Kept> add)
    {
        var empty = new Kept(transcript.Length, transcript.LastWrittenUtc, null, false, null);

        _kept.Value.AddOrUpdate(
            transcript.Path,
            static (_, state) => state.add(state.empty),
            static (_, kept, state) => state.add(kept.Describes(state.transcript) ? kept : state.empty),
            (add, empty, transcript));
    }

    /// <param name="Length">The transcript's length when it was listed.</param>
    /// <param name="LastWrittenUtc">When it was last written, when it was listed.</param>
    /// <param name="Placement">Where and when its session was held, or null where it has not been read for that.</param>
    /// <param name="Titled">Whether its title has been read.</param>
    /// <param name="Title">The title read, or null where it has none.</param>
    private sealed record Kept(long Length, DateTime LastWrittenUtc, ClaudeCodePlacement? Placement, bool Titled, string? Title)
    {
        public bool Describes(ClaudeCodeTranscript transcript) =>
            Length == transcript.Length && LastWrittenUtc == transcript.LastWrittenUtc;
    }
}
