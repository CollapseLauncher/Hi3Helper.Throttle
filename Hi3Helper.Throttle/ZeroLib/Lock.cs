#if ZEROLIB
using Hi3Helper.Throttle;

namespace System.Threading;

// Only the scoped API is implemented. Unlike the .NET Lock class, this native
// value type is non-reentrant and must reside in stable native/static storage.
internal unsafe struct Lock
{
    private nint _value;

    public Scope EnterScope()
    {
        fixed (nint* address = &_value)
        {
            return new Scope(address);
        }
    }

    public readonly ref struct Scope
    {
        private readonly nint* _address;

        internal Scope(nint* address)
        {
            _address = address;
            NativeMethods.AcquireSRWLockExclusive(_address);
        }

        public void Dispose()
            => NativeMethods.ReleaseSRWLockExclusive(_address);
    }
}
#endif
