# Hi3Helper.Throttle

A library for limiting download, upload, and other I/O operations. Built using
the **.NET 10 or .NET 11 SDK** and **BFlat** (including ZeroLib).

## Windows targets

| Architecture | .NET SDK | BFlat ZeroLib | BFlat DotNet |
| --- | --- | --- | --- |
| x64 | Yes | Yes | Yes |
| x86 | Yes | Yes | Not supported by the bundled BFlat runtime |
| ARM64 | Yes | Yes | Yes |

32-bit ARM is not a Windows target in these toolchains. ARM64 builds have been
cross-compiled; running them on ARM64 Windows hardware still needs verification.

## Build with the .NET SDK

Run one of these commands from the repository folder to create a native DLL:

```powershell
# .NET 10
dotnet publish Hi3Helper.Throttle/Hi3Helper.Throttle.csproj -c Release -f net10.0 -r win-x64 -p:PublishAot=true -p:NativeLib=Shared

# .NET 11
dotnet publish Hi3Helper.Throttle/Hi3Helper.Throttle.csproj -c Release -f net11.0 -r win-x64 -p:PublishAot=true -p:NativeLib=Shared
```

If only the .NET 10 SDK is installed, add `-p:TargetFrameworks=net10.0`.
The existing publish profiles use .NET 11.

For x86 or ARM64, replace `-r win-x64` with `-r win-x86` or `-r win-arm64`.
Install the matching Visual Studio C++ build tools when cross-compiling. SDK
ARM64 builds use standard .NET DLL startup because the current NativeDllMain
package supplies only x86 and x64 objects.

## Build with BFlat

```powershell
# ZeroLib
./build-bflat.ps1 -Runtime Zero

# BFlat's full .NET runtime
./build-bflat.ps1 -Runtime DotNet

# Other architectures (x64 is the default)
./build-bflat.ps1 -Runtime Zero -Architecture x86
./build-bflat.ps1 -Runtime Zero -Architecture arm64
./build-bflat.ps1 -Runtime DotNet -Architecture arm64
```

The script expects BFlat at `Hi3Helper.Throttle/bflat10/bflat.exe`. Use
`-CompilerPath` to select another installation, or `-OutputDirectory` to choose
where the output goes. The .NET version comes from your BFlat installation.

By default, DLLs go into `Hi3Helper.Throttle/Build/Zero` or
`Hi3Helper.Throttle/Build/DotNet`.
Other architectures go into an `x86` or `arm64` subfolder, so builds can coexist.

### Static library

To link the library directly into your application:

```powershell
./build-bflat.ps1 -Runtime Zero -LibraryType Static
./build-bflat.ps1 -Runtime Zero -LibraryType Static -Architecture x86
./build-bflat.ps1 -Runtime Zero -LibraryType Static -Architecture arm64
```

This creates `Hi3Helper.Throttle.lib` and `Hi3Helper.Throttle.link.rsp` in
`Hi3Helper.Throttle/Build/Zero/Static` for x64, or the architecture's `Static`
subfolder for x86/ARM64. Pass both to your native linker.
**Use ZeroLib when linking into an existing .NET NativeAOT application.**

For a native application without another .NET runtime, `-Runtime DotNet` also
supports static builds. These require a host built with `/MD` and normal C/C++
startup. Keep BFlat at its original path until linking finishes; the `.link.rsp`
file points to its runtime libraries.

## Using the library

A context tracks one transfer. Each context has its own allowance, while all
contexts share the same speed settings. Set the rate, create a context, then
report each block of processed bytes and wait before continuing.

### Exports

Functions that return a status use Windows `HRESULT` values. `S_OK` means
success; use `FAILED(status)` to check for an error.

