using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// What a tool answered, most often where it keeps something, kept for as long as everything the tool
/// read to say so reads the same (#447).
///
/// <para><b>Why it outlives a pass.</b> Starting a package manager costs from a tenth of a second to
/// a second, and every preview, every rescan, every Explore scan and every duplicate search asked each
/// one again. Explore builds a fresh set of providers for each policy, so a memory kept by a provider
/// would die with it: one memory serves every provider that asks through the same runner.</para>
///
/// <para><b>Only an answer its inputs decide.</b> What a cache holds (a dry run, a listing) changes
/// whenever the tool is used, and nothing here could notice, so those questions stay in the provider's
/// <see cref="PassMemo{T}"/>. What a repository tracks is written in its index, which is an input like
/// any other, so git's answer is kept (<see cref="GitIndexInputs"/>).</para>
///
/// <para><b>An answer is trusted only once its inputs read the same before the tool started and after
/// it answered.</b> A file the tool read can be edited, deleted, or moved in or away while it runs,
/// and only a reading from before the start can show that: a deleted file leaves no time to compare,
/// and a moved one keeps its old times. Nor do the folders above the inputs say it reliably, because
/// tools write in them as they answer (pnpm leaves an entry in its home folder and in the folder it
/// runs in). Where only an answer names the inputs, those to read beforehand are the last answer's, so the
/// first answer to a question is held untrusted, and the next ask confirms it only by giving the same answer: an answer
/// given from a state that came and went during the ask, or that changed while every declared input
/// stayed the same, is not one the inputs account for.</para>
///
/// <para><b>What is never trusted.</b> A failed or cancelled ask; an answer the tool did not give
/// (<see cref="ToolQuestion{T}.IsAnswer"/>); an answer whose inputs could not all be read; and an
/// answer whose inputs were written at or after the moment the tool was started, less
/// <see cref="CoarseTimes"/>, because a file system that keeps coarse times can give a write during
/// the ask the time it had before.</para>
///
/// <para><b>Public only so a public provider can take one</b> (a test hands two providers the same
/// memory, as two Explore builds share <see cref="Shared"/>). Asking stays inside Core.</para>
///
/// <para><b>Two askers at once both ask.</b> Sharing one ask between them would hand one caller the
/// cancellation of another, and two Explore builds rarely overlap. Either answer is right, so the
/// later one stands, joined with the other's where each asked about its own parts
/// (<see cref="AskForEachAsync{T}"/>).</para>
/// </summary>
public sealed class ToolAnswerMemory
{
    /// <summary>
    /// How much earlier than the tool's start an input may be written and still be taken as read: the
    /// two seconds FAT keeps a last-write time to, so a file written just after the start is never
    /// stamped as just before it.
    /// </summary>
    internal static readonly TimeSpan CoarseTimes = TimeSpan.FromSeconds(2);

    /// <summary>What the tools <see cref="ProcessRunner.Default"/> starts have said, for the whole process.</summary>
    public static readonly ToolAnswerMemory Shared = new(TimeProvider.System);

    private readonly ConcurrentDictionary<string, Remembered> _answers = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;

    /// <param name="time">The clock an ask's start is read from, to compare with its inputs' times.</param>
    public ToolAnswerMemory(TimeProvider time)
    {
        _time = time;
    }

    /// <summary>
    /// The memory for answers <paramref name="runner"/>'s tools give: <see cref="Shared"/> for the
    /// runner every provider uses unless told otherwise, and a memory of its own for any other, so a
    /// test's fake runner is never answered with what another runner heard.
    /// </summary>
    public static ToolAnswerMemory For(IProcessRunner? runner) =>
        runner is null || ReferenceEquals(runner, ProcessRunner.Default) ? Shared : new(TimeProvider.System);

