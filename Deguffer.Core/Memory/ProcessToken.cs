using System.Runtime.InteropServices;
using System.Security.Principal;
using Deguffer.Core.Safety;
using Microsoft.Win32.SafeHandles;

namespace Deguffer.Core.Memory;

/// <summary>
/// Reads the account and the integrity level out of one process's token, which is where §7.2.1 takes
/// both from: the token's user answers whose process it is, and its mandatory label answers whether
/// Deguffer may post to its windows at all.
///
/// <para>The process handle needs only <c>PROCESS_QUERY_LIMITED_INFORMATION</c>, which
/// <c>OpenProcessToken</c> documents, and the token is opened for <c>TOKEN_QUERY</c> alone. Either
/// step failing reads as a fact that could not be read rather than as an answer.</para>
/// </summary>
internal static partial class ProcessToken
{
    public static TokenFacts Read(nint process)
    {
        if (!TokenNative.OpenProcessToken(process, TokenNative.TokenQuery, out var token))
        {
            token.Dispose();
            return default;
        }

        using (token)
        {
            return new TokenFacts(User(token), Integrity(token));
        }
    }

    /// <summary>
    /// <c>TOKEN_USER</c> opens with a <c>SID_AND_ATTRIBUTES</c>, whose first member points at the
    /// security identifier inside the same buffer.
    /// </summary>
    private static string? User(SafeAccessTokenHandle token)
    {
        var buffer = TokenNative.Information(token, TokenNative.TokenUser);

        if (buffer == 0)
        {
            return null;
        }

        try
        {
            return new SecurityIdentifier(Marshal.ReadIntPtr(buffer)).Value;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// The integrity level is the last subauthority of the label's security identifier, which is how
    /// Microsoft's own sample reads it
    /// (<see href="https://learn.microsoft.com/en-us/previous-versions/dotnet/articles/bb625966(v=msdn.10)">Appendix
    /// D</see>). The subauthority is unsigned, so it is widened rather than kept in the signed integer
    /// it is read into: <see cref="IntegrityLevel"/> holds what that costs otherwise.
    /// </summary>
    private static long? Integrity(SafeAccessTokenHandle token)
    {
        var buffer = TokenNative.Information(token, TokenNative.TokenIntegrityLevel);

        if (buffer == 0)
        {
            return null;
        }

        try
        {
            var label = Marshal.ReadIntPtr(buffer);
            var subauthorities = Marshal.ReadByte(GetSidSubAuthorityCount(label));

            return subauthorities == 0
                ? null
                : (uint)Marshal.ReadInt32(GetSidSubAuthority(label, (uint)(subauthorities - 1)));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [LibraryImport("advapi32.dll")]
    private static partial nint GetSidSubAuthorityCount(nint sid);

    [LibraryImport("advapi32.dll")]
    private static partial nint GetSidSubAuthority(nint sid, uint index);
}
