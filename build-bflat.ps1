param(
    [ValidateSet('DotNet', 'Zero')]
    [string] $Runtime = 'Zero',

    [ValidateSet('Shared', 'Static')]
    [string] $LibraryType = 'Shared',

    [string] $CompilerPath = (Join-Path $PSScriptRoot 'Hi3Helper.Throttle/bflat10/bflat.exe'),

    [string] $OutputDirectory,

    [ValidateSet('x64', 'x86', 'arm64')]
    [string] $Architecture = 'x64'
)

$ErrorActionPreference = 'Stop'

if ($Architecture -eq 'x86' -and $Runtime -eq 'DotNet') {
    throw 'The bundled BFlat full .NET runtime does not support Windows x86. Use -Runtime Zero.'
}

if (!$OutputDirectory) {
    $OutputDirectory = Join-Path $PSScriptRoot "Hi3Helper.Throttle/Build/$Runtime"

    if ($Architecture -ne 'x64') {
        $OutputDirectory = Join-Path $OutputDirectory $Architecture
    }

    if ($LibraryType -eq 'Static') {
        $OutputDirectory = Join-Path $OutputDirectory 'Static'
    }
}

$compiler = Get-Command -Name $CompilerPath -CommandType Application -ErrorAction Stop |
    Select-Object -First 1
$compilerDirectory = Split-Path -Parent $compiler.Source

if ($LibraryType -eq 'Static') {
    $archiver = Join-Path $compilerDirectory 'bin/lld.exe'

    if (!(Test-Path -LiteralPath $archiver -PathType Leaf)) {
        throw "BFlat's bundled archiver was not found: $archiver"
    }
}

$sourceRoot = Join-Path $PSScriptRoot 'Hi3Helper.Throttle'
$sources = @(Get-ChildItem (Join-Path $sourceRoot '*.cs'),
    (Join-Path $sourceRoot 'Core/*.cs'),
    (Join-Path $sourceRoot 'Delays/*.cs'),
    (Join-Path $sourceRoot 'ZeroLib/*.cs') |
    Select-Object -ExpandProperty FullName)

$null = New-Item -ItemType Directory -Path $OutputDirectory -Force
$outputName = if ($LibraryType -eq 'Static') { 'Hi3Helper.Throttle.lib' } else { 'Hi3Helper.Throttle.dll' }
$output = Join-Path (Resolve-Path -LiteralPath $OutputDirectory) $outputName

$buildArguments = @(
    '--target', 'Shared',
    '--stdlib', $Runtime,
    '--os', 'windows',
    '--arch', $Architecture,
    '-Os',
    '--no-debug-info',
    '-o', $output
)

if ($Runtime -eq 'Zero') {
    # Resolve GetLastError and all other kernel32 calls through the import table,
    # without lazy import resolution changing the calling thread's last error.
    $buildArguments += @('-d', 'ZEROLIB', '-i', 'kernel32.dll')

    if ($Architecture -eq 'x86') {
        $buildArguments += @('-d', 'X86')
    }

    # ZeroLib needs no C runtime startup. Its static fields are preinitialized.
    $buildArguments += @('--libc', 'none')

    if ($LibraryType -eq 'Shared') {
        $buildArguments += @('--ldflags', '/noentry')
    }
}

if ($LibraryType -eq 'Static') {
    # Shared roots the same unmanaged entry points. -c stops before DLL linking.
    $buildArguments += '-c'
}

& $compiler.Source build @sources @buildArguments

if ($LASTEXITCODE -ne 0) {
    throw "BFlat $Runtime build failed with exit code $LASTEXITCODE."
}

if ($LibraryType -eq 'Static') {
    $archiveInputs = @([System.IO.Path]::ChangeExtension($output, '.obj'))
    $linkArguments = @('kernel32.lib')

    if ($Runtime -eq 'Zero') {
        $privateObject = [System.IO.Path]::ChangeExtension($output, '.isolated.obj')

        & (Join-Path $PSScriptRoot 'build/Protect-ZeroLibSymbols.ps1') `
            -ObjectPath $archiveInputs[0] `
            -ExportsPath ([System.IO.Path]::ChangeExtension($output, '.def')) `
            -OutputPath $privateObject `
            -Architecture $Architecture

        $archiveInputs = @($privateObject)

        if ($Architecture -ne 'x64') {
            $nativeObject = Join-Path $compilerDirectory "lib/windows/$Architecture/zerolibnative.obj"
            $privateNativeObject = [System.IO.Path]::ChangeExtension($output, '.runtime.obj')

            & (Join-Path $PSScriptRoot 'build/Protect-ZeroLibSymbols.ps1') `
                -ObjectPath $nativeObject `
                -ExportsPath ([System.IO.Path]::ChangeExtension($output, '.def')) `
                -OutputPath $privateNativeObject `
                -Architecture $Architecture `
                -AllowMissingExports `
                -NoExceptionHandlers:($Architecture -eq 'x86')

            $archiveInputs += $privateNativeObject
        }
    }

    if ($Runtime -eq 'DotNet') {
        $nativeLibraryDirectory = Join-Path $compilerDirectory "lib/windows/$Architecture"
        $archiveInputs += Join-Path $nativeLibraryDirectory 'bootstrapperdll.obj'

        # The bootstrapper registers lazy runtime initialization through the CRT.
        # Force its archive member into the host even if no symbol references it.
        $runtimeLibraries = @(
            'Runtime.WorkstationGC.lib',
            'System.IO.Compression.Native.Aot.lib',
            'System.Globalization.Native.Aot.lib',
            'aotminipal.lib',
            'zlibstatic.lib',
            'brotlicommon.lib',
            'brotlienc.lib',
            'brotlidec.lib',
            'standalonegc-disabled.lib'
        )

        if ($Architecture -eq 'x64') {
            $runtimeLibraries += 'Runtime.VxsortDisabled.lib'
        }

        # Use bundled runtime objects, but let the native host toolchain supply
        # Windows and CRT libraries. BFlat's versions can shadow or conflict with them.
        $linkArguments = @('/include:__modules_a') + @($runtimeLibraries | ForEach-Object {
            $path = Join-Path $nativeLibraryDirectory $_
            "`"$path`""
        }) + @(
            'advapi32.lib',
            'bcrypt.lib',
            'crypt32.lib',
            'iphlpapi.lib',
            'kernel32.lib',
            'mswsock.lib',
            'ncrypt.lib',
            'normaliz.lib',
            'ntdll.lib',
            'ole32.lib',
            'oleaut32.lib',
            'user32.lib',
            'version.lib',
            'ws2_32.lib',
            'shell32.lib',
            'Secur32.Lib',
            '/nodefaultlib:libcmt.lib',
            '/nodefaultlib:libcpmt.lib',
            '/nodefaultlib:oldnames.lib',
            '/nodefaultlib:uuid.lib'
        )
    }

    & $archiver -flavor link /lib "/machine:$Architecture" "/out:$output" @archiveInputs

    if ($LASTEXITCODE -ne 0) {
        throw "BFlat $Runtime archiving failed with exit code $LASTEXITCODE."
    }

    $responseFile = [System.IO.Path]::ChangeExtension($output, '.link.rsp')
    $encoding = [System.Text.UTF8Encoding]::new($true)
    [System.IO.File]::WriteAllLines($responseFile, $linkArguments, $encoding)
}

Write-Output $output
