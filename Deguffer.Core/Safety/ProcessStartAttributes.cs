using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Deguffer.Core.Safety;

/// <summary>
/// What <c>CreateProcess</c> is told about a new process beyond its command line: the handles it
/// inherits, the jobs it is placed in, or the process it is started as a child of.
///
/// <para>Windows keeps pointers to the values rather than copies, so this holds them until the process
/// is made. The caller keeps each handle it names open for as long.</para>
/// </summary>
internal sealed class ProcessStartAttributes : IDisposable
{
    private readonly List<nint> _values = [];
    private readonly bool _initialised;

    /// <param name="count">How many attributes will be added.</param>
    /// <exception cref="Win32Exception">Windows would not make the list.</exception>
    public ProcessStartAttributes(int count)
    {
        nuint size = 0;

        // The first call only reports the size, and fails saying so.
        ToolProcessNative.InitializeProcThreadAttributeList(0, count, 0, ref size);
        List = Marshal.AllocHGlobal((nint)size);
        _initialised = ToolProcessNative.InitializeProcThreadAttributeList(List, count, 0, ref size);

        if (!_initialised)
        {
            var error = Marshal.GetLastPInvokeError();
            Dispose();
            throw new Win32Exception(error);
        }
    }

    /// <summary>The list, as <c>STARTUPINFOEX</c> names it.</summary>
    public nint List { get; }

    /// <param name="attribute">One of the <c>PROC_THREAD_ATTRIBUTE</c> values.</param>
    /// <param name="handles">The handles that are its value.</param>
    /// <exception cref="Win32Exception">Windows would not take it.</exception>
    public void Add(nint attribute, params ReadOnlySpan<nint> handles)
    {
        var value = Marshal.AllocHGlobal(handles.Length * nint.Size);
        _values.Add(value);

        for (var i = 0; i < handles.Length; i++)
        {
            Marshal.WriteIntPtr(value, i * nint.Size, handles[i]);
        }

        if (!ToolProcessNative.UpdateProcThreadAttribute(List, 0, attribute, value, (nuint)(handles.Length * nint.Size), 0, 0))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    public void Dispose()
    {
        if (_initialised)
        {
            ToolProcessNative.DeleteProcThreadAttributeList(List);
        }

        Marshal.FreeHGlobal(List);

        foreach (var value in _values)
        {
            Marshal.FreeHGlobal(value);
        }
    }
}
