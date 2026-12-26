using Deguffer.Core.Execution;

namespace Deguffer.Core.Providers;

/// <summary>
/// Whether the conda the plan found in a folder every account shares is still one only administrators can
/// change. An installation removed after the preview leaves its name free, and any account may then create
/// a folder of that name.
/// </summary>
/// <param name="isKept">Judges a <c>conda.exe</c> afresh, as the search first did.</param>
internal sealed class CondaStillKept(Func<string, CancellationToken, Task<bool>> isKept) : ICommandTargetCheck
{
    public async Task<string?> WhyNotAsync(RunCommandStep step, CancellationToken ct) =>
        await isKept(step.FileName, ct).ConfigureAwait(false)
            ? null
            : "Deguffer can no longer confirm that no account other than an administrator can change conda";
}
