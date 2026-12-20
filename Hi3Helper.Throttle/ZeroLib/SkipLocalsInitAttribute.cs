#if ZEROLIB
using System;

namespace System.Runtime.CompilerServices;

// The compiler recognizes this attribute by name. SDK builds use the real type.
internal sealed class SkipLocalsInitAttribute : Attribute
{
}
#endif
