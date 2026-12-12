#if !ZEROLIB
using System.Threading;
using System.Threading.Tasks;

namespace Hi3Helper.Throttle;

public partial struct ThrottleServiceContext
{
    /// <summary>
    /// Creates a new instance of throttling service.
    /// </summary>
    public ThrottleServiceContext()
    {
        ReservedThrough = default;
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
#endif
