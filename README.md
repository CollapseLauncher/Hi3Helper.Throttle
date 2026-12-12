# Hi3Helper.Throttle
A simple library which provides throttling service for download or other data processing functionality.

The native Windows x64 library supports the .NET 10 and .NET 11 runtimes and
BFlat's ZeroLib runtime. SDK builds enable runtime async only for .NET 11.
Every build exposes the same library-owned context pointers and throttling exports.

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

BFlat compiles the same sources directly using its bundled runtime, independently
of the SDK target frameworks and MSBuild runtime-async setting. The bundled BFlat
10.0.0-rc.1 compiler supplies its .NET 10 and ZeroLib runtimes; a .NET 11 full-runtime
build requires a BFlat distribution supplying that runtime.

```powershell
./build-bflat.ps1 -Runtime Zero
./build-bflat.ps1 -Runtime DotNet
```

The DLLs are written to `Hi3Helper.Throttle/Build/Zero` and
`Hi3Helper.Throttle/Build/DotNet`. Use `-CompilerPath` to select another BFlat
distribution or `-OutputDirectory` to change the output directory.

BFlat can also produce a Windows x64 static library:

```powershell
./build-bflat.ps1 -Runtime Zero -LibraryType Static
./build-bflat.ps1 -Runtime DotNet -LibraryType Static
```

Static builds write `Hi3Helper.Throttle.lib` and `Hi3Helper.Throttle.link.rsp`
into the runtime's `Static` subdirectory, keeping the default DLL output separate.
The `.lib` is an archive of native code, rather than a DLL import library. The
script uses BFlat's object-only compilation and bundled LLVM archiver; it does
not require Visual Studio to create the archive. SDK publishing is unchanged.

Link the archive directly into a native Windows x64 application. Declare the
existing C entry points without `__declspec(dllimport)` and pass the accompanying
response file to the final linker. For example, from an x64 Visual Studio
developer PowerShell with `client.c` containing those declarations:

```powershell
$libraryDirectory = Resolve-Path Hi3Helper.Throttle/Build/Zero/Static
cl /nologo /MD /c client.c
link /nologo client.obj "$libraryDirectory/Hi3Helper.Throttle.lib" "@$libraryDirectory/Hi3Helper.Throttle.link.rsp" /out:client.exe
```

ZeroLib requires only the Windows `kernel32.lib` dependency listed in its response
file. The DotNet archive also includes BFlat's CRT startup object, which registers
runtime initialization before the first call. Its response file forces that object
to be linked and supplies the matching BFlat native runtime libraries and Windows
dependencies. Keep the selected BFlat distribution available at the recorded path
until the final link, and compile a DotNet host with the release DLL CRT (`/MD`).
The host must run normal CRT initialization; a custom entry point that skips CRT
startup cannot initialize this runtime. Link one BFlat full runtime into a host.

Static linking retains the same context ownership and asynchronous completion API.
For ZeroLib, `Shutdown` remains a terminal cleanup operation; a statically linked
instance cannot be restarted by unloading and reloading the library. Full-runtime
`Shutdown` still returns `E_NOTIMPL`.

All builds use the same source list. The script pairs `--stdlib Zero` with the
`ZEROLIB` constant and direct kernel32 imports. Do not define `ZEROLIB` for a
full-.NET runtime build: it selects ZeroLib-specific implementations and lifecycle
behavior. SDK builds and `--stdlib DotNet` leave this constant undefined.

The shared `Core` directory contains runtime-independent integer accounting.
Positions are unsigned 128-bit counters in thousandths of a byte, represented by
two `ulong` fields. This preserves fractional refill and full 64-bit rate, burst,
and request inputs without depending on `decimal` or `UInt128`.

Files in `ZeroLib` are guarded by `ZEROLIB`. The minimal replacements for
`System.Runtime.InteropServices.NativeMemory` and `System.Threading.Lock` use
Windows heap allocation and SRW locking. The lock replacement supplies only the
scoped API used internally: it is a non-reentrant value type backed by stable
native/static storage, rather than the full .NET Lock class. SDK builds use the
actual .NET types. ZeroLib does not need NativeDllMain.

The ZeroLib backend uses one lazily created coordinator thread, one wake event,
and one high-resolution waitable timer. Cancellation callbacks only mark an
operation and wake the coordinator; the coordinator drains callbacks before
releasing each operation. Settings changes wake it immediately. Neither pending
waits nor cancellation callbacks retain the caller's context pointer.

The rate and burst settings are shared; each context accounts for its own byte budget.
A zero rate disables throttling and releases pending waits. A zero burst allows no
initial burst. Negative rates and burst sizes are rejected without changing settings.

The library allocates and initializes contexts through `AllocContext`, and releases
them through `FreeContext`, using the runtime's `NativeMemory` implementation inside
the DLL (the process-heap compatibility implementation for ZeroLib). Clients hold an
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

For ZeroLib, stop issuing library calls and free all contexts before unloading:

```c
int32_t Shutdown(void);
```

`Shutdown` returns `HRESULT_FROM_WIN32(ERROR_BUSY)` while contexts remain allocated.
Otherwise it stops accepting work, cancels pending reservations, drains cancellation
callbacks, joins the coordinator thread, and closes scheduler handles. Success is
the barrier after which `FreeLibrary` may be called. It is idempotent, but the DLL
cannot be restarted after shutdown without unloading and loading it again. Pending
completion events and result storage remain caller-owned and must still be released.

Do not invoke shutdown from DllMain or concurrently with other exported calls.
Completion events alone are not an unload barrier because cleanup code may still
be executing after an event is signaled. Full-.NET builds return `E_NOTIMPL` from
`Shutdown`; unloading their NativeAOT runtime is not supported by this API.

Run the Windows regression checks with:

```powershell
dotnet run --project RegressionTests/RegressionTests.csproj -c Release -f net10.0
dotnet run --project RegressionTests/RegressionTests.csproj -c Release -f net11.0
```

Append the path to a published DLL after `--` to also test its actual exports,
including context allocation and release, rather than only entry points in the
regression executable.

To include ZeroLib shutdown and repeated load/unload checks:

```powershell
dotnet run --project RegressionTests/RegressionTests.csproj -c Release -f net10.0 -- Hi3Helper.Throttle/Build/Zero/Hi3Helper.Throttle.dll --zero
dotnet run --project RegressionTests/RegressionTests.csproj -c Release -f net11.0 -- Hi3Helper.Throttle/Build/Zero/Hi3Helper.Throttle.dll --zero
```

The suite also compares the shared wide-integer arithmetic and delay calculations
against a BigInteger reference model. The `--zero` checks unload the tested DLL;
use that option only with a genuine ZeroLib build.

To test the static archives from an x64 Visual Studio developer PowerShell after
building them, run:

```powershell
./RegressionTests/Test-StaticLibrary.ps1 -Runtime Zero
./RegressionTests/Test-StaticLibrary.ps1 -Runtime DotNet
```

These checks compile and link a C executable directly against each archive, then
exercise context ownership, settings, timed waits, cancellation, and shutdown.
