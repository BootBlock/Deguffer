using Deguffer.Core.Diagnostics;
using RuntimeArchitecture = System.Runtime.InteropServices.Architecture;

namespace Deguffer.Testing;

/// <summary>A build that was never made, for what names the build in a report: every part of it is stated here.</summary>
public static class InventedBuild
{
    public static readonly BuildIdentity Identity = new(
        "1.2.3-beta+0123456789abcdef0123456789abcdef01234567",
        new DateOnly(2026, 11, 24),
        RuntimeArchitecture.X64,
        RuntimeArchitecture.X64,
        new Version(10, 0, 26100, 0),
        IsElevated: false);
}
