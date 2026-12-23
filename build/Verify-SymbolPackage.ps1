param(
    [Parameter(Mandatory)][string]$PublishDirectory,
    [Parameter(Mandatory)][ValidateSet('win-x64','win-arm64','linux-x64','linux-arm64','osx-x64','osx-arm64')][string]$Rid,
    [switch]$RunConverter
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $PublishDirectory).Path
$extension = if ($Rid.StartsWith('win-')) { '.exe' } else { '' }
$multi = Test-Path -LiteralPath (Join-Path $root 'UniversalHost.dll')
foreach ($legacy in 'project-converter','project-tools','dependencies','symbol-tools') {
    if (Test-Path -LiteralPath (Join-Path $root $legacy)) { throw "Obsolete directory: $legacy" }
}
function Test-AppHostArchitecture([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $reader = [IO.BinaryReader]::new($stream)
    try {
        $x64 = $Rid.EndsWith('x64')
        if ($Rid.StartsWith('win-')) {
            if ($reader.ReadUInt16() -ne 0x5a4d) { throw "Invalid MZ header: $Path" }
            $stream.Position = 0x3c
            $stream.Position = $reader.ReadUInt32()
            if ($reader.ReadUInt32() -ne 0x4550) { throw "Invalid PE header: $Path" }
            $expected = if ($x64) { 0x8664 } else { 0xaa64 }
            $machine = $reader.ReadUInt16()
        } elseif ($Rid.StartsWith('linux-')) {
            if ($reader.ReadUInt32() -ne 0x464c457f -or $reader.ReadUInt16() -ne 0x0102) { throw "Invalid ELF64 header: $Path" }
            $stream.Position = 18
            $expected = if ($x64) { 62 } else { 183 }
            $machine = $reader.ReadUInt16()
        } else {
            if ($reader.ReadUInt32() -ne 0xfeedfacfu) { throw "Invalid Mach-O header: $Path" }
            $expected = if ($x64) { 0x01000007 } else { 0x0100000c }
            $machine = $reader.ReadUInt32()
        }
        if ($machine -ne $expected) { throw "Architecture mismatch for $Rid in $Path" }
    } finally { $reader.Dispose() }
}
foreach ($app in 'UniversalHost', 'UniversalHost.Agent', 'UniversalHost.ProjectConverter') {
    $path = Join-Path $root "$app$extension"
    Test-AppHostArchitecture $path
    if (!$IsWindows -and !$extension -and ([IO.File]::GetUnixFileMode($path) -band [IO.UnixFileMode]::UserExecute) -eq 0) {
        throw "Missing executable permission: $path"
    }
    foreach ($suffix in '.dll', '.deps.json', '.runtimeconfig.json') {
        if ((Test-Path -LiteralPath (Join-Path $root "$app$suffix")) -ne $multi) { throw "Inconsistent publish mode: $app$suffix" }
    }
}
if ((Test-Path -LiteralPath (Join-Path $root 'UniversalHost.Symbols.dll')) -ne $multi) { throw 'Invalid shared symbols assembly layout' }
if ($RunConverter) {
    $arch = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant()
    $osName = if ($IsWindows) { 'win' } elseif ($IsLinux) { 'linux' } elseif ($IsMacOS) { 'osx' } else { 'unknown' }
    if ("$osName-$arch" -ne $Rid) { throw 'Cannot run converter on a different host RID' }
    $version = & (Join-Path $root "UniversalHost.ProjectConverter$extension") --version
    if ($LASTEXITCODE -ne 0 -or ($version | ConvertFrom-Json).FormatVersion -lt 1) { throw 'Converter startup/version contract failed' }
}
Write-Output "$Rid apphost architecture and package layout verified"
