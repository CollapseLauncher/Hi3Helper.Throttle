using System.Runtime.InteropServices;

namespace Hi3Helper.Throttle;

/// <summary>
/// A token bucket with shared rate settings and independent accounting per context.
/// Native clients obtain an opaque pointer through AllocContext and release it
/// through FreeContext. Its size is determined inside the library.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
public partial struct ThrottleServiceContext
{
    internal BytePosition ReservedThrough;
}
