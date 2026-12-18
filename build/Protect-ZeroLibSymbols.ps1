param(
    [Parameter(Mandatory)]
    [string] $ObjectPath,

    [Parameter(Mandatory)]
    [string] $ExportsPath,

    [Parameter(Mandatory)]
    [string] $OutputPath,

    [ValidateSet('x64', 'x86', 'arm64')]
    [string] $Architecture = 'x64',

    [switch] $AllowMissingExports,

    [switch] $NoExceptionHandlers
)

$ErrorActionPreference = 'Stop'

# BFlat's bundled LLVM 9 objcopy cannot rename COFF symbols. Preserve symbol
# indices and relocations, and append private names to the COFF string table.
$bytes = [System.IO.File]::ReadAllBytes($ObjectPath)
$encoding = [System.Text.Encoding]::UTF8
$prefix = 'Hi3Helper_Throttle_Zero_'
$exports = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)

foreach ($line in [System.IO.File]::ReadAllLines($ExportsPath)) {
    $name = $line.Trim()

    if ($name -ne '' -and $name -ne 'EXPORTS') {
        if ($name -notmatch '^[A-Za-z_][A-Za-z0-9_]*$') {
            throw "Unsupported export declaration: $name"
        }

        $null = $exports.Add($name)
    }
}

if ($exports.Count -eq 0 -or $bytes.Length -lt 20) {
    throw 'Expected a COFF object and a non-empty export list.'
}

$bigObject = [System.BitConverter]::ToUInt16($bytes, 0) -eq 0 -and
    [System.BitConverter]::ToUInt16($bytes, 2) -eq 0xFFFF

if ($bigObject) {
    if ($bytes.Length -lt 56 -or [System.BitConverter]::ToUInt16($bytes, 4) -lt 2) {
        throw 'Unsupported COFF bigobj header.'
    }

    $machine       = [System.BitConverter]::ToUInt16($bytes, 6)
    $sectionCount  = [System.BitConverter]::ToUInt32($bytes, 44)
    $symbolOffset  = [System.BitConverter]::ToUInt32($bytes, 48)
    $symbolCount   = [System.BitConverter]::ToUInt32($bytes, 52)
    $headerSize    = 56
    $symbolSize    = 20
    $storageOffset = 18
}
else {
    $machine       = [System.BitConverter]::ToUInt16($bytes, 0)
    $sectionCount  = [System.BitConverter]::ToUInt16($bytes, 2)
    $symbolOffset  = [System.BitConverter]::ToUInt32($bytes, 8)
    $symbolCount   = [System.BitConverter]::ToUInt32($bytes, 12)
    $headerSize    = 20
    $symbolSize    = 18
    $storageOffset = 16

    if ([System.BitConverter]::ToUInt16($bytes, 16) -ne 0) {
        throw 'Expected a COFF object without an optional image header.'
    }
}

$stringOffset = [long]$symbolOffset + [long]$symbolCount * $symbolSize

$expectedMachine = @{ x64 = 0x8664; x86 = 0x14C; arm64 = 0xAA64 }[$Architecture]

if ($NoExceptionHandlers -and $Architecture -ne 'x86') {
    throw 'The SafeSEH marker is only applicable to x86 objects.'
}

if ($machine -ne $expectedMachine -or $symbolOffset -lt $headerSize + [long]$sectionCount * 40 -or
    $stringOffset + 4 -gt $bytes.Length) {
    throw "Invalid or unsupported Windows $Architecture COFF object."
}

$stringSize = [System.BitConverter]::ToUInt32($bytes, [int]$stringOffset)

if ($stringSize -lt 4 -or $stringOffset + $stringSize -ne $bytes.Length) {
    throw 'Expected the COFF string table at the end of the object.'
}

function Read-CoffString([int] $offset) {
    if ($offset -lt 4 -or $offset -ge $stringSize) {
        throw 'Invalid COFF string offset.'
    }

    $start = [int]$stringOffset + $offset
    $end = $start

    while ($end -lt $bytes.Length -and $bytes[$end] -ne 0) {
        $end++
    }

    if ($end -eq $bytes.Length) {
        throw 'Unterminated COFF string.'
    }

    return $encoding.GetString($bytes, $start, $end - $start)
}

