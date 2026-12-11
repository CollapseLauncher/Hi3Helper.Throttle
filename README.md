# Hi3Helper.Throttle
A simple library which provides throttling service for download or other data processing functionality.

The native Windows x64 library targets .NET 10 and .NET 11. SDK builds enable
runtime async only for .NET 11. Both targets use the same source and expose
library-owned context pointers.

Build both managed targets with `dotnet build Hi3Helper.Throttle.slnx -c Release -p:Platform=x64`.
Building both targets requires the .NET 11 SDK. With the .NET 10 SDK, add
`-p:TargetFrameworks=net10.0` to build, publish, or regression commands to select
only the .NET 10 target.

For a NativeAOT DLL, select the target framework explicitly:

```powershell
dotnet publish Hi3Helper.Throttle/Hi3Helper.Throttle.csproj -c Release -f net10.0 -r win-x64 -p:PublishAot=true -p:NativeLib=Shared
dotnet publish Hi3Helper.Throttle/Hi3Helper.Throttle.csproj -c Release -f net11.0 -r win-x64 -p:PublishAot=true -p:NativeLib=Shared
```

The existing publish profiles continue to select .NET 11.

BFlat compiles the source directly using its bundled runtime, independently of
the SDK target frameworks and MSBuild runtime-async setting. The bundled BFlat
10.0.0-rc.1 compiler uses its .NET 10 runtime; selecting .NET 11 requires a BFlat
distribution that supplies that runtime. Compile using the full `DotNet` standard
library as follows:

```powershell
$sources = Get-ChildItem 'Hi3Helper.Throttle/*.cs', 'Hi3Helper.Throttle/Delays/*.cs' |
    Select-Object -ExpandProperty FullName

New-Item -ItemType Directory -Path 'Hi3Helper.Throttle/Build/bflat' -Force | Out-Null

& './Hi3Helper.Throttle/bflat10/bflat.exe' build @sources `
    --target Shared --stdlib DotNet --os windows --arch x64 `
    -o 'Hi3Helper.Throttle/Build/bflat/Hi3Helper.Throttle.dll'
```

The rate and burst settings are shared; each context accounts for its own byte budget.
A zero rate disables throttling and releases pending waits. A zero burst allows no
initial burst. Negative rates and burst sizes are rejected without changing settings.

The library allocates and initializes contexts through `AllocContext`, and releases
them through `FreeContext`, using `NativeMemory` inside the DLL. Clients hold an
opaque pointer and do not allocate, initialize, copy, inspect, or free the struct's
storage themselves. The internal layout remains sequential with 8-byte packing;
its size is determined from the struct rather than a fixed size declaration.

```c
typedef struct ThrottleServiceContext ThrottleServiceContext;

ThrottleServiceContext* AllocContext(void);
void FreeContext(ThrottleServiceContext* context);
```

`AllocContext` returns null if allocation or initialization fails. Pass each
successful allocation to `FreeContext` exactly once, through the same loaded DLL.
`FreeContext(NULL)` is allowed. Do not reuse a freed pointer or free a context while
another call is using it. Concurrent charges on the same live context are serialized
internally.

Byte charges are reserved synchronously. After the native wait-starting call returns,
the context may be freed even if that wait is still pending. Freeing the context
does not cancel pending waits; those retain reservation values rather than the pointer.

Requests may exceed the burst allowance. Their excess is charged against future
budget instead of waiting for the bucket to hold the entire request. Cancelling a
wait does not refund bytes already reported as processed. Changes to the rate apply
to pending reservations; burst changes affect subsequent charges.

The original `ThrottleServiceAddBytesOrWaitAsync` export retains its signature and
signals its completion event on success, cancellation, or failure. The caller owns
and must close that returned event handle. The library duplicates cancellation and
completion handles internally so their lifetime is independent of the caller's handles.

Callers needing the final status can use this additional export:

```c
int32_t ThrottleServiceAddBytesOrWaitAsyncWithResult(
    ThrottleServiceContext* context,
    int64_t readBytes,
    void* cancellationEvent,
    void** completionEvent,
    int32_t* result);
```

The return value reports setup errors. On success, `result` starts as `E_PENDING`
and receives the final HRESULT before the completion event is signaled: `S_OK` for
success, `HRESULT_FROM_WIN32(ERROR_CANCELLED)` for cancellation, or a failure HRESULT.
Its storage must remain valid until that event is signaled.

The `Test` client is left for the separate client migration. Regression checks use
`AllocContext` and `FreeContext` directly and do not depend on that client's struct layout.

Run the Windows regression checks with:

```powershell
dotnet run --project RegressionTests/RegressionTests.csproj -c Release -f net10.0
dotnet run --project RegressionTests/RegressionTests.csproj -c Release -f net11.0
```

Append the path to a published DLL after `--` to also test its actual exports,
including context allocation and release, rather than only entry points in the
regression executable.
