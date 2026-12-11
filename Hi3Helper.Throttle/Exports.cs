using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Hi3Helper.Throttle;

internal static class Exports
{
    internal const int Pending   = unchecked((int)0x8000000A);
    internal const int Cancelled = unchecked((int)0x800704C7);

#if UseDllMainWorkaround
    [UnmanagedCallersOnly(EntryPoint = "DllProcessAttach")]
    private static void DllProcessAttach(nint hModule) { }
#endif

    /// <summary>
    /// Allocate and initialize a context owned by this library.
    /// Returns null if allocation or initialization fails.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "AllocContext", CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe ThrottleServiceContext* AllocContext()
    {
        ThrottleServiceContext* context = null;

        try
        {
            context = (ThrottleServiceContext*)NativeMemory.Alloc((nuint)sizeof(ThrottleServiceContext));
            if (context == null)
            {
                return null;
            }

            *context = new ThrottleServiceContext();
            return context;
        }
        catch
        {
            NativeMemory.Free(context);
            return null;
        }
    }

    /// <summary>
    /// Free a context returned by AllocContext. A null pointer is allowed.
    /// </summary>
    /// <remarks>
    /// Do not free a context while another call is using it. Pending waits retain
    /// reservation values, so they can finish after the context has been freed.
    /// </remarks>
    [UnmanagedCallersOnly(EntryPoint = "FreeContext", CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe void FreeContext(ThrottleServiceContext* context)
        => NativeMemory.Free(context);

    [UnmanagedCallersOnly(EntryPoint = "ThrottleServiceSetSharedThrottleBytes", CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe int ThrottleServiceSetSharedThrottleBytes(long bytesPerSecond, long* burstBytes)
        => ThrottleServiceContext.SetSharedThrottleBytes(bytesPerSecond, burstBytes == null ? null : *burstBytes);

    [UnmanagedCallersOnly(EntryPoint = "ThrottleServiceGetSharedThrottleBytes", CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe void ThrottleServiceGetSharedThrottleBytes(long* bytesPerSecond, long* burstBytes)
    {
        (long rate, long capacity) = ThrottleScheduler.GetSettings();

        if (bytesPerSecond != null)
        {
            *bytesPerSecond = rate;
        }

        if (burstBytes != null)
        {
            *burstBytes = capacity;
        }
    }

    /// <summary>
    /// Start a wait. The caller owns the returned completion event.
    /// </summary>
    /// <remarks>
    /// The event signals completion, including cancellation or failure;
    /// use the result-bearing export to distinguish them.
    /// </remarks>
    [UnmanagedCallersOnly(EntryPoint = "ThrottleServiceAddBytesOrWaitAsync", CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe int ThrottleServiceAddBytesOrWaitAsync(
        ThrottleServiceContext* context,
        long                    readBytes,
        nint                    cancelTokenHandle,
        nint*                   asyncWaitHandle)
        => Start(context, readBytes, cancelTokenHandle, asyncWaitHandle, null);

    /// <summary>
    /// Start a wait and write its final HRESULT before signaling completion.
    /// </summary>
    /// <remarks>
    /// The result pointer must remain valid until the completion event is signaled.
    /// </remarks>
    [UnmanagedCallersOnly(EntryPoint = "ThrottleServiceAddBytesOrWaitAsyncWithResult", CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe int ThrottleServiceAddBytesOrWaitAsyncWithResult(
        ThrottleServiceContext* context,
        long                    readBytes,
        nint                    cancelTokenHandle,
        nint*                   asyncWaitHandle,
        int*                    result)
    {
        if (result != null)
        {
            return Start(context, readBytes, cancelTokenHandle, asyncWaitHandle, result);
        }

        if (asyncWaitHandle != null)
        {
            *asyncWaitHandle = 0;
        }

        return unchecked((int)0x80004003);
    }

    private static unsafe int Start(
        ThrottleServiceContext* context,
        long                    bytes,
        nint                    cancellation,
        nint*                   completion,
        int*                    result)
    {
        if (completion == null)
        {
            return unchecked((int)0x80004003);
        }

        *completion = 0;

        if (context == null)
        {
            return unchecked((int)0x80004003);
        }

        NativeOperation? operation = null;

        try
        {
            operation = new NativeOperation();
            operation.Initialize(cancellation);

            // Reserve synchronously: no context pointer survives this call.
            ValueTask waiting = ThrottleServiceContext.AddBytesOrWaitAsync(ref *context, bytes, operation.Token);

            if (result != null)
            {
                *result = Pending;
            }

            *completion = operation.DetachCallerEvent();
            _           = operation.RunAsync(waiting, (nint)result);
            return 0;
        }
        catch (Exception error)
        {
            operation?.Dispose();

            int status = GetErrorCode(error);

            if (result != null)
            {
                *result = status;
            }

            return status;
        }
    }

    private static int GetErrorCode(Exception error)
    {
        return error switch
        {
            OperationCanceledException => Cancelled,
            Win32Exception { NativeErrorCode: > 0 } native => unchecked((int)(0x80070000u | ((uint)native.NativeErrorCode & 0xFFFFu))),
            _ => error.HResult
        };
    }

    private sealed class NativeOperation : IDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();

        private nint     _callerEvent;
        private nint     _completionEvent;
        private nint     _cancelEvent;
        private nint     _cancelWait;
        private GCHandle _selfHandle;

        internal CancellationToken Token => _cancellation.Token;

        internal unsafe void Initialize(nint cancellation)
        {
            _callerEvent = PInvoke.CreateEvent(0, 1, 0, 0);
            if (_callerEvent == 0)
            {
                throw new Win32Exception();
            }

            _completionEvent = Duplicate(_callerEvent);

            if (cancellation == 0)
            {
                return;
            }

            _cancelEvent = Duplicate(cancellation);
            _selfHandle = GCHandle.Alloc(this);
            _cancelWait = PInvoke.CreateThreadpoolWait(
                &OnCancellation,
                GCHandle.ToIntPtr(_selfHandle),
                0);

            if (_cancelWait == 0)
            {
                throw new Win32Exception();
            }

            PInvoke.SetThreadpoolWait(_cancelWait, _cancelEvent, 0);
        }

        internal nint DetachCallerEvent()
        {
            nint result = _callerEvent;
            _callerEvent = 0;

            return result;
        }

        internal async Task RunAsync(ValueTask waiting, nint result)
        {
            int status = 0;

            try
            {
                await waiting.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                status = Cancelled;
            }
            catch (Exception error)
            {
                status = GetErrorCode(error);
            }
            finally
            {
                // Drain callbacks before releasing their state and cancellation handle.
                ReleaseCancellation();
                WriteResult(result, status);
                _ = PInvoke.SetEvent(_completionEvent);
                Dispose();
            }
        }

        private static unsafe void WriteResult(nint result, int status)
        {
            if (result != 0)
            {
                *(int*)result = status;
            }
        }

        private static nint Duplicate(nint handle)
        {
            nint process = PInvoke.GetCurrentProcess();

            return PInvoke.DuplicateHandle(process,
                                           handle,
                                           process,
                                           out nint duplicate,
                                           0,
                                           0,
                                           2) == 0 ? throw new Win32Exception() : duplicate;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static void OnCancellation(
            nint instance,
            nint context,
            nint wait,
            uint waitResult)
        {
            GCHandle        handle    = GCHandle.FromIntPtr(context);
            NativeOperation operation = (NativeOperation)handle.Target!;

            operation._cancellation.Cancel();
        }

        private void ReleaseCancellation()
        {
            if (_cancelWait != 0)
            {
                PInvoke.SetThreadpoolWait(_cancelWait, 0, 0);
                PInvoke.WaitForThreadpoolWaitCallbacks(_cancelWait, 1);
                PInvoke.CloseThreadpoolWait(_cancelWait);
                _cancelWait = 0;
            }

            if (_cancelEvent != 0)
            {
                _ = PInvoke.CloseHandle(_cancelEvent);
                _cancelEvent = 0;
            }

            if (_selfHandle.IsAllocated)
            {
                _selfHandle.Free();
            }
        }

        public void Dispose()
        {
            ReleaseCancellation();
            _cancellation.Dispose();

            if (_completionEvent != 0)
            {
                _ = PInvoke.CloseHandle(_completionEvent);
                _completionEvent = 0;
            }

            if (_callerEvent == 0) return;
            _            = PInvoke.CloseHandle(_callerEvent);
            _callerEvent = 0;
        }
    }
}
