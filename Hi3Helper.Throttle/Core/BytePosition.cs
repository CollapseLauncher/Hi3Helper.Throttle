namespace Hi3Helper.Throttle;

// An unsigned 128-bit position measured in thousandths of a byte. ZeroLib
// supplies neither decimal nor UInt128, so only primitive integers are used.
internal readonly struct BytePosition
{
    internal readonly ulong Low;
    internal readonly ulong High;

    internal static BytePosition MaxValue => new(0xFFFFFFFFFFFFFFFFUL, 0xFFFFFFFFFFFFFFFFUL);

    internal bool IsZero => (Low | High) == 0;

    internal BytePosition(ulong low, ulong high)
    {
        Low  = low;
        High = high;
    }

    internal static BytePosition FromBytes(long bytes)
        => Multiply((ulong)bytes, 1000);

    internal static BytePosition Multiply(ulong left, ulong right)
    {
        ulong leftLow   = (uint)left;
        ulong leftHigh  = left >> 32;
        ulong rightLow  = (uint)right;
        ulong rightHigh = right >> 32;

        ulong bottom = leftLow * rightLow;
        ulong middle = leftHigh * rightLow + (bottom >> 32);
        ulong carry  = middle >> 32;

        middle = (uint)middle + leftLow * rightHigh;

        ulong low  = (middle << 32) | (uint)bottom;
        ulong high = leftHigh * rightHigh + carry + (middle >> 32);

        return new BytePosition(low, high);
    }

    internal static bool TryAdd(BytePosition left, BytePosition right, out BytePosition result)
    {
        ulong low   = unchecked(left.Low + right.Low);
        ulong high  = unchecked(left.High + right.High);
        ulong carry = low < left.Low ? 1UL : 0UL;

        bool  overflow = high < left.High;
        ulong total    = unchecked(high + carry);

        result = new BytePosition(low, total);
        return !overflow && total >= high;
    }

    internal bool Equals(BytePosition other)
        => Low == other.Low && High == other.High;

    public static BytePosition operator -(BytePosition left, BytePosition right)
    {
        ulong borrow = left.Low < right.Low ? 1UL : 0UL;

        return new BytePosition(
            unchecked(left.Low - right.Low),
            unchecked(left.High - right.High - borrow));
    }

    public static bool operator <(BytePosition left, BytePosition right)
        => left.High < right.High || left.High == right.High && left.Low < right.Low;

    public static bool operator >(BytePosition left, BytePosition right)
        => right < left;

    public static bool operator <=(BytePosition left, BytePosition right)
        => !(left > right);

    public static bool operator >=(BytePosition left, BytePosition right)
        => !(left < right);
}
