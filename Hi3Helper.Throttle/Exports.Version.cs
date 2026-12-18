#if !ZEROLIB
using System.Reflection;
#endif

namespace Hi3Helper.Throttle;

internal static partial class Exports
{
    private static readonly string Version =
#if !ZEROLIB
        Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "";
#else
        "2.0.0";
#endif
}