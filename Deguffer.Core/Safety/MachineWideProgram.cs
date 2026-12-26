using System.Security.AccessControl;
using System.Security.Principal;

namespace Deguffer.Core.Safety;

/// <summary>
/// Whether a program Deguffer found in a folder every account shares may be started, which is only where
/// no account but an administrator could have put it there or changed it.
///
/// <para><b>Why the question is asked.</b> Windows lets a standard user create folders in
/// <c>C:\ProgramData</c>, and gives whoever creates one full control of it. A program found there by
/// looking in a vendor's usual install folder may therefore be another account's, and starting it
/// would run that account's code as the person using Deguffer, or as an administrator where
/// Deguffer is one. A program named by <c>PATH</c> or by a variable is a choice this account or an
/// administrator made, and is not asked about here.</para>
///
/// <para><b>What passes.</b> The program, and each folder on the way to it, belongs to the system or to
/// administrators, none of them is a link, and nobody else is allowed to change any of them.
/// Anything that cannot be read does not pass. A deny entry is not weighed, so it can only make this
/// stricter than Windows.</para>
/// </summary>
public sealed class MachineWideProgram
{
    /// <summary>The one instance the app runs with (G5).</summary>
    public static readonly MachineWideProgram Default = new(AccessListCalls.Read);

    /// <summary>
    /// Every right that changes what is at a path or who may change it: write or add a file, append or
    /// add a folder, write extended attributes, delete a child, write attributes, delete, change the
    /// access list, take ownership, and the two generic rights that include those. Writing attributes
    /// is one of them because it is enough to turn an empty folder into a link.
    /// </summary>
    private const int ChangeRights =
        0x0002 | 0x0004 | 0x0010 | 0x0040 | 0x0100 | 0x0001_0000 | 0x0004_0000 | 0x0008_0000 | 0x1000_0000 | 0x4000_0000;

    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);

    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>The account Windows installs its own files as, <c>NT SERVICE\TrustedInstaller</c>.</summary>
    private static readonly SecurityIdentifier TrustedInstaller =
        new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

    /// <summary>
    /// <c>OWNER RIGHTS</c>: what the owner may do, and the owner is judged on its own.
    /// </summary>
    private static readonly SecurityIdentifier OwnerRights = new("S-1-3-4");

    private readonly AccessListReader _read;

    /// <param name="read">
    /// Reads who owns an entry and who may change it. A test gives its own, because giving a file to
    /// administrators takes rights a test does not have.
    /// </param>
    internal MachineWideProgram(AccessListReader read) => _read = read;

    /// <summary>
    /// Whether only administrators and the system could have put <paramref name="program"/> where it is
    /// or changed it since.
    ///
    /// <para>Asked from the top down. Once a folder is known to be out of every other account's reach,
    /// what is inside it cannot be moved away and replaced while the rest is read.</para>
    /// </summary>
    /// <param name="sharedFolder">
    /// The folder every account shares, such as <c>C:\ProgramData</c>. It is Windows' own and is not
    /// itself judged: a standard user may add to it, and may not remove or rename what others put there.
    /// </param>
    /// <param name="program">The full path of a program somewhere below <paramref name="sharedFolder"/>.</param>
    public bool OnlyAdministratorsCanChange(string sharedFolder, string program)
    {
        var entries = new Stack<string>();

        for (var entry = program;
             !entry.Equals(sharedFolder, StringComparison.OrdinalIgnoreCase);
             entry = Path.GetDirectoryName(entry)
                 ?? throw new ArgumentException("The program is not below the shared folder.", nameof(program)))
        {
            entries.Push(entry);
        }

        return entries.All(OnlyAdministratorsCanChangeEntry);
    }

    /// <summary>
    /// The same question of one file or folder alone, for what a program loads from beside itself. The
    /// answer holds only where every folder above <paramref name="entry"/> has already passed.
    /// </summary>
    public bool OnlyAdministratorsCanChangeEntry(string entry) =>
        _read(LongPath.Extended(entry)) is { } security && IsKeptByAdministrators(security);

    private static bool IsKeptByAdministrators(RawSecurityDescriptor security) =>
        security.Owner is { } owner
        && IsTrusted(owner)

        // No list at all lets everyone do everything.
        && security.DiscretionaryAcl is { } list
        && list.Cast<GenericAce>().All(LeavesItAlone);

    /// <summary>
    /// Whether an entry of an access list lets nobody but the trusted accounts change what the list is on.
    /// One that only the entries created later inherit says nothing about this one, and an entry of a
    /// kind that is not understood is taken to allow the change.
    /// </summary>
    private static bool LeavesItAlone(GenericAce entry) =>
        entry.AceFlags.HasFlag(AceFlags.InheritOnly)
        || (entry is QualifiedAce known
            && (known.AceQualifier is AceQualifier.AccessDenied
                || (known.AccessMask & ChangeRights) == 0
                || IsTrusted(known.SecurityIdentifier)
                || known.SecurityIdentifier == OwnerRights));

    private static bool IsTrusted(SecurityIdentifier account) =>
        account == LocalSystem || account == Administrators || account == TrustedInstaller;
}
