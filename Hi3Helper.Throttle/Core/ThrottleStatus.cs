namespace Hi3Helper.Throttle;

internal static class ThrottleStatus
{
    internal const int Success            = 0;
    internal const int Pending            = unchecked((int)0x8000000A);
    internal const int Cancelled          = unchecked((int)0x800704C7);
    internal const int InvalidPointer     = unchecked((int)0x80004003);
    internal const int InvalidArgument    = unchecked((int)0x80131502);
    internal const int OutOfMemory        = unchecked((int)0x8007000E);
    internal const int Busy               = unchecked((int)0x800700AA);
    internal const int ShuttingDown       = unchecked((int)0x8007045B);
    internal const int ArithmeticOverflow = unchecked((int)0x80070216);
    internal const int NotImplemented     = unchecked((int)0x80004001);
    internal const int Failed             = unchecked((int)0x80004005);
}
