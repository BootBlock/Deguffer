using System.Collections.Frozen;

namespace Deguffer.Core.Safety;

/// <summary>
/// What becomes of a tool's command once it has started and the run is cancelled.
/// </summary>
public enum CancelledCommand
{
    /// <summary>
    /// The tool and every process it started are ended, and the run reports the cancellation. For a
    /// tool that can stop part-way without harm: what it had removed is gone, and what it had not is
    /// still there for the next clean.
    /// </summary>
    Ended,

    /// <summary>
    /// The tool is left to finish, and its output is read until it exits. For a tool whose half-done
    /// work is damage rather than a smaller result: DISM ended mid-servicing risks the component
    /// store. Never ended by Deguffer at all, so closing Deguffer does not end it either.
    /// </summary>
    Finishes,
}

/// <summary>
/// How Deguffer reads the text a tool writes to its standard output and error.
/// </summary>
public enum ToolOutputEncoding
{
    /// <summary>
    /// The console's output code page where Deguffer has a console, and UTF-8 where it has none, which
    /// is the app's case. This is how <see cref="System.Diagnostics.Process"/> read a redirected output,
    /// and every parser of tool output was written against it.
    /// </summary>
    ConsoleCodePage,

    /// <summary>
    /// UTF-8 whatever the console's code page, for a tool that writes UTF-8 to a pipe however the
    /// console is set. Read in a console's OEM code page such as 850, a non-ASCII path such a tool
    /// prints reaches its parser mangled, and matches nothing it is compared with.
    /// </summary>
    Utf8,
}

/// <summary>The rights a tool is started with.</summary>
public enum ToolRights
{
    /// <summary>
    /// Those the user's own programs have, whether or not Deguffer has more
    /// (<see cref="OrdinaryRights"/>). For every tool that is the user's, or that reads their settings.
    /// </summary>
    Ordinary,

    /// <summary>
    /// Deguffer's own, for work that only an administrator may do. Only for a tool in Windows' own
    /// system folder, which is started away from everything the user's programs may change
    /// (<see cref="AdministratorSurroundings"/>).
    /// </summary>
    Administrator,
}

/// <summary>
/// How long a started tool may run, what a cancellation does to it, which environment and
/// rights it starts with, and how its output is read. Every <see cref="IProcessRunner.RunAsync"/> names one, because each is a decision about that
/// tool rather than a property of the runner.
///
/// <para>A tool that may be ended runs in a job object Deguffer holds open for its whole life and
/// closes only by exiting, so neither it nor anything it starts outlives Deguffer. One that
/// <see cref="CancelledCommand.Finishes"/> is outside it, for the reason it is not ended on cancel.</para>
/// </summary>
public sealed record ToolRun
{
    /// <summary>
    /// How long a query is given by default. A query only reads, and the slowest the providers ask
    /// (<c>conda clean --dry-run</c> over a large package cache, <c>conda info</c> on a cold start)
    /// answers in well under a minute. Long enough for a machine under load, and short enough that a
    /// tool that hangs does not hold the scan until the user notices.
    /// </summary>
    public static readonly TimeSpan QueryLimit = TimeSpan.FromMinutes(2);

    private ToolRun(CancelledCommand whenCancelled, TimeSpan? limit)
    {
        WhenCancelled = whenCancelled;
        Limit = limit;
    }

    /// <summary>A read-only query, ended at <see cref="QueryLimit"/> or when the run is cancelled.</summary>
    public static ToolRun Query { get; } = new(CancelledCommand.Ended, QueryLimit);

    public CancelledCommand WhenCancelled { get; }

    /// <summary>
    /// Every variable the tool starts with, or null for this process's own, which is what a tool
    /// Deguffer starts is given unless a caller has a reason to ask otherwise.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Environment { get; private init; }

    /// <summary>
    /// How the tool's output is read. <see cref="ToolOutputEncoding.ConsoleCodePage"/> unless the
    /// caller knows the tool writes something else (<see cref="WritingIn"/>).
    /// </summary>
    public ToolOutputEncoding Output { get; private init; }

