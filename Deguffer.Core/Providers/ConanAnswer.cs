using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// What Conan printed to one question about where it keeps things, before anything is made of it.
///
/// <para><b>The printed text is what is remembered, never the judgement.</b> <see cref="ConanLocation"/>
/// holds each answer to the home and the store Deguffer worked out in this pass, to the configuration
/// files as they are now, and to the folders that may be examined as Conan's. Those are read every pass
/// and need no Conan, so a remembered answer passes the same checks a new one does.</para>
/// </summary>
/// <param name="Succeeded">Whether Conan answered at all.</param>
/// <param name="Output">What it printed to standard output.</param>
/// <param name="Message">What it said, for a plan to quote.</param>
internal sealed record ConanAnswer(bool Succeeded, string Output, string Message)
{
    /// <summary>Asks where the home is.</summary>
    public const string HomeQuery = "config home";

    /// <summary>Asks which folder the package store is set to.</summary>
    public const string StoreQuery = $"config show {ConanConfigOutput.StoragePathSetting}";

    /// <summary>The question <paramref name="query"/> puts to Conan, for <see cref="ToolAnswerMemory"/>.</summary>
    /// <param name="home">The home Conan was worked out to use, whose configuration files it reads.</param>
    /// <param name="isAnswer">Whether what a successful query printed can be read as an answer.</param>
    public static ToolQuestion<ConanAnswer> Question(
        IProcessRunner runner,
        string conan,
        IUserEnvironment environment,
        string home,
        string query,
        Func<string, bool> isAnswer) =>
        new(
            $"{query}|{conan}",
            environment.ToolEnvironment,
            _ => InputsOf(conan, environment, home),
            answer => answer.Succeeded && isAnswer(answer.Output),
            async ct =>
            {
                var outcome = await runner.RunAsync(conan, query, ToolRun.Query, ct).ConfigureAwait(false);

                return new ConanAnswer(outcome.Succeeded, outcome.StandardOutput, outcome.Message);
            });

    /// <summary>
    /// Conan itself, a <c>.conanrc</c> in the folder it runs in or any above it, and the two files of the
    /// home that can name a store (<see cref="ConanGlobalConf"/>). <c>CONAN_HOME</c> is in the
    /// fingerprint with every other variable.
    /// </summary>
    private static ToolInputs InputsOf(string conan, IUserEnvironment environment, string home) =>
        PythonProgramInputs.Of(conan, environment).Inputs.And(new ToolInputs
        {
            Files =
            [
                .. ToolInputs.InEachFolderUp(ToolInputs.WorkingDirectory(environment), ConanRc.FileName),
                Path.Combine(home, ConanGlobalConf.FileName),
                Path.Combine(home, ConanGlobalConf.UserFileName),
            ],
        });
}
