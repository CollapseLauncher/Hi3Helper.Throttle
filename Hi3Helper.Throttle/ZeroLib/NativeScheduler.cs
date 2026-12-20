#if ZEROLIB
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Hi3Helper.Throttle;

internal static unsafe class NativeScheduler
{
    private static Lock Gate;

    private static ThrottleSchedulerState _state;
    private static bool                  _initialized;
    private static bool                  _closing;
    private static bool                  _closed;
    private static ulong                 _contexts;
    private static int                   _failure;

    private static nint       _wake;
    private static nint       _timer;
    private static nint       _worker;
    private static Operation* _operations;

    private struct Operation
    {
        internal BytePosition Target;
        internal Operation*   Next;
        internal int*         Result;
        internal int          Status;
        internal bool         Cancelled;

        internal nint CallerEvent;
        internal nint CompletionEvent;
        internal nint CancellationEvent;
        internal nint CancellationWait;
    }

    private struct WaitHandles
    {
        internal nint Wake;
        internal nint Timer;
    }

    internal static ThrottleServiceContext* AllocContext()
    {
        ThrottleServiceContext* context = (ThrottleServiceContext*)NativeMemory.Alloc(
            (nuint)sizeof(ThrottleServiceContext));

        if (context == null)
        {
            return null;
        }

        using (Gate.EnterScope())
        {
            if (!_closing && _failure >= 0)
            {
                InitializeState();
                int status = ThrottleAccounting.Initialize(ref _state, ref *context, NativeMethods.GetTickCount64());

                if (status >= 0)
                {
                    _contexts++;
                    return context;
                }
            }
        }

        NativeMemory.Free(context);
        return null;
    }

    internal static void FreeContext(ThrottleServiceContext* context)
    {
        if (context == null)
        {
            return;
        }

        using (Gate.EnterScope())
        {
            _contexts--;
            NativeMemory.Free(context);
        }
    }

    internal static int SetSettings(long rate, long capacity)
    {
        using (Gate.EnterScope())
        {
            if (_closing)
            {
                return ThrottleStatus.ShuttingDown;
            }

            if (_failure < 0)
            {
                return _failure;
            }

            InitializeState();
            int status = ThrottleAccounting.SetSettings(ref _state, rate, capacity, NativeMethods.GetTickCount64());

            if (status >= 0 && _wake != 0)
            {
                _ = NativeMethods.SetEvent(_wake);
            }

            return status;
        }
    }

    internal static void GetSettings(long* rate, long* capacity)
    {
        using (Gate.EnterScope())
        {
            if (rate != null)
            {
                *rate = _state.Rate;
            }

            if (capacity != null)
            {
                *capacity = _state.Capacity;
            }
        }
    }

    internal static int Start(
        ThrottleServiceContext* context,
        long                    bytes,
        nint                    cancellation,
        nint*                   completion,
        int*                    result)
    {
        if (completion == null)
        {
            return ThrottleStatus.InvalidPointer;
        }

        *completion = 0;

        if (context == null)
        {
            return ThrottleStatus.InvalidPointer;
        }

        Operation* operation = (Operation*)NativeMemory.Alloc((nuint)sizeof(Operation));
        if (operation == null)
        {
            return ThrottleStatus.OutOfMemory;
        }

        operation->Result = result;
        int  status       = InitializeOperation(operation, cancellation);
        bool queued       = false;

        if (status >= 0)
        {
            using (Gate.EnterScope())
            {
                status = PrepareOperation(context, bytes, operation, completion, out queued);
            }
        }

        if (status < 0)
        {
            if (result != null)
            {
                *result = status;
            }

            DestroyOperation(operation);
            return status;
        }

        if (!queued)
        {
            CompleteOperation(operation);
        }

        return ThrottleStatus.Success;
    }

