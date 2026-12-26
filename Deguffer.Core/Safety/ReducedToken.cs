using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Deguffer.Core.Safety;

/// <summary>
/// This process's token, for the same account, with what makes it an administrator's taken out.
///
/// <para><c>LUA_TOKEN</c> alone leaves the integrity level high, and leaves new objects owned by and
/// open to the administrators group, which the token can no longer act as. So the level is lowered
/// and both are given to the account itself, as they are in the token the user signs in with.</para>
/// </summary>
internal static class ReducedToken
{
    /// <exception cref="Win32Exception">Windows would not make the token.</exception>
    public static SafeAccessTokenHandle OfThisProcess()
    {
        const uint access = TokenNative.TokenQuery | TokenNative.TokenDuplicate
            | TokenNative.TokenAssignPrimary | TokenNative.TokenAdjustDefault;

        var opened = TokenNative.OpenProcessToken(TokenNative.ThisProcess, access, out var own);

        using (own)
        {
            ThrowIfFailed(opened);

            if (!TokenNative.CreateRestrictedToken(own, TokenNative.LimitedUserToken, 0, 0, 0, 0, 0, 0, out var reduced))
            {
                var error = Marshal.GetLastPInvokeError();
                reduced.Dispose();
                throw new Win32Exception(error);
            }

            try
            {
                GiveToItsAccount(reduced);
                return reduced;
            }
            catch (Win32Exception)
            {
                reduced.Dispose();
                throw;
            }
        }
    }

    private static unsafe void GiveToItsAccount(SafeAccessTokenHandle token)
    {
        var account = AccountOf(token);
        var medium = Bytes(new SecurityIdentifier("S-1-16-8192"));

        var list = AccessListOf(account, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
        var owner = Bytes(account);

        fixed (byte* level = medium)
        fixed (byte* entries = list)
        fixed (byte* sid = owner)
        {
            var label = new SidAndAttributes { Sid = (nint)level, Attributes = GroupIntegrity };
            var ownedBy = (nint)sid;
            var allows = (nint)entries;

            ThrowIfFailed(TokenNative.SetTokenInformation(
                token, TokenNative.TokenIntegrityLevel, (nint)(&label), sizeof(SidAndAttributes) + medium.Length));
            ThrowIfFailed(TokenNative.SetTokenInformation(token, TokenNative.TokenOwner, (nint)(&ownedBy), sizeof(nint)));
            ThrowIfFailed(TokenNative.SetTokenInformation(token, TokenNative.TokenDefaultDacl, (nint)(&allows), sizeof(nint)));
        }
    }

    private static SecurityIdentifier AccountOf(SafeAccessTokenHandle token)
    {
        var user = TokenNative.Information(token, TokenNative.TokenUser);

        if (user == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        try
        {
            return new SecurityIdentifier(Marshal.ReadIntPtr(user));
        }
        finally
        {
            Marshal.FreeHGlobal(user);
        }
    }

    private static byte[] AccessListOf(params ReadOnlySpan<SecurityIdentifier> accounts)
    {
        var list = new RawAcl(GenericAcl.AclRevision, accounts.Length);

        foreach (var account in accounts)
        {
            list.InsertAce(list.Count, new CommonAce(
                AceFlags.None,
                AceQualifier.AccessAllowed,
                GenericAll,
                account,
                isCallback: false,
                opaque: null));
        }

        var bytes = new byte[list.BinaryLength];
        list.GetBinaryForm(bytes, 0);
        return bytes;
    }

    private static byte[] Bytes(SecurityIdentifier account)
    {
        var bytes = new byte[account.BinaryLength];
        account.GetBinaryForm(bytes, 0);
        return bytes;
    }

    private static void ThrowIfFailed(bool succeeded)
    {
        if (!succeeded)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    /// <summary><c>SE_GROUP_INTEGRITY</c>.</summary>
    private const uint GroupIntegrity = 0x20;

    /// <summary><c>GENERIC_ALL</c>.</summary>
    private const int GenericAll = 0x1000_0000;

    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes
    {
        public nint Sid;
        public uint Attributes;
    }
}
