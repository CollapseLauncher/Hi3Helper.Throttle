#if ZEROLIB
using Hi3Helper.Throttle;

namespace System.Runtime.InteropServices;

// The allocation subset needed by the library. ZeroLib has no NativeMemory
// implementation; the process heap gives these allocations explicit ownership.
internal static unsafe class NativeMemory
{
    public static void* Alloc(nuint size)
        => NativeMethods.HeapAlloc(NativeMethods.GetProcessHeap(), 8, size);

    public static void Free(void* memory)
    {
        if (memory != null)
        {
            _ = NativeMethods.HeapFree(NativeMethods.GetProcessHeap(), 0, memory);
        }
    }
}
#endif