    // The gate protects publication. The worker cannot access an operation until
    // all output storage and handles are ready and the starting call releases it.
    private static int PrepareOperation(
        ThrottleServiceContext* context,
        long                    bytes,
        Operation*              operation,
        nint*                   completion,
        out bool                queued)
    {
        queued = false;

        if (_closing)
        {
            return ThrottleStatus.ShuttingDown;
        }

        if (_failure < 0)
        {
            return _failure;
        }

        if (operation->CancellationEvent != 0)
        {
            uint wait = NativeMethods.WaitForSingleObject(operation->CancellationEvent, 0);
            if (wait == 0)
            {
                return ThrottleStatus.Cancelled;
            }

            if (wait == NativeMethods.WaitFailed)
            {
                return NativeMethods.LastError();
            }
        }

        InitializeState();

        long                   now         = NativeMethods.GetTickCount64();
        ThrottleSchedulerState nextState   = _state;
        ThrottleServiceContext nextContext = *context;

        int status = ThrottleAccounting.Reserve(ref nextState, ref nextContext, bytes, now, out BytePosition target);
        if (status < 0)
        {
            return status;
        }

        int delayMs = ThrottleAccounting.GetDelayMilliseconds(ref nextState, target, now);
        if (delayMs > 0)
        {
            status = EnsureWorker();
            if (status < 0)
            {
                return status;
            }
        }

        _state                   = nextState;
        *context                 = nextContext;
        operation->Target        = target;
        *completion              = operation->CallerEvent;
        operation->CallerEvent   = 0;

        if (operation->Result != null)
        {
            *operation->Result = ThrottleStatus.Pending;
        }

        if (delayMs > 0)
        {
            operation->Next = _operations;
            _operations     = operation;
            queued          = true;

            if (operation->CancellationWait != 0)
            {
                NativeMethods.SetThreadpoolWait(operation->CancellationWait, operation->CancellationEvent, 0);
            }

            _ = NativeMethods.SetEvent(_wake);
        }

        return ThrottleStatus.Success;
    }

    private static void InitializeState()
    {
        if (!_initialized)
        {
            _state       = new ThrottleSchedulerState(NativeMethods.GetTickCount64());
            _initialized = true;
        }
    }

    private static int InitializeOperation(Operation* operation, nint cancellation)
    {
        operation->CallerEvent = NativeMethods.CreateEvent(0, 1, 0, 0);
        if (operation->CallerEvent == 0)
        {
            return NativeMethods.LastError();
        }

        int status = Duplicate(operation->CallerEvent, &operation->CompletionEvent);
        if (status < 0 || cancellation == 0)
        {
            return status;
        }

        status = Duplicate(cancellation, &operation->CancellationEvent);
        if (status < 0)
        {
            return status;
        }

        operation->CancellationWait = NativeMethods.CreateThreadpoolWait(&OnCancellation, (nint)operation, 0);
        return operation->CancellationWait == 0 ? NativeMethods.LastError() : ThrottleStatus.Success;
    }

    private static int Duplicate(nint source, nint* target)
    {
        nint process = NativeMethods.GetCurrentProcess();

        return NativeMethods.DuplicateHandle(process, source, process, target, 0, 0, 2) == 0
            ? NativeMethods.LastError()
            : ThrottleStatus.Success;
    }

