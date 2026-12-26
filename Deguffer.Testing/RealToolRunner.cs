using Deguffer.Core.Safety;

namespace Deguffer.Testing;

/// <summary>
/// The real runner, for a test that starts a real tool and is not about the rights it gets.
///
/// <para>The tool has the rights of the test process. The app's own runner takes administrator rights
/// away, so under an administrator the tool would be somebody else than the test: git refuses a scratch
/// repository that the administrators group owns, which is who owns what an administrator's test makes.
/// A build agent runs the suite that way. <c>OrdinaryRightsTests</c> is where those rights are proved.</para>
/// </summary>
internal static class RealToolRunner
{
    /// <summary>Runs in the folder the app's own runner does.</summary>
    public static readonly ProcessRunner Default = In(ProcessRunner.WorkingDirectoryFor(UserEnvironment.Current));

    public static ProcessRunner In(string folder) => In(folder, () => ToolJob.Lifetime);

    public static ProcessRunner In(string folder, Func<ToolJob> lifetime) => new(folder, lifetime, OrdinaryRights.SameAsThisProcess);
}
