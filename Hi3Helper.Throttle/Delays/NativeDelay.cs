#if !ZEROLIB
using System.Threading;
using System.Threading.Tasks;

namespace Hi3Helper.Throttle.Delays;

internal static class NativeDelay
{
    public static ValueTask WaitAsync(int delayMs, CancellationToken token)
        => Win32NativeDelay.WaitAsync(delayMs, token);
}
#endif