    /// <summary>The rights the tool starts with, which are the ordinary ones unless the caller asked otherwise.</summary>
    public ToolRights Rights { get; private init; }

    /// <summary>
    /// Variables the tool starts without, whichever environment it is otherwise given, compared without
    /// regard to case as Windows compares them. Empty for every tool that reads its environment as
    /// given.
    /// </summary>
    public IReadOnlySet<string> Unset { get; private init; } = FrozenSet<string>.Empty;

    /// <summary>
    /// Variables set for this run over whichever environment it is otherwise given, after
    /// <see cref="Unset"/> took its own out. Empty for every tool that needs none of its own.
    /// </summary>
    public IReadOnlyDictionary<string, string> Set { get; private init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>
    /// How long the tool may run before it is ended and the run fails, or null for no limit. Only a
    /// tool that is <see cref="CancelledCommand.Ended"/> has one: a limit on one that
    /// <see cref="CancelledCommand.Finishes"/> could not be enforced without the harm it exists to avoid.
    /// </summary>
    public TimeSpan? Limit { get; }

    /// <summary>A read-only query that is known to take longer than <see cref="QueryLimit"/>.</summary>
    public static ToolRun QueryWithin(TimeSpan limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero);
        return new ToolRun(CancelledCommand.Ended, limit);
    }

    /// <summary>
    /// A command that changes something, with no time limit: a clean of a large cache takes as long as
    /// it takes, and the user's Cancel is what bounds it.
    /// </summary>
    public static ToolRun Command(CancelledCommand whenCancelled) => new(whenCancelled, limit: null);

    /// <summary>
    /// This run, started with <paramref name="environment"/> in place of this process's own variables:
    /// the environment a tool the user starts now would have (<see cref="IUserEnvironment.ChangedEnvironment"/>),
    /// for a query of where that tool keeps its folders.
    /// </summary>
    public ToolRun StartedWith(IReadOnlyDictionary<string, string> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return this with { Environment = environment };
    }

    /// <summary>
    /// This run, with <paramref name="name"/> set to <paramref name="value"/> for the tool alone, over
    /// whatever it was to start with: for an instruction a tool takes only from its environment.
    /// </summary>
    public ToolRun Setting(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);

        return this with
        {
            Set = new Dictionary<string, string>(Set, StringComparer.OrdinalIgnoreCase) { [name] = value },
        };
    }

    /// <summary>This run, with the tool started with <paramref name="rights"/>.</summary>
    public ToolRun With(ToolRights rights) => this with { Rights = rights };

    /// <summary>This run, with every one of <paramref name="variables"/> set as <see cref="Setting(string, string)"/> sets one.</summary>
    public ToolRun Setting(IReadOnlyDictionary<string, string> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);

        // The same run where nothing is added, as Without gives.
        return variables.Count == 0
            ? this
            : this with
            {
                Set = new Dictionary<string, string>([.. Set.Where(own => !variables.ContainsKey(own.Key)), .. variables], StringComparer.OrdinalIgnoreCase),
            };
    }

    /// <summary>This run, with the tool's output read as <paramref name="output"/>.</summary>
    public ToolRun WritingIn(ToolOutputEncoding output) => this with { Output = output };

    /// <summary>
    /// This run, started without <paramref name="names"/> as well as whatever it was already to start
    /// without: for a tool that reads a variable as an instruction about which files to act on, where
    /// the value Deguffer inherited was set for some other work (<see cref="Providers.GitRun"/>).
    /// </summary>
    public ToolRun Without(IReadOnlySet<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);

        // The same run where nothing is added, so a command that unsets nothing is the run it always was.
        return names.All(Unset.Contains)
            ? this
            : this with { Unset = Unset.Union(names).ToFrozenSet(StringComparer.OrdinalIgnoreCase) };
    }
}