# Keep ZeroLib outside the host's module enumeration and managed code range.
# It has its own runtime helpers and does not use the host's GC/type manager.
for ($index = 0; $index -lt $sectionCount; $index++) {
    $offset = $headerSize + $index * 40
    $name = $encoding.GetString($bytes, $offset, 8).TrimEnd([char]0)

    if ($name.StartsWith('/')) {
        $name = Read-CoffString ([int]$name.Substring(1))
    }

    if ($NoExceptionHandlers -and $name -eq '.sxdata') {
        throw 'The supplied object declares exception handlers.'
    }

    $replacement = if ($name.StartsWith('.modules')) {
        '.zmods$I'
    }
    elseif ($name.StartsWith('.managedcode')) {
        '.text$ZT'
    }
    else {
        $null
    }

    if ($replacement) {
        [System.Array]::Copy($encoding.GetBytes($replacement), 0, $bytes, $offset, 8)
    }
}

$strings = [System.IO.MemoryStream]::new()
$foundExports = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
$markedNoHandlers = $false

try {
    $strings.Write($bytes, [int]$stringOffset, [int]$stringSize)

    for ($index = 0; $index -lt $symbolCount;) {
        $offset = [int]($symbolOffset + $index * $symbolSize)
        $section = if ($bigObject) {
            [System.BitConverter]::ToInt32($bytes, $offset + 12)
        }
        else {
            [System.BitConverter]::ToInt16($bytes, $offset + 12)
        }

        $name = if ([System.BitConverter]::ToUInt32($bytes, $offset) -eq 0) {
            Read-CoffString ([System.BitConverter]::ToInt32($bytes, $offset + 4))
        }
        else {
            $encoding.GetString($bytes, $offset, 8).TrimEnd([char]0)
        }

        # The bundled x86 assembly routines are leaf helpers and register no SEH
        # handlers. Preserve their feature bits while marking SafeSEH compatibility.
        if ($NoExceptionHandlers -and $section -eq -1 -and
            $name -eq '@feat.00') {
            $features = [System.BitConverter]::ToUInt32($bytes, $offset + 8) -bor 1
            [System.Array]::Copy([System.BitConverter]::GetBytes([uint32]$features), 0, $bytes, $offset + 8, 4)
            $markedNoHandlers = $true
        }

        if ($bytes[$offset + $storageOffset] -eq 2) {
            $exportName = if ($Architecture -eq 'x86' -and $name.StartsWith('_')) {
                $name.Substring(1)
            }
            else {
                $name
            }

            if ($section -ne 0 -and $exports.Contains($exportName)) {
                $null = $foundExports.Add($exportName)
            }
            elseif ($section -ne 0 -or $name -match '^_?Rhp') {
                # Native ZeroLib helpers live in a second object on x86/ARM64.
                # Rename their references too, while leaving Windows imports alone.
                $newOffset = [uint32]$strings.Position
                $newName = $encoding.GetBytes($prefix + $name + [char]0)
                $strings.Write($newName, 0, $newName.Length)

                [System.Array]::Clear($bytes, $offset, 4)
                [System.Array]::Copy([System.BitConverter]::GetBytes($newOffset), 0, $bytes, $offset + 4, 4)
            }
        }

        $index += 1 + $bytes[$offset + $storageOffset + 1]
    }

    if (!$AllowMissingExports -and !$exports.SetEquals($foundExports)) {
        throw 'Not all public exports were found in the COFF object.'
    }

    if ($NoExceptionHandlers -and !$markedNoHandlers) {
        throw 'The x86 object does not provide the expected feature marker.'
    }

    $newStrings = $strings.ToArray()
    [System.Array]::Copy([System.BitConverter]::GetBytes([uint32]$newStrings.Length), 0, $newStrings, 0, 4)
    $output = [System.IO.File]::Create($OutputPath)

    try {
        $output.Write($bytes, 0, [int]$stringOffset)
        $output.Write($newStrings, 0, $newStrings.Length)
    }
    finally {
        $output.Dispose()
    }
}
finally {
    $strings.Dispose()
}
