using System.ComponentModel;
using Microsoft.Win32.SafeHandles;

namespace Deguffer.Core.Safety;

/// <summary>
/// The rights a program Deguffer starts is given: those the user's own programs have, whatever
/// Deguffer itself was given.
///
/// <para><b>Why they differ.</b> Deguffer can be opened again as administrator. What it starts then is
/// mostly the user's: a tool found on their <c>PATH</c>, an uninstaller in their profile, a document.
/// Any of the user's programs may change one of those files, or the settings it reads, without asking,
/// so none of them may be given rights the user's programs do not already have. Only a tool of
/// Windows' own, for work that needs the rights, keeps them (<see cref="ToolRights.Administrator"/>).</para>
///
/// <para><b>Two ways to the same rights.</b> A tool whose output Deguffer reads starts with
/// <see cref="Token"/>, because the desktop shell cannot hand output back. Anything started for the
/// user to use starts from the desktop itself (<c>Starting.DesktopRelay</c>), so it can ask for
/// administrator rights with Windows' own prompt.</para>
/// </summary>
public sealed class OrdinaryRights
{
    public static OrdinaryRights Current { get; } =
        new(Environment.IsPrivilegedProcess, DesktopIsElevated, ReducedToken.OfThisProcess);

    /// <summary>
    /// For a program that is to have whatever rights this process has: a command that the person at a
    /// prompt typed for the benchmark to run, which needs the rights of that prompt. Never for the app.
    /// </summary>
    internal static OrdinaryRights SameAsThisProcess { get; } =
        new(isElevated: false, () => false, ReducedToken.OfThisProcess);

    private readonly bool _isElevated;
    private readonly Func<bool?> _desktopIsElevated;
    private readonly Lazy<SafeAccessTokenHandle> _token;

    /// <param name="isElevated">Whether this process has administrator rights.</param>
    /// <param name="desktopIsElevated">
    /// Whether the user's own programs have them too, or null where nobody can say. Then they are taken to
    /// have fewer.
    /// </param>
    /// <param name="reduce">Makes this process's token without them. Not kept where it throws.</param>
    internal OrdinaryRights(bool isElevated, Func<bool?> desktopIsElevated, Func<SafeAccessTokenHandle> reduce)
    {
        _isElevated = isElevated;
        _desktopIsElevated = desktopIsElevated;
        _token = new Lazy<SafeAccessTokenHandle>(reduce, LazyThreadSafetyMode.PublicationOnly);
    }

    /// <summary>
    /// Whether the user's own programs have fewer rights than this process. False where Deguffer is not
    /// an administrator, and where the desktop is one as well: there are then no lesser rights that the
    /// user's programs are held to.
    /// </summary>
    public bool AreLess => _isElevated && _desktopIsElevated() is not true;

    /// <summary>
    /// The token a tool starts with, or null where it may have this process's own. The caller does not
    /// dispose it.
    /// </summary>
    /// <exception cref="Win32Exception">Windows would not make the token.</exception>
    internal SafeAccessTokenHandle? Token => AreLess ? _token.Value : null;

    private static bool? DesktopIsElevated()
    {
        using var desktop = DesktopShell.Open();

        return desktop?.IsElevated;
    }
}
