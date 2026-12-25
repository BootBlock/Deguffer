using System.Runtime.InteropServices;

namespace Deguffer.App.Tests;

/// <summary>
/// The app's manifest as the activation context of a thread of the test host.
///
/// <para>The Windows App SDK's classes are found through the app's manifest, which names the library
/// each is in. The test host has none of its own, so the app's, embedded in Deguffer.App.exe beside the
/// tests, is made the activation context of every thread that hands a dispatcher queue work, before its
/// first piece.</para>
///
/// <para>Of every such thread, not only the one that started the compositor: a test that handed it work
/// from another thread, as a test class run beside the first does, or an async test resumed on one,
/// left the map's device unable to make its <c>CompositionCapabilities</c> ("ClassFactory cannot
/// supply requested class") for every test after it.</para>
/// </summary>
internal static class AppActivation
{
    /// <summary>Whether this thread has the app's manifest as its activation context.</summary>
    [ThreadStatic]
    private static bool _activated;

    /// <summary>Make the app's manifest this thread's activation context, unless it is already.</summary>
    public static void Activate()
    {
        if (_activated)
        {
            return;
        }

        if (!ActivateActCtx(AppManifest.Value, out _))
        {
            throw new InvalidOperationException(
                $"The app's manifest could not be made the activation context: error {Marshal.GetLastPInvokeError()}.");
        }

        _activated = true;
    }

    /// <summary>The activation context of the app's manifest, made once and activated on each thread that needs it.</summary>
    private static readonly Lazy<nint> AppManifest = new(() =>
    {
        var context = new ActivationContext
        {
            Size = Marshal.SizeOf<ActivationContext>(),
            Flags = ResourceNameValid | AssemblyDirectoryValid,
            Source = Path.Combine(AppContext.BaseDirectory, "Deguffer.App.exe"),
            AssemblyDirectory = AppContext.BaseDirectory,
            ResourceName = ManifestResource,
        };

        var handle = CreateActCtxW(ref context);

        return handle != InvalidHandle
            ? handle
            : throw new InvalidOperationException(
                $"The app's manifest could not be read as an activation context: error {Marshal.GetLastPInvokeError()}.");
    });

    private const uint AssemblyDirectoryValid = 0x004;

    private const uint ResourceNameValid = 0x008;

    /// <summary>The resource an executable's own manifest is embedded as.</summary>
    private const nint ManifestResource = 1;

    private static readonly nint InvalidHandle = -1;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateActCtxW(ref ActivationContext context);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ActivateActCtx(nint context, out nint cookie);

    /// <summary>ACTCTXW.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ActivationContext
    {
        public int Size;
        public uint Flags;
        public string Source;
        public ushort ProcessorArchitecture;
        public ushort LanguageId;
        public string? AssemblyDirectory;
        public nint ResourceName;
        public string? ApplicationName;
        public nint Module;
    }
}
