namespace Deguffer.App.Shell;

/// <summary>
/// The components Deguffer redistributes, which About credits, and the licence files that ship beside
/// the app. Each build is self-contained (§6.3), so the .NET runtime and the Windows App SDK ship inside
/// it alongside the referenced packages.
///
/// <para>The build writes the list (build/ThirdPartyNotices.targets), from the same reading of the
/// packages as the notices file, so the two name the same components.</para>
/// </summary>
public static partial class ThirdPartyNotices
{
    /// <summary>The licence text and the notices of every component.</summary>
    public static string NoticesPath { get; } = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt");

    /// <summary>Deguffer's own licence.</summary>
    public static string LicencePath { get; } = Path.Combine(AppContext.BaseDirectory, "LICENSE.txt");
}
