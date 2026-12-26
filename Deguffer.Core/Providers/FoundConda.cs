using Deguffer.Core.Execution;

namespace Deguffer.Core.Providers;

/// <summary>What the search for conda found.</summary>
internal abstract record FoundConda
{
    private FoundConda()
    {
    }

    /// <param name="Program">The conda Deguffer starts.</param>
    /// <param name="StillKept">
    /// Asked again before the clean, for a conda in a folder every account shares. Null for one that
    /// <c>PATH</c>, a variable or the user's own profile gave.
    /// </param>
    public sealed record Ready(string Program, ICommandTargetCheck? StillKept) : FoundConda;

    /// <param name="Program">
    /// A conda that is there and is not started, because an account other than an administrator may have put
    /// it there or changed it.
    /// </param>
    public sealed record NotStarted(string Program) : FoundConda;

    /// <summary>No conda is installed.</summary>
    public sealed record Missing : FoundConda;
}
