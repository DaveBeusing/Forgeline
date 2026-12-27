param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$OutputRoot = "artifacts/developer-demo",
    [switch]$VerifyReproducible,
    [string]$RuntimeAssetRoot
)

$ErrorActionPreference = 'Stop'
# This explicit entry point selects the compiled Developer capability, never a runtime override.
& "$PSScriptRoot/Invoke-PreAlphaPackage.ps1" -BuildVariant Developer -Configuration $Configuration `
    -OutputRoot $OutputRoot -VerifyReproducible:$VerifyReproducible -RuntimeAssetRoot $RuntimeAssetRoot
