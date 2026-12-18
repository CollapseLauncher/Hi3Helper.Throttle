#if ZEROLIB
using System.Runtime.InteropServices;

namespace Hi3Helper.Throttle;

// Only blittable arguments and the interop attribute members supplied by ZeroLib
// are used. Build with direct kernel32 imports to preserve native last-error state.
internal static unsafe class NativeMethods
{
    internal const uint Infinite   = 0xFFFFFFFF;
    internal const uint WaitFailed = 0xFFFFFFFF;

    [DllImport("kernel32.dll")]
    internal static extern nint GetProcessHeap();

    [DllImport("kernel32.dll")]
    internal static extern void* HeapAlloc(nint heap, uint flags, nuint size);

    [DllImport("kernel32.dll")]
    internal static extern int HeapFree(nint heap, uint flags, void* memory);

    [DllImport("kernel32.dll")]
    internal static extern void AcquireSRWLockExclusive(nint* gate);

    [DllImport("kernel32.dll")]
    internal static extern void ReleaseSRWLockExclusive(nint* gate);

    [DllImport("kernel32.dll")]
    internal static extern long GetTickCount64();

    [DllImport("kernel32.dll")]
    internal static extern uint GetLastError();

    [DllImport("kernel32.dll", EntryPoint = "CreateEventW")]
    internal static extern nint CreateEvent(nint attributes, int manualReset, int initialState, nint name);

    [DllImport("kernel32.dll")]
    internal static extern int SetEvent(nint handle);

    [DllImport("kernel32.dll")]
    internal static extern int CloseHandle(nint handle);

    [DllImport("kernel32.dll")]
    internal static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll")]
    internal static extern int DuplicateHandle(
        nint  sourceProcess,
        nint  source,
        nint  targetProcess,
        nint* target,
        uint  access,
        int   inherit,
        uint  options);

    [DllImport("kernel32.dll")]
    internal static extern nint CreateThreadpoolWait(
        delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void> callback,
        nint                                            context,
        nint                                            environment);

    [DllImport("kernel32.dll")]
    internal static extern void SetThreadpoolWait(nint wait, nint handle, nint timeout);

    [DllImport("kernel32.dll")]
    internal static extern void WaitForThreadpoolWaitCallbacks(nint wait, int cancelPending);

    [DllImport("kernel32.dll")]
    internal static extern void CloseThreadpoolWait(nint wait);

    [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW")]
    internal static extern nint CreateWaitableTimerEx(nint attributes, nint name, uint flags, uint access);

    [DllImport("kernel32.dll")]
    internal static extern int SetWaitableTimer(
        nint  timer,
        long* dueTime,
        int   period,
        nint  callback,
        nint  argument,
        int   resume);

    [DllImport("kernel32.dll")]
    internal static extern int CancelWaitableTimer(nint timer);

    [DllImport("kernel32.dll")]
    internal static extern nint CreateThread(
        nint                           attributes,
        nuint                          stackSize,
        delegate* unmanaged[Stdcall]<nint, uint> start,
        nint                           argument,
        uint                           flags,
        uint*                          threadId);

    [DllImport("kernel32.dll")]
    internal static extern uint WaitForSingleObject(nint handle, uint timeout);

    [DllImport("kernel32.dll")]
    internal static extern uint WaitForMultipleObjects(uint count, nint* handles, int waitAll, uint timeout);

    internal static int LastError()
    {
        uint error = GetLastError();
        return error == 0 ? ThrottleStatus.Failed : unchecked((int)(0x80070000U | (error & 0xFFFFU)));
    }
}
#endif
