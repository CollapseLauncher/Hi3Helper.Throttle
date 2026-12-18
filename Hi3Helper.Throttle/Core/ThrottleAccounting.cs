namespace Hi3Helper.Throttle;

// Callers supply a monotonic millisecond clock and serialize access to state
// and contexts. No locks, allocation, exceptions, or runtime helpers are needed.
internal static class ThrottleAccounting
{
    private const long MaximumBytes = 0x7FFFFFFFFFFFFFFFL;

    internal static int SetSettings(
        ref ThrottleSchedulerState state,
        long                       rate,
        long                       capacity,
        long                       timestamp)
    {
        if (rate < 0 || capacity < 0)
        {
            return ThrottleStatus.InvalidArgument;
        }

        RefreshCredit(ref state, timestamp);

        state.Rate     = rate;
        state.Capacity = capacity;

        if (rate == 0 && state.Credit < state.LatestReservation)
        {
            state.Credit = state.LatestReservation;
        }

        return ThrottleStatus.Success;
    }

    internal static int Initialize(
        ref ThrottleSchedulerState state,
        ref ThrottleServiceContext context,
        long                       timestamp)
    {
        RefreshCredit(ref state, timestamp);
        BytePosition position = state.Credit - BytePosition.FromBytes(state.Capacity);

        if (position > ThrottleServiceContext.MaximumReservation)
        {
            return ThrottleStatus.ArithmeticOverflow;
        }

        context.ReservedThrough = position;
        return ThrottleStatus.Success;
    }

    internal static int Reserve(
        ref ThrottleSchedulerState state,
        ref ThrottleServiceContext context,
        long                       bytes,
        long                       timestamp,
        out BytePosition           target)
    {
        target = default;
        RefreshCredit(ref state, timestamp);

        if (bytes <= 0 || state.Rate == 0)
        {
            return ThrottleStatus.Success;
        }

        BytePosition oldestCredit = state.Credit - BytePosition.FromBytes(state.Capacity);
        // A legacy caller can initialize both fields itself, including a nonzero
        // token balance. Treat unmarked storage as a fresh bucket, not a position.
        BytePosition position = context.HasReservation ? context.ReservedThrough : oldestCredit;

        if (position < oldestCredit)
        {
            position = oldestCredit;
        }

        if (!BytePosition.TryAdd(position, BytePosition.FromBytes(bytes), out target) ||
            target > ThrottleServiceContext.MaximumReservation)
        {
            return ThrottleStatus.ArithmeticOverflow;
        }

        context.ReservedThrough = target;

        if (target > state.LatestReservation)
        {
            state.LatestReservation = target;
        }

        return ThrottleStatus.Success;
    }

    internal static int GetDelayMilliseconds(
        ref ThrottleSchedulerState state,
        BytePosition               target,
        long                       timestamp)
    {
        RefreshCredit(ref state, timestamp);

        if (state.Rate == 0 || target <= state.Credit)
        {
            return 0;
        }

        BytePosition deficit = target - state.Credit;

        if (deficit >= BytePosition.FromBytes(state.Rate))
        {
            return 1000;
        }

        // The answer is bounded to 1..1000 milliseconds. This small search
        // avoids a runtime helper for 128-bit division in ZeroLib.
        int low  = 1;
        int high = 1000;

        while (low < high)
        {
            int middle = low + ((high - low) >> 1);

            if (BytePosition.Multiply((ulong)state.Rate, (ulong)middle) < deficit)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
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

        if (!BytePosition.TryAdd(state.LatestReservation, BytePosition.FromBytes(MaximumBytes), out BytePosition limit))
        {
            limit = BytePosition.MaxValue;
        }

        BytePosition generated = BytePosition.Multiply((ulong)elapsedMs, (ulong)state.Rate);
        BytePosition missing   = limit - state.Credit;

        if (generated >= missing)
        {
            state.Credit = limit;
        }
        else
        {
            BytePosition.TryAdd(state.Credit, generated, out state.Credit);
        }
    }
}

internal struct ThrottleSchedulerState
{
    internal long LastTimestamp;
    internal long Rate;
    internal long Capacity;

    internal BytePosition Credit;
    internal BytePosition LatestReservation;

    internal ThrottleSchedulerState(long timestamp)
    {
        LastTimestamp     = timestamp;
        Rate              = 0;
        Capacity          = 0;
        Credit            = BytePosition.FromBytes(0x7FFFFFFFFFFFFFFFL);
        LatestReservation = Credit;
    }
}
