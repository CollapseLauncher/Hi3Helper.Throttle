#if !ZEROLIB
using System;
using System.Reflection;
#endif

namespace Hi3Helper.Throttle;

internal static partial class Exports
{
    private static readonly int[] Version =
#if !ZEROLIB
        GetVersionUtil.GetVersion();
#else
        [2, 0, 0, 0];
#endif
}

#if !ZEROLIB
file static class GetVersionUtil
{
    internal static int[] GetVersion()
    {
        Version? version = Assembly.GetExecutingAssembly().GetName().Version;
        return version == null
            ? [0, 0, 0, 0]
            : [
                version.Major,
                version.Minor,
                version.Build < 0 ? 0 : version.Build,
                version.Revision < 0 ? 0 : version.Revision
            ];
    }
}
#endif