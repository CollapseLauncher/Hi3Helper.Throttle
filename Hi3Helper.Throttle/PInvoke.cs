#if !ZEROLIB
using System.Runtime.InteropServices;
// ReSharper disable InconsistentNaming
#pragma warning disable SYSLIB1054

namespace Hi3Helper.Throttle;

internal static class PInvoke
{
    [DllImport("kernel32.dll", EntryPoint = "CloseHandle", SetLastError = true)]
    internal static extern int CloseHandle(nint hObject);

    [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", SetLastError = true)]
    internal static extern nint CreateWaitableTimerEx(
        nint lpTimerAttributes,
        nint lpTimerName,
        uint dwFlags,
        uint dwDesiredAccess);

    [DllImport("kernel32.dll", EntryPoint = "SetWaitableTimer", SetLastError = true)]
    internal static extern int SetWaitableTimer(
        nint     hTimer,
        ref long pDueTime,
        int      lPeriod,
        nint     pfnCompletionRoutine,
        nint     lpArgToCompletionRoutine,
        bool     fResume);

    [DllImport("kernel32.dll", EntryPoint = "CancelWaitableTimer", SetLastError = true)]
    internal static extern int CancelWaitableTimer(nint hTimer);

    [DllImport("kernel32.dll", EntryPoint = "CreateEventW", SetLastError = true)]
    internal static extern nint CreateEvent(
        nint lpEventAttributes,
        int  bManualReset,
        int  bInitialState,
        nint lpName);

    [DllImport("kernel32.dll", EntryPoint = "SetEvent", SetLastError = true)]
    internal static extern int SetEvent(nint hEvent);

    [DllImport("kernel32.dll", EntryPoint = "CreateThreadpoolWait", SetLastError = true)]
    internal static unsafe extern nint CreateThreadpoolWait(
        delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void> callback,
        nint                                                       context,
        nint                                                       callbackEnviron);

    [DllImport("kernel32.dll", EntryPoint = "SetThreadpoolWait")]
    internal static extern void SetThreadpoolWait(
        nint pWait,
        nint h,
        nint pftTimeout);

    [DllImport("kernel32.dll", EntryPoint = "CloseThreadpoolWait")]
    internal static extern void CloseThreadpoolWait(nint pWait);

    [DllImport("kernel32.dll", EntryPoint = "WaitForThreadpoolWaitCallbacks")]
    internal static extern void WaitForThreadpoolWaitCallbacks(
        nint pWait,
        int  cancelPendingCallbacks);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern int DuplicateHandle(
        nint     sourceProcess,
        nint     sourceHandle,
        nint     targetProcess,
        out nint targetHandle,
        uint     desiredAccess,
        int      inheritHandle,
        uint     options);

    [DllImport("kernel32.dll")]
    internal static extern nint GetCurrentProcess();

    internal const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x2;
    internal const uint TIMER_ALL_ACCESS                      = 0x1F0003;
}
#endif
