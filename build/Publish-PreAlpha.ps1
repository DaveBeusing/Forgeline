param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$OutputRoot = "artifacts/prealpha",
    [switch]$VerifyReproducible,
    [bool]$ForgeLineEnableDeveloperTools = $false,
    [string]$RuntimeAssetRoot
)

$ErrorActionPreference = "Stop"
if ($ForgeLineEnableDeveloperTools -or
    ($env:ForgeLineEnableDeveloperTools -and $env:ForgeLineEnableDeveloperTools -ine 'false')) {
    throw 'The public publisher refuses developer-tools configuration. Use separate internal distribution.'
}

& "$PSScriptRoot/Invoke-PreAlphaPackage.ps1" -BuildVariant Public -Configuration $Configuration `
    -OutputRoot $OutputRoot -VerifyReproducible:$VerifyReproducible -RuntimeAssetRoot $RuntimeAssetRoot