    private static int EnsureWorker()
    {
        if (_worker != 0)
        {
            return ThrottleStatus.Success;
        }

        _wake = NativeMethods.CreateEvent(0, 0, 0, 0);
        if (_wake == 0)
        {
            return NativeMethods.LastError();
        }

        _timer = NativeMethods.CreateWaitableTimerEx(0, 0, 2, 0x1F0003);
        if (_timer == 0 && NativeMethods.GetLastError() == 87)
        {
            _timer = NativeMethods.CreateWaitableTimerEx(0, 0, 0, 0x1F0003);
        }

        if (_timer == 0)
        {
            int status = NativeMethods.LastError();
            CloseWorkerHandles();
            return status;
        }

        _worker = NativeMethods.CreateThread(0, 0, &Run, 0, 0, null);
        if (_worker == 0)
        {
            int status = NativeMethods.LastError();
            CloseWorkerHandles();
            return status;
        }

        return ThrottleStatus.Success;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Run(nint argument)
    {
        WaitHandles handles = new()
        {
            Wake  = _wake,
            Timer = _timer
        };

        while (true)
        {
            Operation* completed = null;
            bool       stopping;

            using (Gate.EnterScope())
            {
                int nextDelay = 0;
                long now      = NativeMethods.GetTickCount64();

                Operation* current  = _operations;
                Operation* previous = null;

                while (current != null)
                {
                    Operation* next = current->Next;
                    int delayMs = _closing || _failure < 0 || current->Cancelled
                        ? 0
                        : ThrottleAccounting.GetDelayMilliseconds(ref _state, current->Target, now);

                    if (delayMs == 0)
                    {
                        if (previous == null)
                        {
                            _operations = next;
                        }
                        else
                        {
                            previous->Next = next;
                        }

                        current->Status = _failure < 0
                            ? _failure
                            : _closing || current->Cancelled ? ThrottleStatus.Cancelled : ThrottleStatus.Success;

                        current->Next = completed;
                        completed     = current;
                    }
                    else
                    {
                        if (nextDelay == 0 || delayMs < nextDelay)
                        {
                            nextDelay = delayMs;
                        }

                        previous = current;
                    }

                    current = next;
                }

                stopping = _closing || _failure < 0;

                if (!stopping && nextDelay > 0)
                {
                    long dueTime = -(long)(nextDelay * 10_000);

                    if (NativeMethods.SetWaitableTimer(_timer, &dueTime, 0, 0, 0, 0) == 0)
                    {
                        _failure = NativeMethods.LastError();
                        _ = NativeMethods.SetEvent(_wake);
                    }
                }
                else if (!stopping)
                {
                    _ = NativeMethods.CancelWaitableTimer(_timer);
                }
            }

            // Cancellation callbacks acquire the gate, so drain them only after
            // releasing it. The worker is the sole owner of terminal operations.
            while (completed != null)
            {
                Operation* next = completed->Next;
                CompleteOperation(completed);
                completed = next;
            }

            if (stopping)
            {
                return 0;
            }

            if (NativeMethods.WaitForMultipleObjects(2, (nint*)&handles, 0, NativeMethods.Infinite) == NativeMethods.WaitFailed)
            {
                int status = NativeMethods.LastError();

                using (Gate.EnterScope())
                {
                    _failure = status;
                }
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnCancellation(nint instance, nint context, nint wait, uint waitResult)
    {
        using (Gate.EnterScope())
        {
            ((Operation*)context)->Cancelled = true;
            _ = NativeMethods.SetEvent(_wake);
        }
    }

    private static void CompleteOperation(Operation* operation)
    {
        ReleaseCancellation(operation);

        if (operation->Result != null)
        {
            *operation->Result = operation->Status;
        }

        _ = NativeMethods.SetEvent(operation->CompletionEvent);
        DestroyOperation(operation);
    }

    private static void ReleaseCancellation(Operation* operation)
    {
        if (operation->CancellationWait != 0)
        {
            NativeMethods.SetThreadpoolWait(operation->CancellationWait, 0, 0);
            NativeMethods.WaitForThreadpoolWaitCallbacks(operation->CancellationWait, 1);
            NativeMethods.CloseThreadpoolWait(operation->CancellationWait);
            operation->CancellationWait = 0;
        }

        if (operation->CancellationEvent != 0)
        {
            _ = NativeMethods.CloseHandle(operation->CancellationEvent);
            operation->CancellationEvent = 0;
        }
    }

    private static void DestroyOperation(Operation* operation)
    {
        ReleaseCancellation(operation);

        if (operation->CompletionEvent != 0)
        {
            _ = NativeMethods.CloseHandle(operation->CompletionEvent);
        }

        if (operation->CallerEvent != 0)
        {
            _ = NativeMethods.CloseHandle(operation->CallerEvent);
        }

        NativeMemory.Free(operation);
    }

    internal static int Shutdown()
    {
        nint worker;

        using (Gate.EnterScope())
        {
            if (_contexts != 0 || _closing && !_closed)
            {
                return ThrottleStatus.Busy;
            }

            if (_closed)
            {
                return ThrottleStatus.Success;
            }

            _closing = true;
            worker   = _worker;

            if (_wake != 0)
            {
                _ = NativeMethods.SetEvent(_wake);
            }
        }

        if (worker != 0 && NativeMethods.WaitForSingleObject(worker, NativeMethods.Infinite) == NativeMethods.WaitFailed)
        {
            return NativeMethods.LastError();
        }

        using (Gate.EnterScope())
        {
            CloseWorkerHandles();
            _closed = true;
        }

        return ThrottleStatus.Success;
    }

    private static void CloseWorkerHandles()
    {
        if (_worker != 0)
        {
            _ = NativeMethods.CloseHandle(_worker);
            _worker = 0;
        }

        if (_timer != 0)
        {
            _ = NativeMethods.CloseHandle(_timer);
            _timer = 0;
        }

        if (_wake != 0)
        {
            _ = NativeMethods.CloseHandle(_wake);
            _wake = 0;
        }
    }
}
#endif
