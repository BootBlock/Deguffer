namespace Deguffer.Testing;

/// <summary>What a fake git says about the repository it reads, beside what a test has it list.</summary>
public static class GitReplies
{
    /// <summary>
    /// Has <paramref name="git"/> answer that the folder it starts in is the top of the work tree it reads
    /// and that it reads the <c>.git</c> folder there, as in a healthy repository. Without it, a listing is taken for another repository's.
    /// </summary>
    public static FakeProcessRunner ReadingTheRepositoryAsked(this FakeProcessRunner runner, string git) =>
        runner.Responding(git, "rev-parse", "true\n\n.git\n");
}
