namespace Deguffer.Core.Execution;

/// <summary>
/// How much of what Deguffer recognises a Storage scan measured: <paramref name="Measured"/>
/// locations of <paramref name="Recognised"/>. Equal for a full scan, and fewer for a scan of the
/// locations the user chose. See <see cref="Configuration.ProviderChoice"/>.
/// </summary>
public readonly record struct ScanCoverage(int Measured, int Recognised)
{
    /// <summary>
    /// The same scan as <paramref name="shown"/> stands now, which does not count a row with no answer
    /// yet. A pass with a row still to land has not measured everything it set out to.
    /// </summary>
    public ScanCoverage Of(IEnumerable<Finding> shown)
    {
        ArgumentNullException.ThrowIfNull(shown);

        return this with { Measured = Measured - shown.Count(finding => finding.Plan is { LacksItsAnswer: true }) };
    }
}
