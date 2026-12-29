[CmdletBinding()]
param([string]$BaseRef, [string]$HeadRef = 'HEAD')
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Versioning.ps1"
function Read-SettingsAt([string]$Ref) {
    $content = & git show "${Ref}:Directory.Build.props"
    if ($LASTEXITCODE -ne 0) { throw "Cannot read version at $Ref." }
    $text = $content -join "`n"
    if ($text -notmatch '<ForgeLineVersionOffset>') { return $null }
    return Read-VersionSettings $text
}
if ($BaseRef -and $BaseRef -notmatch '^0+$') {
    # Compare with the commit the PR started from, so that a moving master never invalidates it.
    $start = "$(& git merge-base $BaseRef $HeadRef)".Trim()
    if ($LASTEXITCODE -ne 0) { throw "No common history of $BaseRef and $HeadRef." }
    $before = Read-SettingsAt $start
    $after = Read-SettingsAt $HeadRef
    # Branches from before this policy have no offset yet.
    if ($before) {
        if (-not $after) { throw 'A PR must not remove the version settings.' }
        Assert-VersionSettingsUnchanged -Base $before -Head $after
    }
}
$current = Get-ProductVersion
if ($env:FORGELINE_BUILD_VERSION) {
    Assert-BuildVersion -Version $env:FORGELINE_BUILD_VERSION -ProductVersion $current
}
Write-Host "Version validated: $current (PATCH is assigned by the merge, no tags)."
