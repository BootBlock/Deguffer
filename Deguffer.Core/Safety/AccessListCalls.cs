using System.Runtime.InteropServices;
using System.Security.AccessControl;
using Microsoft.Win32.SafeHandles;

namespace Deguffer.Core.Safety;

/// <summary>
/// Reads the owner and the access list of the file or folder at a path in the form it reaches Windows,
/// or answers null where it is a link or Windows would not say.
/// </summary>
internal delegate RawSecurityDescriptor? AccessListReader(string extendedPath);

/// <summary>
/// The Win32 call that says who owns a file or folder and who may change it.
///
/// <para><b>Through one handle, opened on the entry itself.</b> The framework's <c>GetAccessControl</c>
/// takes a path and follows a link on it, so it would describe what a link points at. Whoever made
/// the link can point it elsewhere a moment later, and a separate look for a link leaves that same
/// moment open. One handle answers both questions about one entry.</para>
/// </summary>
internal static partial class AccessListCalls
{
    /// <summary><c>READ_CONTROL | FILE_READ_ATTRIBUTES</c>.</summary>
    private const uint ReadAccessListAndAttributes = 0x0002_0000 | 0x0080;

    private const uint ShareAll = 0x0007;
    private const uint OpenExisting = 3;

    /// <summary><c>FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT</c>.</summary>
    private const uint TheEntryItself = 0x0200_0000 | 0x0020_0000;

    /// <summary><c>OWNER_SECURITY_INFORMATION | DACL_SECURITY_INFORMATION</c>.</summary>
    private const uint OwnerAndAccessList = 0x1 | 0x4;

    /// <inheritdoc cref="AccessListReader"/>
    /// <param name="extendedPath">The path in the extended form §6.3 requires.</param>
    public static RawSecurityDescriptor? Read(string extendedPath)
    {
        using var handle = FileInformation.CreateFile(
            extendedPath,
            ReadAccessListAndAttributes,
            ShareAll,
            securityAttributes: 0,
            OpenExisting,
            TheEntryItself,
            templateFile: 0);

        if (handle.IsInvalid
            || !FileInformation.TryBasic(handle, out var basic)
            || (basic.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0)
        {
            return null;
        }

        // Asked with no room, the call fails and says how much the answer needs.
        GetKernelObjectSecurity(handle, OwnerAndAccessList, [], 0, out var needed);
        var descriptor = new byte[needed];

        return needed > 0 && GetKernelObjectSecurity(handle, OwnerAndAccessList, descriptor, needed, out _)
            ? new RawSecurityDescriptor(descriptor, 0)
            : null;
    }

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetKernelObjectSecurity(
        SafeFileHandle handle,
        uint requestedInformation,
        [Out] byte[] securityDescriptor,
        uint length,
        out uint lengthNeeded);
}
