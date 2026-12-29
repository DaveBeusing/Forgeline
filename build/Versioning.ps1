Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
function Read-VersionSettings {
    param([string]$Content = (Get-Content "$PSScriptRoot/../Directory.Build.props" -Raw))
    [xml]$xml = $Content
    $values = [ordered]@{}
    foreach ($name in 'Major', 'Minor', 'Patch', 'Offset') {
        $nodes = @($xml.SelectNodes("/Project/PropertyGroup/ForgeLineVersion$name"))
        $number = if ($name -eq 'Offset') { '^-?(0|[1-9][0-9]*)$' } else { '^(0|[1-9][0-9]*)$' }
        if ($nodes.Count -ne 1 -or $nodes[0].InnerText -notmatch $number) { throw "Expected one canonical numeric ForgeLineVersion$name." }
        if ([long]$nodes[0].InnerText -gt 65534) { throw "ForgeLineVersion$name exceeds .NET metadata limits." }
        $values[$name] = [long]$nodes[0].InnerText
    }
    return $values
}
function Invoke-VersionGit {
    param([string]$Repository, [string[]]$Arguments)
    $output = & git -C $Repository @Arguments
    if ($LASTEXITCODE -ne 0) { throw "git $Arguments failed." }
    return "$output".Trim()
}
# PATCH counts the integrations on master. A commit that is not integrated yet gets the next number.
function Get-ProductVersion {
    param([string]$Ref = 'HEAD', [string]$Repository = "$PSScriptRoot/..")
    $settings = Read-VersionSettings (Get-Content "$Repository/Directory.Build.props" -Raw)
    if ((Invoke-VersionGit $Repository @('rev-parse', '--is-shallow-repository')) -ne 'false') {
        Write-Warning 'Shallow clone: the product version falls back to the tracked PATCH.'
        return "$($settings.Major).$($settings.Minor).$($settings.Patch)"
    }
    $mainline = 'refs/remotes/origin/master'
    & git -C $Repository show-ref --verify --quiet $mainline
    if ($LASTEXITCODE -ne 0) { $mainline = $Ref }
    $commit = Invoke-VersionGit $Repository @('rev-parse', "$Ref^{commit}")
    $total = [long](Invoke-VersionGit $Repository @('rev-list', '--first-parent', '--count', $mainline))
    $later = [long](Invoke-VersionGit $Repository @('rev-list', '--first-parent', '--count', $mainline, '--not', $Ref))
    $integrated = Invoke-VersionGit $Repository @('rev-list', '--first-parent', '--max-count=1', "--skip=$later", $mainline)
    $patch = $total - $later + $settings.Offset + [int]($integrated -ne $commit)
    if ($patch -lt 0 -or $patch -gt 65534) { throw 'PATCH exceeds .NET metadata limits; select a new MAJOR/MINOR boundary explicitly.' }
    return "$($settings.Major).$($settings.Minor).$patch"
}
function Assert-BuildVersion {
    param([string]$Version, [string]$ProductVersion = (Get-ProductVersion))
    $prefix = [regex]::Escape($ProductVersion)
    if ($Version -notmatch "^$prefix(?:-(?:dev|preview\.[1-9][0-9]*|rc\.[1-9][0-9]*|pr\.[1-9][0-9]*\.[1-9][0-9]*\.[1-9][0-9]*))?$") { throw "Invalid build version '$Version' for $ProductVersion." }
}
# The tracked PATCH may differ: it is only the stand-in for sources without history.
function Assert-VersionSettingsUnchanged {
    param([Collections.IDictionary]$Base, [Collections.IDictionary]$Head)
    foreach ($name in 'Major', 'Minor', 'Offset') {
        if ($Base[$name] -ne $Head[$name]) { throw "A PR must not change ForgeLineVersion$name ($($Base[$name]) to $($Head[$name])). Master assigns PATCH at the merge; see docs/ReleaseVersioning.md." }
    }
}
