
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Versioning.ps1"
function Assert-Equal($Expected, $Actual) { if ($Expected -ne $Actual) { throw "Expected '$Expected', received '$Actual'." } }
function Assert-Rejected([scriptblock]$Action) {
    $rejected = $false
    try { & $Action } catch { $rejected = $true }
    if (-not $rejected) { throw 'Expected validation to reject invalid input.' }
}
function New-Settings([string]$Major = '0', [string]$Minor = '1', [string]$Patch = '337', [string]$Offset = '7') {
    "<Project><PropertyGroup><ForgeLineVersionMajor>$Major</ForgeLineVersionMajor><ForgeLineVersionMinor>$Minor</ForgeLineVersionMinor><ForgeLineVersionPatch>$Patch</ForgeLineVersionPatch><ForgeLineVersionOffset>$Offset</ForgeLineVersionOffset></PropertyGroup></Project>"
}
$product = Get-ProductVersion
foreach ($version in @($product, "$product-dev", "$product-preview.1", "$product-rc.42", "$product-pr.1.1234.2")) {
    Assert-BuildVersion -Version $version
}
foreach ($suffix in @('preview.0', 'preview.01', 'rc.-1', 'preview', 'pr.1.2', 'preview.1+spoof')) {
    Assert-Rejected { Assert-BuildVersion -Version "$product-$suffix" }
}
$settings = Read-VersionSettings (New-Settings)
Assert-Equal 337 $settings.Patch
Assert-Equal (-7) (Read-VersionSettings (New-Settings -Offset '-7')).Offset
Assert-Rejected { Read-VersionSettings (New-Settings -Patch '65535') }
Assert-Rejected { Read-VersionSettings (New-Settings -Patch '01') }
Assert-Rejected { Read-VersionSettings (New-Settings -Offset 'x') }
Assert-Rejected { Read-VersionSettings '<Project><PropertyGroup /></Project>' }
Assert-VersionSettingsUnchanged -Base $settings -Head $settings
# Branches prepared under the former policy still carry their own PATCH.
Assert-VersionSettingsUnchanged -Base $settings -Head (Read-VersionSettings (New-Settings -Patch '338'))
Assert-Rejected { Assert-VersionSettingsUnchanged -Base $settings -Head (Read-VersionSettings (New-Settings -Offset '8')) }
Assert-Rejected { Assert-VersionSettingsUnchanged -Base $settings -Head (Read-VersionSettings (New-Settings -Minor '2')) }
Assert-Rejected { Assert-VersionSettingsUnchanged -Base $settings -Head (Read-VersionSettings (New-Settings -Major '1')) }
Write-Host 'Version grammar, settings and numeric metadata limits passed.'
