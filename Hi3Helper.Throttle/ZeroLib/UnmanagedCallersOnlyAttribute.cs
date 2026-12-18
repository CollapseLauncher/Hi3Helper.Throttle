#if ZEROLIB
using System;

namespace System.Runtime.InteropServices;

// The bundled ZeroLib attribute has no CallConvs field. The compiler recognizes
// this compatible definition, allowing Cdecl exports and Stdcall Win32 callbacks
// to retain their distinct calling conventions on x86.
public sealed class UnmanagedCallersOnlyAttribute : Attribute
{
    public string? EntryPoint;
    public Type[]? CallConvs;
}
#endif
