#if !ZEROLIB
using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Hi3Helper.Throttle.Delays;

internal sealed class Win32NativeDelay
{
    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private nint     _timer;
    private nint     _tpWait;
    private GCHandle _selfHandle;

    private static unsafe delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void> WaitCallback => &Callback;

    private Win32NativeDelay() { }

    public static ValueTask WaitAsync(int delayMs, CancellationToken token)
    {
        if (delayMs < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(delayMs));
        }

        if (token.IsCancellationRequested)
        {
            return new ValueTask(Task.FromCanceled(token));
        }

        if (delayMs == 0)
        {
            return default;
        }

        Win32NativeDelay delay = new();
        return new ValueTask(delay.WaitAndCleanupAsync(delayMs, token));
    }

    private async Task WaitAndCleanupAsync(int delayMs, CancellationToken token)
    {
        CancellationTokenRegistration registration = default;

        try
        {
            token.ThrowIfCancellationRequested();

            StartTimer(delayMs);
            registration = token.Register(() => _completion.TrySetCanceled(token));

            await _completion.Task.ConfigureAwait(false);
        }
        finally
        {
            // Only the awaiting continuation releases resources. Callbacks select
            // a terminal result, so cancellation and the timer cannot double-free.
            await registration.DisposeAsync();
            ReleaseResources();
        }
    }

    internal static long GetDueTime(int delayMs)
        => -(delayMs * 10_000L);

    private unsafe void StartTimer(int delayMs)
    {
        _selfHandle = GCHandle.Alloc(this);
        _timer = PInvoke.CreateWaitableTimerEx(
            0,
            0,
            PInvoke.CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
            PInvoke.TIMER_ALL_ACCESS);

        if (_timer == 0 && Marshal.GetLastWin32Error() == 87)
        {
            _timer = PInvoke.CreateWaitableTimerEx(0, 0, 0, PInvoke.TIMER_ALL_ACCESS);
        }

        if (_timer == 0)
        {
            throw new Win32Exception();
        }

        long dueTime = GetDueTime(delayMs);

        if (PInvoke.SetWaitableTimer(
                _timer,
                ref dueTime,
                0,
                0,
                0,
                false) == 0)
        {
            throw new Win32Exception();
        }

        _tpWait = PInvoke.CreateThreadpoolWait(
            WaitCallback,
            GCHandle.ToIntPtr(_selfHandle),
            0);

        if (_tpWait == 0)
        {
            throw new Win32Exception();
        }

        PInvoke.SetThreadpoolWait(_tpWait, _timer, 0);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Callback(
        nint instance,
        nint context,
        nint wait,
        uint waitResult)
    {
        GCHandle         handle = GCHandle.FromIntPtr(context);
        Win32NativeDelay self   = (Win32NativeDelay)handle.Target!;

        self._completion.TrySetResult(true);
    }

    private void ReleaseResources()
    {
        if (_tpWait != 0)
        {
            PInvoke.SetThreadpoolWait(_tpWait, 0, 0);
            PInvoke.WaitForThreadpoolWaitCallbacks(_tpWait, 1);
            PInvoke.CloseThreadpoolWait(_tpWait);
            _tpWait = 0;
        }

        if (_timer != 0)
        {
            _ = PInvoke.CancelWaitableTimer(_timer);
            _ = PInvoke.CloseHandle(_timer);
            _timer = 0;
        }

        if (_selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }
    }
}
#endif
