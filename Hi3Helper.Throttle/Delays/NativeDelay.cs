using System.Threading;
using System.Threading.Tasks;

namespace Hi3Helper.Throttle.Delays;

internal static class NativeDelay
{
    public static ValueTask WaitAsync(int delayMs, CancellationToken token)
#if WIN32
        => Win32NativeDelay.WaitAsync(delayMs, token);
#else
        => new(Task.Delay(delayMs, token));
#endif
}
