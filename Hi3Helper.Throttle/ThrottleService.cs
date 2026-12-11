using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Hi3Helper.Throttle;

/// <summary>
/// A token bucket with shared rate settings and independent accounting per context.
/// Native clients obtain an opaque context pointer through AllocContext and
/// release it through FreeContext.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct ThrottleServiceContext
{
    // Position in a byte clock, including fractional bytes. The async wait retains
    // this reservation value, never a reference or pointer to the caller's context.
    internal decimal ReservedThrough;

    /// <summary>
    /// Creates a new instance of throttling service.
    /// </summary>
    public ThrottleServiceContext()
    {
        ReservedThrough = 0;
        ThrottleScheduler.Initialize(ref this);
    }

    /// <summary>
    /// Set the byte rate and burst allowance. A zero rate disables throttling.
    /// </summary>
    /// <remarks>
    /// A zero burst permits no initial burst. Negative settings are rejected.
    /// </remarks>
    public static int SetSharedThrottleBytes(long bytesPerSecond, long? burstBytes = null)
        => ThrottleScheduler.SetSettings(bytesPerSecond, burstBytes ?? bytesPerSecond);

    /// <summary>
    /// Charge processed bytes and asynchronously wait for their reserved budget.
    /// </summary>
    /// <remarks>
    /// The context is accessed only during this call, before returning the ValueTask.
    /// Cancellation stops waiting; it does not refund bytes already reported as processed.
    /// Do not copy a context while another thread is modifying it.
    /// </remarks>
    public static ValueTask AddBytesOrWaitAsync(
        ref ThrottleServiceContext service,
        long                       readBytes,
        CancellationToken          token = default)
        => ThrottleScheduler.AddBytesOrWaitAsync(ref service, readBytes, token);
}
