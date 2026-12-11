using Hi3Helper.Throttle.Delays;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Hi3Helper.Throttle;

// A monotonically increasing byte clock lets reservations survive rate changes
// without retaining a reference or pointer to the caller's context.
internal static class ThrottleScheduler
{
    private static readonly Lock Gate = new();

    private static ThrottleSchedulerState     _state           = new(GetTimestampMilliseconds());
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
            int status = SetSettings(ref _state, rate, capacity, GetTimestampMilliseconds());
            if (status < 0)
            {
                return status;
            }

            previous         = _settingsChanged;
            _settingsChanged = CreateSignal();
        }

        previous.TrySetResult(true);
        return 0;
    }

    internal static int SetSettings(
        ref ThrottleSchedulerState state,
        long                       rate,
        long                       capacity,
        long                       timestamp)
    {
        if (rate < 0 || capacity < 0)
        {
            return unchecked((int)0x80131502);
        }

        // Account for time under the previous rate first.
        RefreshCredit(ref state, timestamp);

        state.Rate     = rate;
        state.Capacity = capacity;

        if (rate == 0 && state.Credit < state.LatestReservation)
        {
            state.Credit = state.LatestReservation;
        }

        return 0;
    }

    internal static void Initialize(ref ThrottleServiceContext context)
    {
        using (Gate.EnterScope())
        {
            RefreshCredit(ref _state, GetTimestampMilliseconds());
            context.ReservedThrough = _state.Credit - _state.Capacity;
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

        decimal target = Reserve(ref context, bytes);
        return target == 0 ? default : WaitAsync(target, token);
    }

    internal static decimal Reserve(ref ThrottleServiceContext context, long bytes)
    {
        using (Gate.EnterScope())
        {
            return Reserve(ref _state, ref context, bytes, GetTimestampMilliseconds());
        }
    }

    internal static decimal Reserve(
        ref ThrottleSchedulerState state,
        ref ThrottleServiceContext context,
        long                       bytes,
        long                       timestamp)
    {
        RefreshCredit(ref state, timestamp);

        if (state.Rate == 0)
        {
            return 0;
        }

        decimal oldestCredit = state.Credit - state.Capacity;
        decimal position     = context.ReservedThrough;

        if (position == 0 || position < oldestCredit)
        {
            position = oldestCredit;
        }

        decimal target = position + bytes;
        context.ReservedThrough = target;

        if (target > state.LatestReservation)
        {
            state.LatestReservation = target;
        }

        return target;
    }

    internal static int GetDelayMilliseconds(
        ref ThrottleSchedulerState state,
        decimal                    target,
        long                       timestamp)
    {
        RefreshCredit(ref state, timestamp);

        if (state.Rate == 0 || target <= state.Credit)
        {
            return 0;
        }

        decimal deficit = target - state.Credit;

        // Bounded waits avoid overflow with long.MaxValue inputs. Settings changes
        // wake waiters immediately, rather than waiting for this timeout.
        return deficit >= state.Rate ? 1000 : Math.Max(1, (int)decimal.Ceiling(deficit * 1000m / state.Rate));
    }

    private static async ValueTask WaitAsync(decimal target, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();

            int  delayMs;
            Task changed;

            using (Gate.EnterScope())
            {
                delayMs = GetDelayMilliseconds(ref _state, target, GetTimestampMilliseconds());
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

    private static void RefreshCredit(ref ThrottleSchedulerState state, long timestamp)
    {
        long elapsedMs = timestamp - state.LastTimestamp;
        if (elapsedMs <= 0)
        {
            return;
        }

        state.LastTimestamp = timestamp;

        if (state.Rate == 0)
        {
            return;
        }

        // Preserve fractional bytes. Idle time beyond the largest possible burst
        // is irrelevant, so it need not advance the byte clock further.
        decimal limit   = state.LatestReservation + long.MaxValue;
        decimal seconds = elapsedMs / 1000m;
        decimal missing = limit - state.Credit;

        state.Credit = seconds >= missing / state.Rate
            ? limit
            : state.Credit + seconds * state.Rate;
    }

    private static TaskCompletionSource<bool> CreateSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static long GetTimestampMilliseconds()
        => Environment.TickCount64;
}

// Value state also lets accounting checks supply timestamps without allocating
// a scheduler instance or changing the production scheduler's clock.
internal struct ThrottleSchedulerState
{
    internal long LastTimestamp;
    internal long Rate;
    internal long Capacity;

    internal decimal Credit;
    internal decimal LatestReservation;

    internal ThrottleSchedulerState(long timestamp)
    {
        LastTimestamp     = timestamp;
        Rate              = 0;
        Capacity          = 0;
        Credit            = long.MaxValue;
        LatestReservation = long.MaxValue;
    }
}
