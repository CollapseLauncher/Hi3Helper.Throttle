using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

// ReSharper disable ConvertToExtensionBlock

namespace Test;

public static class ThrottleHelper
{
    [DllImport("Hi3Helper.Throttle.dll", EntryPoint = "ThrottleServiceSetSharedThrottleBytes")]
    internal static extern int ThrottleServiceSetSharedThrottleBytes(long bytesPerSecond, in long burstBytes);

    [DllImport("Hi3Helper.Throttle.dll", EntryPoint = "ThrottleServiceAddBytesOrWaitAsyncWithResult")]
    private static extern int ThrottleServiceAddBytesOrWaitAsyncWithResult(
        nint     contextP,
        long     readBytes,
        nint     cancellationEvent,
        out nint completionEvent,
        nint     result);

    [DllImport("Hi3Helper.Throttle.dll", EntryPoint = "AllocContext")]
    internal static extern nint AllocContext();

    [DllImport("Hi3Helper.Throttle.dll", EntryPoint = "FreeContext")]
    internal static extern void FreeContext(nint contextP);

    [DllImport("kernel32.dll", EntryPoint = "CloseHandle")]
    private static extern int CloseHandle(nint hObject);

    public static ValueTask AddBytesOrWaitAsync(
        nint              context,
        long              readBytes,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        nint result     = Marshal.AllocHGlobal(sizeof(int));
        nint completion = 0;

        SafeWaitHandle? cancellation           = token.CanBeCanceled ? token.WaitHandle.SafeWaitHandle : null;
        bool            cancellationReferenced = false;

        try
        {
            cancellation?.DangerousAddRef(ref cancellationReferenced);

            int hr = ThrottleServiceAddBytesOrWaitAsyncWithResult(context,
                                                                  readBytes,
                                                                  cancellation?.DangerousGetHandle() ?? 0,
                                                                  out completion,
                                                                  result);

            Marshal.ThrowExceptionForHR(hr);
        }
        catch
        {
            Marshal.FreeHGlobal(result);

            if (completion != 0)
            {
                _ = CloseHandle(completion);
            }

            throw;
        }
        finally
        {
            if (cancellationReferenced)
            {
                cancellation!.DangerousRelease();
            }
        }

        return new ValueTask(WaitForCompletionAsync(completion, result, token));
    }

    private static Task WaitForCompletionAsync(
        nint              completion,
        nint              result,
        CancellationToken token)
    {
        TaskCompletionSource<bool> source = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CompletionWaitHandle       wait   = new(completion);

        ThreadPool.UnsafeRegisterWaitForSingleObject(
            wait,
            (_, _) =>
            {
                int status = Marshal.ReadInt32(result);

                Marshal.FreeHGlobal(result);
                wait.Dispose();

                switch (status)
                {
                    case unchecked((int)0x800704C7):
                        source.TrySetCanceled(token);
                        break;
                    case < 0:
                        source.TrySetException(Marshal.GetExceptionForHR(status)!);
                        break;
                    default:
                        source.TrySetResult(true);
                        break;
                }
            },
            null,
            -1,
            true);

        return source.Task;
    }

    private sealed class CompletionWaitHandle : WaitHandle
    {
        internal CompletionWaitHandle(nint handle)
        {
            SafeWaitHandle = new SafeWaitHandle(handle, true);
        }
    }
}

public class Program
{
    public static async Task Main(params string[] args)
    {
        if (args.Length == 0)
        {
            return;
        }

        ThrottleHelper.ThrottleServiceSetSharedThrottleBytes(1024 * 1024, 0);
        nint context = ThrottleHelper.AllocContext();
        try
        {
            await using Stream fileStream = File.OpenRead(args[0]);
            byte[]             buffer     = ArrayPool<byte>.Shared.Rent(32 * 1024);

            try
            {
                int read;
                while ((read = await fileStream.ReadAsync(buffer)) > 0)
                {
                    await ThrottleHelper.AddBytesOrWaitAsync(context, read);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        finally
        {
            ThrottleHelper.FreeContext(context);
        }
    }
}