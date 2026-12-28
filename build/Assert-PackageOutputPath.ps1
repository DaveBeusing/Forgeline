[CmdletBinding()]
param([Parameter(Mandatory)][string]$Path)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$absolute = [IO.Path]::GetFullPath($Path, $repository)
$artifacts = [IO.Path]::GetFullPath('artifacts', $repository)
$prefix = $artifacts + [IO.Path]::DirectorySeparatorChar
if (-not ($absolute + [IO.Path]::DirectorySeparatorChar).StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Package output must remain inside repository artifacts.'
}
# GetFullPath normalizes spelling; it does not resolve junctions. Inspect every
# existing ancestor of the actual destination before recursive cleanup or writes.
$ancestor = $absolute
while ($ancestor.Length -ge $artifacts.Length) {
    if (Test-Path -LiteralPath $ancestor) {
        $item = Get-Item -LiteralPath $ancestor -Force
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Package output cannot traverse a reparse point: $ancestor"
        }
    }
    $ancestor = Split-Path -Parent $ancestor
}
