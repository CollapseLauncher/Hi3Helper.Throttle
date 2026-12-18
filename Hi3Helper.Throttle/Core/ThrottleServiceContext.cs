using System.Runtime.InteropServices;

namespace Hi3Helper.Throttle;

/// <summary>
/// A token bucket with shared rate settings and independent accounting per context.
/// Native clients can use AllocContext/FreeContext or initialize the legacy
/// 16-byte token/timestamp layout. Legacy storage is converted on its first charge.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
public partial struct ThrottleServiceContext
{
    // TickCount64 is nonnegative. Reserve its sign bit to distinguish our private
    // reservation from legacy { AvailableTokens, LastTimestamp } initialization.
    private const ulong ReservationMarker = 0x8000000000000000UL;

    private BytePosition _reservation;

    internal static BytePosition MaximumReservation => new(0xFFFFFFFFFFFFFFFFUL, ReservationMarker - 1);

    internal bool HasReservation => (_reservation.High & ReservationMarker) != 0;

    internal BytePosition ReservedThrough
    {
        get => new(_reservation.Low, _reservation.High & ~ReservationMarker);
        set => _reservation = new BytePosition(value.Low, value.High | ReservationMarker);
    }
}