| Export | Description |
| --- | --- |
| `GetVersion` | Writes a pointer to the library's null-terminated UTF-16 version string into the supplied output pointer. The output pointer must not be `NULL`. Returns nothing; the string belongs to the library and must not be modified or freed by the caller. |
| `AllocContext` | Creates and initializes a context. Returns `NULL` or `nint.Zero` (for C# import) if allocation or initialization fails. |
| `FreeContext` | Releases a context created by `AllocContext`. `NULL` or `nint.Zero` (for C# import) will be ignored. |
| `ThrottleServiceSetSharedThrottleBytes` | Sets the rate in bytes per second and the burst allowance. In C, pass `NULL` for the burst pointer to use the rate as the burst. With the C# `ref long` declaration below, pass a variable containing the burst value. A rate of `0` disables throttling; a burst value of `0` allows no initial burst. Negative values are rejected. Returns status. |
| `ThrottleServiceGetSharedThrottleBytes` | Gets the current rate and burst allowance to the supplied pointers. Either pointer may be `NULL`. Returns nothing. |
| `ThrottleServiceAddBytesOrWaitAsync` | Reports processed bytes and returns a completion event. Pass a cancellation event or `NULL`. Its return status reports whether the operation started; the event signals completion, including cancellation or failure. Close the returned event when finished. |
| `ThrottleServiceAddBytesOrWaitAsyncWithResult` | Works like the event-only version, but also writes the final status before signaling completion. Keep the result pointer valid until the event is signaled. The final status is `S_OK`, `HRESULT_FROM_WIN32(ERROR_CANCELLED)`, or another error. |
| `Shutdown` | Stops ZeroLib's background work and drains pending callbacks. Free library-owned contexts and stop other calls first. Returns `S_OK` when finished, or `HRESULT_FROM_WIN32(ERROR_BUSY)` if contexts remain or shutdown is already running. Full .NET builds return `E_NOTIMPL`. |

### Import and function-pointer signatures

For C#, place these declarations inside a class with
`using System.Runtime.InteropServices;` and add this attribute to **each** method:

```csharp
[DllImport("Hi3Helper.Throttle.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
```

The C column provides function-pointer typedefs for calling exports, for example
after resolving them with `GetProcAddress`. Include `<windows.h>` and `<stdint.h>`,
and declare the opaque context type first:

```c
typedef struct ThrottleServiceContext ThrottleServiceContext;
```

All signatures target Windows x86, x64, and ARM64 and explicitly use `Cdecl` / `__cdecl` for the C API.
On x64, `Cdecl` and `Stdcall` use the same platform calling convention.
On x86, use `Cdecl` for these exports; Windows API callbacks use `Stdcall`.
C# `int` corresponds to the 32-bit `HRESULT`
status; `nint` holds a context pointer, event handle, or allocated result address.

| Export | C# `DllImport` method declaration | C function-pointer typedef |
| --- | --- | --- |
| `GetVersion` | `internal static extern void GetVersion(out nint version);` | `typedef void (__cdecl *GetVersionFn)(uint16_t** version);` |
| `AllocContext` | `internal static extern nint AllocContext();` | `typedef ThrottleServiceContext* (__cdecl *AllocContextFn)(void);` |
| `FreeContext` | `internal static extern void FreeContext(nint context);` | `typedef void (__cdecl *FreeContextFn)(ThrottleServiceContext* context);` |
| `ThrottleServiceSetSharedThrottleBytes` | `internal static extern int ThrottleServiceSetSharedThrottleBytes(long bytesPerSecond, ref long burstBytes);` | `typedef HRESULT (__cdecl *SetSharedThrottleBytesFn)(int64_t bytesPerSecond, const int64_t* burstBytes);` |
| `ThrottleServiceGetSharedThrottleBytes` | `internal static extern void ThrottleServiceGetSharedThrottleBytes(out long bytesPerSecond, out long burstBytes);` | `typedef void (__cdecl *GetSharedThrottleBytesFn)(int64_t* bytesPerSecond, int64_t* burstBytes);` |
| `ThrottleServiceAddBytesOrWaitAsync` | `internal static extern int ThrottleServiceAddBytesOrWaitAsync(nint context, long readBytes, nint cancellationEvent, out nint completionEvent);` | `typedef HRESULT (__cdecl *AddBytesOrWaitAsyncFn)(ThrottleServiceContext* context, int64_t readBytes, HANDLE cancellationEvent, HANDLE* completionEvent);` |
| `ThrottleServiceAddBytesOrWaitAsyncWithResult` | `internal static extern int ThrottleServiceAddBytesOrWaitAsyncWithResult(nint context, long readBytes, nint cancellationEvent, out nint completionEvent, nint result);` | `typedef HRESULT (__cdecl *AddBytesOrWaitAsyncWithResultFn)(ThrottleServiceContext* context, int64_t readBytes, HANDLE cancellationEvent, HANDLE* completionEvent, HRESULT* result);` |
| `Shutdown` | `internal static extern int Shutdown();` | `typedef HRESULT (__cdecl *ShutdownFn)(void);` |

These C# declarations use `ref` and `out` for values accessed during the call;
they do not require an `unsafe` block. To use the rate as the burst, assign the
same value to the `burstBytes` variable. The getter reads both settings at once.
Pass `0` for `cancellationEvent` when cancellation is not needed.

`GetVersion` returns a string address, not an array of numeric version components.
Use `Marshal.PtrToStringUni(version)` to copy a valid UTF-16 string into C#.
In C, the output variable is `uint16_t* version = NULL`; pass `&version` to the
export. Neither caller owns the returned character buffer.

> [!IMPORTANT]
> The current full .NET implementation pins its dynamically created version string
> only during `GetVersion`. Its address is not guaranteed to remain valid after
> return if the GC moves the string, even for an immediate copy. The export needs
> stable storage before callers can safely rely on that pointer. ZeroLib uses a
> static string literal. In all cases, do not retain a pointer after unloading.

The asynchronous `result` is the exception: allocate it with
`Marshal.AllocHGlobal(sizeof(int))`, read it with `Marshal.ReadInt32` after
completion, then release it with `Marshal.FreeHGlobal`. Do not declare it as
`out int` or `ref int`: the library writes the final status after the import
returns, beyond the lifetime guaranteed by that marshalling. The C# helper below
keeps this storage alive until the completion event is signaled.

### C# example
This example performs a dummy read operation to a local file with speed throttled at **1 MiB/s** with no initial burst being set. In this example, we wrote a small `async` helper to await the `ThrottleServiceAddBytesOrWaitAsyncWithResult` completion.

```CSharp
using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Test;

public static class ThrottleHelper
{
    [DllImport("Hi3Helper.Throttle.dll", EntryPoint = "ThrottleServiceSetSharedThrottleBytes", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ThrottleServiceSetSharedThrottleBytes(long bytesPerSecond, ref long burstBytes);

    [DllImport("Hi3Helper.Throttle.dll", EntryPoint = "ThrottleServiceAddBytesOrWaitAsyncWithResult", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ThrottleServiceAddBytesOrWaitAsyncWithResult(
        nint     contextP,
        long     readBytes,
        nint     cancellationEvent,
        out nint completionEvent,
        nint     result);

    [DllImport("Hi3Helper.Throttle.dll", EntryPoint = "AllocContext", CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint AllocContext();

    [DllImport("Hi3Helper.Throttle.dll", EntryPoint = "FreeContext", CallingConvention = CallingConvention.Cdecl)]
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

        long burstBytes = 0;
        ThrottleHelper.ThrottleServiceSetSharedThrottleBytes(1024 * 1024, ref burstBytes);
        nint   context = ThrottleHelper.AllocContext();
        byte[] buffer  = ArrayPool<byte>.Shared.Rent(32 * 1024);
        try
        {
            await using Stream fileStream = File.OpenRead(args[0]);

            int read;
            while ((read = await fileStream.ReadAsync(buffer)) > 0)
            {
                await ThrottleHelper.AddBytesOrWaitAsync(context, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            ThrottleHelper.FreeContext(context);
        }
    }
}
```

### C example

Same as C# example previously, this code reads a dummy read operation with speed throttled at **1 MiB/s** with no initial burst. Although, callback definitions are defined, including `AllocContext`, `FreeContext`, `ThrottleServiceSetSharedThrottleBytes`, `ThrottleServiceAddBytesOrWaitAsyncWithResult` and `Shutdown`.

```c
#include <windows.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>

typedef struct ThrottleServiceContext ThrottleServiceContext;

ThrottleServiceContext* __cdecl AllocContext(void);
void __cdecl FreeContext(ThrottleServiceContext* context);
HRESULT __cdecl ThrottleServiceSetSharedThrottleBytes(int64_t bytesPerSecond, const int64_t* burstBytes);
HRESULT __cdecl ThrottleServiceAddBytesOrWaitAsyncWithResult(
    ThrottleServiceContext* context,
    int64_t readBytes,
    HANDLE cancellationEvent,
    HANDLE* completionEvent,
    HRESULT* result);
HRESULT __cdecl Shutdown(void);

static HRESULT WaitForBudget(ThrottleServiceContext* context, int64_t bytes)
{
    HANDLE completion = NULL;
    HRESULT result = E_PENDING;
    HRESULT status = ThrottleServiceAddBytesOrWaitAsyncWithResult(
        context, bytes, NULL, &completion, &result);

    if (FAILED(status))
    {
        return status;
    }

    if (WaitForSingleObject(completion, INFINITE) != WAIT_OBJECT_0)
    {
        /* A pending operation may still write result. Do not return its stack storage. */
        fputs("Could not wait for completion.\n", stderr);
        ExitProcess(EXIT_FAILURE);
    }

    CloseHandle(completion);
    return result;
}

int main(int argc, char** argv)
{
    FILE* input = NULL;
    ThrottleServiceContext* context = NULL;
    unsigned char buffer[32 * 1024];
    const int64_t burst = 0;
    uint64_t total = 0;
    size_t bytes;
    HRESULT status;
    HRESULT stopped;

    if (argc != 2)
    {
        fprintf(stderr, "Usage: %s <file>\n", argv[0]);
        return EXIT_FAILURE;
    }

    if (fopen_s(&input, argv[1], "rb") != 0)
    {
        fputs("Could not open the file.\n", stderr);
        return EXIT_FAILURE;
    }

    status = ThrottleServiceSetSharedThrottleBytes(1024 * 1024, &burst);
    if (FAILED(status))
    {
        goto cleanup;
    }

    context = AllocContext();
    if (context == NULL)
    {
        status = E_OUTOFMEMORY;
        goto cleanup;
    }

    while ((bytes = fread(buffer, 1, sizeof(buffer), input)) > 0)
    {
        status = WaitForBudget(context, (int64_t)bytes);
        if (FAILED(status))
        {
            goto cleanup;
        }

        total += bytes;
        /* Process or write the bytes here. */
    }

    status = ferror(input) ? E_FAIL : S_OK;

cleanup:
    FreeContext(context);
    fclose(input);

    stopped = Shutdown();
    if (SUCCEEDED(status) && FAILED(stopped) && stopped != E_NOTIMPL)
    {
        status = stopped;
    }

    if (FAILED(status))
    {
        fprintf(stderr, "Operation failed: 0x%08lX\n", (unsigned long)status);
        return EXIT_FAILURE;
    }

    printf("Processed %llu bytes.\n", (unsigned long long)total);
    return EXIT_SUCCESS;
}
```

To build against the ZeroLib static library, use an **x64 Visual Studio developer
PowerShell**:

```powershell
./build-bflat.ps1 -Runtime Zero -LibraryType Static
$libraryDirectory = Resolve-Path Hi3Helper.Throttle/Build/Zero/Static
cl /nologo /W4 /std:c17 /MD /c reader.c
link /nologo reader.obj "$libraryDirectory/Hi3Helper.Throttle.lib" "@$libraryDirectory/Hi3Helper.Throttle.link.rsp" /out:reader.exe
./reader.exe path/to/file.bin
```

For a DLL build, the same C declarations work with its import `.lib`; place the
matching `Hi3Helper.Throttle.dll` beside the executable.
Use the matching x86 or ARM64 developer shell and library directory when building
for those architectures. The application and library must use the same architecture.

### Unloading

For ZeroLib, stop other library calls, free contexts, and wait for `Shutdown` to
succeed before calling `FreeLibrary`. Completion events alone do not guarantee
that background cleanup has finished. Do not call `Shutdown` from `DllMain`.
Shutdown is final for that loaded instance.

Full .NET builds, whether made with the SDK or BFlat DotNet, return `E_NOTIMPL`
from `Shutdown` and do not support runtime unloading through this API. The C
example allows that result because it exits the process without unloading a DLL.
