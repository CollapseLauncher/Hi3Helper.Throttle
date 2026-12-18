#if !ZEROLIB
using Hi3Helper.Throttle.Delays;
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Hi3Helper.Throttle;

internal static class ThrottleScheduler
{
    private static readonly Lock Gate = new();

    private static ThrottleSchedulerState     _state           = new(Environment.TickCount64);
    private static TaskCompletionSource<bool> _settingsChanged = CreateSignal();

    internal static (long Rate, long Capacity) GetSettings()
    {
        using (Gate.EnterScope())
        {
            return (_state.Rate, _state.Capacity);
        }
    }

    internal static int SetSettings(long rate, long capacity)
    {
        TaskCompletionSource<bool> previous;

        using (Gate.EnterScope())
        {
            int status = SetSettings(ref _state, rate, capacity, Environment.TickCount64);
            if (status < 0)
            {
                return status;
            }

            previous         = _settingsChanged;
            _settingsChanged = CreateSignal();
        }

        previous.TrySetResult(true);
        return ThrottleStatus.Success;
    }

    internal static int SetSettings(
        ref ThrottleSchedulerState state,
        long                       rate,
        long                       capacity,
        long                       timestamp)
        => ThrottleAccounting.SetSettings(ref state, rate, capacity, timestamp);

    internal static void Initialize(ref ThrottleServiceContext context)
    {
        using (Gate.EnterScope())
        {
            int status = ThrottleAccounting.Initialize(ref _state, ref context, Environment.TickCount64);
            Marshal.ThrowExceptionForHR(status);
        }
    }

    internal static ValueTask AddBytesOrWaitAsync(
        ref ThrottleServiceContext context,
        long                       bytes,
        CancellationToken          token)
    {
        if (bytes <= 0)
        {
            return default;
        }

        token.ThrowIfCancellationRequested();

        BytePosition target = Reserve(ref context, bytes);
        return target.IsZero ? default : WaitAsync(target, token);
    }

    internal static BytePosition Reserve(ref ThrottleServiceContext context, long bytes)
    {
        using (Gate.EnterScope())
        {
            return Reserve(ref _state, ref context, bytes, Environment.TickCount64);
        }
    }

    internal static BytePosition Reserve(
        ref ThrottleSchedulerState state,
        ref ThrottleServiceContext context,
        long                       bytes,
        long                       timestamp)
    {
        int status = ThrottleAccounting.Reserve(ref state, ref context, bytes, timestamp, out BytePosition target);
        Marshal.ThrowExceptionForHR(status);

        return target;
    }

    internal static int GetDelayMilliseconds(
        ref ThrottleSchedulerState state,
        BytePosition               target,
        long                       timestamp)
        => ThrottleAccounting.GetDelayMilliseconds(ref state, target, timestamp);

    private static async ValueTask WaitAsync(BytePosition target, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();

            int  delayMs;
            Task changed;

            using (Gate.EnterScope())
            {
                delayMs = GetDelayMilliseconds(ref _state, target, Environment.TickCount64);
                if (delayMs == 0)
                {
                    return;
                }

                changed = _settingsChanged.Task;
            }

            using CancellationTokenSource interrupted = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task                          waiting     = NativeDelay.WaitAsync(delayMs, interrupted.Token).AsTask();

            if (await Task.WhenAny(waiting, changed).ConfigureAwait(false) == changed)
            {
                await interrupted.CancelAsync();
            }

            try
            {
                await waiting.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && changed.IsCompleted)
            {
                // Recalculate the reservation against the new settings.
            }
        }
    }

    private static TaskCompletionSource<bool> CreateSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
#endif
