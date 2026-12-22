using Deguffer.Core.Execution;
using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// The sentence the temporary files row says about the age limit in force (§5.3).
///
/// <para>Three sentences, because there are three states and the difference between them is a rule
/// and its absence. Saying "only what nothing has touched for 0 days is offered" would read like a
/// safeguard and describe none.</para>
///
/// <para>The alarming one is chosen on the guard in force rather than on the row's own: with no
/// floor but a guard the user set, recent files are held back after all, and a warning saying
/// otherwise would contradict the note <see cref="CleanupProviderBase"/> adds a moment later.</para>
/// </summary>
internal static class TemporaryFileAgeNote
{
    /// <param name="floor">The row's own age limit, which is off where the setting is zero.</param>
    /// <param name="effective">The stricter of <paramref name="floor"/> and the user's guard on recently changed files.</param>
    public static PlanNote For(MinimumAge floor, MinimumAge effective) =>
        (floor.IsOn, effective.IsOn) switch
        {
            (true, _) => new PlanNote(
                PlanNoteSeverity.Information,
                $"Only what nothing has touched for {floor.Describe()} is offered. A temporary "
                + "folder holds live working files among abandoned ones, and there is nothing but "
                + "age to tell them apart."),

            // No limit of its own, and the user's guard is the whole of what holds anything back.
            // Information rather than a warning, because something does.
            (false, true) => new PlanNote(
                PlanNoteSeverity.Information,
                "No age limit is set for temporary files, so the only thing holding anything back "
                + "here is your guard on recently changed files."),

            _ => new PlanNote(
                PlanNoteSeverity.Warning,
                "No age limit is set, so everything in these folders is offered however recently it "
                + "was written. A temporary folder holds live working files among abandoned ones, "
                + "and age is the only thing that tells them apart. Anything a running program is "
                + "working in, or holds open, is still left alone."),
        };
}