    /// <summary>
    /// The trusted answer where the tool's inputs read as they did when it gave it, or the tool's answer
    /// now, which is then held (<see cref="AskAfreshAsync{T}"/>).
    /// </summary>
    internal async Task<T> AskAsync<T>(ToolQuestion<T> question, CancellationToken ct)
    {
        if (!_answers.TryGetValue(question.Key, out var held) || held.Answer is not T last)
        {
            return await AskAndHoldAsync(question, last: default, before: null, ct).ConfigureAwait(false);
        }

        // One reading serves both: what the trusted answer is checked by, and what the ask that
        // replaces it compares its own reading with.
        var now = question.InputsOf(last).Read(question.Environment);

        return held.Trusted && now.Matches(held.Fingerprint)
            ? last
            : await AskAndHoldAsync(question, last, now, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The trusted answer where the tool's inputs read as they did when it gave it, and nothing asked of
    /// the tool where they do not: for a caller that shares one ask of the tool with another
    /// (<see cref="AskAfreshAsync{T}"/>) rather than have this memory start a second.
    /// </summary>
    internal bool TryRecall<T>(ToolQuestion<T> question, [MaybeNullWhen(false)] out T answer)
    {
        if (_answers.TryGetValue(question.Key, out var held)
            && held is { Trusted: true, Answer: T last }
            && question.InputsOf(last).Read(question.Environment).Matches(held.Fingerprint))
        {
            answer = last;
            return true;
        }

        answer = default;
        return false;
    }

    /// <summary>
    /// The tool's answer now, whatever is held, and then held: trusted where the inputs the last answer
    /// named read the same before the tool started as after it answered. For a row that deletes paths
    /// under the location it plans from, where a missed input would move a deletion (§5.2) rather than
    /// misstate a figure.
    /// </summary>
    internal Task<T> AskAfreshAsync<T>(ToolQuestion<T> question, CancellationToken ct) =>
        _answers.TryGetValue(question.Key, out var held) && held.Answer is T last
            ? AskAndHoldAsync(question, last, question.InputsOf(last).Read(question.Environment), ct)
            : AskAndHoldAsync(question, last: default, before: null, ct);

    /// <summary>
    /// The tool's answer for each of <paramref name="parts"/>: the remembered one where the tool's inputs
    /// read as they did when it gave it, and the tool's own now for every other, asked in one go. The result
    /// may hold parts nobody asked for this time, and leaves out each one the tool did not answer for.
    ///
    /// <para><b>The first answer is trusted here</b>, where <see cref="AskAsync{T}"/> waits for a second.
    /// That one learns what the tool reads from its answer, so nothing was read before the first ask to
    /// compare with. Here the inputs are found before the tool starts
    /// (<see cref="ToolPartsQuestion{T}.ReadInputs"/>). Everything else that keeps an answer from being
    /// trusted holds: inputs that differ after the ask, that could not all be read, or that were written
    /// within <see cref="CoarseTimes"/> of its start.</para>
    ///
    /// <para><b>Callers with different parts add to one another.</b> Each row asks about its own folders in
    /// the same repository, so an answer joins those held for the same inputs rather than replacing
    /// them.</para>
    /// </summary>
    internal async Task<IReadOnlyDictionary<string, T>> AskForEachAsync<T>(
        ToolPartsQuestion<T> question, IReadOnlyList<string> parts, CancellationToken ct)
    {
        var started = (_time.GetUtcNow() - CoarseTimes).ToFileTime();
        var before = question.ReadInputs()?.Read(question.Environment);

        var known = before is not null && _answers.TryGetValue(question.Key, out var held) ? PartsOf<T>(held, before) : null;
        var missing = known is null ? parts : [.. parts.Where(part => !known.ContainsKey(part))];

        if (missing.Count == 0)
        {
            return known ?? new Dictionary<string, T>();
        }

        var given = await question.Ask(missing, ct).ConfigureAwait(false);

        if (given.Count > 0
            && before is { IsComplete: true }
            && before.Newest < started
            && question.ReadInputs()?.Read(question.Environment) is { } after
            && before.Matches(after))
        {
            _answers.AddOrUpdate(
                question.Key,
                _ => new Remembered(given, after, Trusted: true),
                (_, held) => new Remembered(Joined(PartsOf<T>(held, after), given), after, Trusted: true));
        }

        return Joined(known, given);
    }

    /// <summary>The parts <paramref name="held"/> answers for, or null where the inputs no longer read as they did.</summary>
    private static IReadOnlyDictionary<string, T>? PartsOf<T>(Remembered held, ToolFingerprint now) =>
        held is { Trusted: true, Answer: IReadOnlyDictionary<string, T> parts } && now.Matches(held.Fingerprint) ? parts : null;

    /// <summary>Both sets of parts, <paramref name="given"/> standing where they share one. A new set, because a held one is read by others.</summary>
    private static IReadOnlyDictionary<string, T> Joined<T>(IReadOnlyDictionary<string, T>? known, IReadOnlyDictionary<string, T> given)
    {
        if (known is null)
        {
            return given;
        }

        // Paths, so a part asked for in another case is the same part.
        var joined = new Dictionary<string, T>(known, StringComparer.OrdinalIgnoreCase);

        foreach (var (part, answer) in given)
        {
            joined[part] = answer;
        }

        return joined;
    }

    /// <param name="last">The answer held before this ask, which the new one must equal to be trusted.</param>
    /// <param name="before">What the inputs <paramref name="last"/> named read before the tool started, or null where none is held.</param>
    private async Task<T> AskAndHoldAsync<T>(ToolQuestion<T> question, T? last, ToolFingerprint? before, CancellationToken ct)
    {
        var started = (_time.GetUtcNow() - CoarseTimes).ToFileTime();
        var answer = await question.Ask(ct).ConfigureAwait(false);

        if (question.IsAnswer(answer) && question.InputsOf(answer).Read(question.Environment) is { IsComplete: true } after)
        {
            var trusted = before is not null
                && EqualityComparer<T>.Default.Equals(last, answer)
                && before.Matches(after)
                && after.Newest < started;

            _answers[question.Key] = new Remembered(answer, after, trusted);
        }
        else
        {
            _answers.TryRemove(question.Key, out _);
        }

        return answer;
    }

    /// <summary>Whether a trusted answer to <paramref name="key"/> is held, for the tests of what is kept.</summary>
    internal bool Holds(string key) => _answers.TryGetValue(key, out var held) && held.Trusted;

    /// <param name="Answer">The tool's answer.</param>
    /// <param name="Fingerprint">What its inputs read once it answered.</param>
    /// <param name="Trusted">
    /// Whether the inputs read the same before the tool started, so the answer may be served. An answer
    /// held untrusted names the inputs the next ask reads before it starts the tool.
    /// </param>
    private sealed record Remembered(object? Answer, ToolFingerprint Fingerprint, bool Trusted);
}
