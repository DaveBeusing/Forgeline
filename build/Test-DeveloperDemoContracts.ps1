[CmdletBinding()]
param([string]$PackageArchive)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$fixtureRoot = Join-Path $repository "artifacts/developer-demo-contracts/$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $fixtureRoot -Force | Out-Null
$passed = 0
function Assert-Rejected {
    param([scriptblock]$Action, [string]$Expected)
    $failure = $null
    try { & $Action } catch { $failure = $_.Exception.Message }
    if (-not $failure -or -not $failure.Contains($Expected, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Expected '$Expected'; observed '$failure'."
    }
    $script:passed++
}
function New-Fixture {
    param([string]$Name, [string]$Variant, [string]$Capability)
    $root = Join-Path $fixtureRoot $Name
    New-Item -ItemType Directory -Path $root | Out-Null
    foreach ($assembly in @('Client', 'Game')) {
        $type = 'Fixture' + [Guid]::NewGuid().ToString('N')
        Add-Type -TypeDefinition @"
using System.Reflection;
[assembly: AssemblyMetadata("BuildVariant", "$Variant")]
[assembly: AssemblyMetadata("DeveloperToolsEnabled", "$Capability")]
public sealed class $type { }
"@ -OutputAssembly (Join-Path $root "ForgeLine.$assembly.dll")
    }
    return $root
}

foreach ($name in @('Publish-PreAlpha.ps1', 'Publish-DeveloperDemo.ps1', 'Invoke-PreAlphaPackage.ps1', 'Assert-DeveloperBuild.ps1', 'Assert-PackageOutputPath.ps1')) {
    $tokens = $null; $errors = $null
    [void][Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot $name), [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw "PowerShell syntax failure in $name : $errors" }
}
$public = New-Fixture Public Public false
$developer = New-Fixture Developer Developer true
$contradictory = New-Fixture Contradictory Developer false
& "$PSScriptRoot/Assert-PublicBuild.ps1" -PublishRoot $public
$passed++
& "$PSScriptRoot/Assert-DeveloperBuild.ps1" -PublishRoot $developer
$passed++
Assert-Rejected { & "$PSScriptRoot/Assert-PublicBuild.ps1" -PublishRoot $developer } 'Refusing non-public'
Assert-Rejected { & "$PSScriptRoot/Assert-DeveloperBuild.ps1" -PublishRoot $public } 'Refusing non-developer'
Assert-Rejected { & "$PSScriptRoot/Assert-DeveloperBuild.ps1" -PublishRoot $contradictory } 'Refusing non-developer'
Copy-Item -LiteralPath (Join-Path $public 'ForgeLine.Client.dll') -Destination (Join-Path $developer 'ForgeLine.Extra.dll')
Assert-Rejected { & "$PSScriptRoot/Assert-DeveloperBuild.ps1" -PublishRoot $developer } 'Refusing non-developer'
Assert-Rejected { & "$PSScriptRoot/Assert-DeveloperBuild.ps1" -PublishRoot $fixtureRoot } 'assembly missing'

$previous = $env:ForgeLineEnableDeveloperTools
try {
    $env:ForgeLineEnableDeveloperTools = $null
    Assert-Rejected { & "$PSScriptRoot/Publish-PreAlpha.ps1" -ForgeLineEnableDeveloperTools:$true } 'public publisher refuses'
    $env:ForgeLineEnableDeveloperTools = 'true'
    Assert-Rejected { & "$PSScriptRoot/Publish-PreAlpha.ps1" -ForgeLineEnableDeveloperTools:$false } 'public publisher refuses'
    Assert-Rejected { & "$PSScriptRoot/Publish-DeveloperDemo.ps1" -OutputRoot '../outside-demo' } 'must remain inside repository artifacts'
}
finally { $env:ForgeLineEnableDeveloperTools = $previous }
. "$PSScriptRoot/Versioning.ps1"
$version = if ($env:FORGELINE_BUILD_VERSION) { $env:FORGELINE_BUILD_VERSION } else { "$(Get-ProductVersion)-dev" }
$collision = Join-Path $fixtureRoot 'collision'
New-Item -ItemType Directory -Path $collision | Out-Null
$sentinel = Join-Path $collision "FORGELINE-$version-developer-demo-win-x64.zip"
Set-Content -LiteralPath $sentinel -Value 'preserve existing artifact'
$before = (Get-FileHash -LiteralPath $sentinel -Algorithm SHA256).Hash
Assert-Rejected { & "$PSScriptRoot/Publish-DeveloperDemo.ps1" -OutputRoot $collision } 'Artifact already exists'
if ((Get-FileHash -LiteralPath $sentinel -Algorithm SHA256).Hash -cne $before) { throw 'Existing artifact was overwritten.' }
$target = Join-Path $fixtureRoot 'preserved-target'
New-Item -ItemType Directory -Path $target | Out-Null
$targetSentinel = Join-Path $target 'keep.txt'
Set-Content -LiteralPath $targetSentinel -Value 'must survive redirected output checks'
$targetHash = (Get-FileHash -LiteralPath $targetSentinel -Algorithm SHA256).Hash
foreach ($child in @('win-x64', 'reproducibility')) {
    $redirected = Join-Path $fixtureRoot "redirected-$child"
    New-Item -ItemType Directory -Path $redirected | Out-Null
    $junction = Join-Path $redirected $child
    New-Item -ItemType Junction -Path $junction -Target $target | Out-Null
    Assert-Rejected { & "$PSScriptRoot/Assert-PackageOutputPath.ps1" -Path (Join-Path $junction 'publish') } 'reparse point'
}
if ((Get-FileHash -LiteralPath $targetSentinel -Algorithm SHA256).Hash -cne $targetHash) { throw 'Redirected output target changed.' }
Write-Host "Developer demo contracts: $passed passed. Synthetic assemblies only; no playable package was generated."

if ($PackageArchive) {
    $archive = [IO.Path]::GetFullPath($PackageArchive, $repository)
    $expectedHash = (Get-Content -LiteralPath "$archive.sha256" -Raw).Split(' ')[0]
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ine $expectedHash) {
        throw 'Demo ZIP checksum differs from its sidecar.'
    }
    $extracted = Join-Path $fixtureRoot 'extracted'
    Expand-Archive -LiteralPath $archive -DestinationPath $extracted
    & "$PSScriptRoot/Assert-DeveloperBuild.ps1" -PublishRoot $extracted
    Assert-Rejected { & "$PSScriptRoot/Assert-PublicBuild.ps1" -PublishRoot $extracted } 'Refusing non-public'
    $provenance = Get-Content -LiteralPath (Join-Path $extracted 'build-provenance.json') -Raw | ConvertFrom-Json
    $sidecar = Get-Content -LiteralPath "$archive.provenance.json" -Raw | ConvertFrom-Json
    if ($provenance.buildVariant -cne 'Developer' -or $provenance.developerToolsEnabled -cne $true -or
        $sidecar.sourceRevision -cne $provenance.sourceRevision -or
        $sidecar.buildVariant -cne 'Developer' -or $sidecar.developerToolsEnabled -cne $true) {
        throw 'Demo archive provenance is inconsistent.'
    }
    $listed = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($line in Get-Content -LiteralPath (Join-Path $extracted 'manifest.sha256')) {
        if ($line -notmatch '^([a-f0-9]{64})  (.+)$') { throw 'Malformed package checksum record.' }
        $hash = $Matches[1]; $relative = $Matches[2]
        $file = [IO.Path]::GetFullPath($relative, $extracted)
        if (-not $file.StartsWith($extracted + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
            -not $listed.Add($relative) -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ine $hash) {
            throw "Invalid, duplicate or changed package file: $relative"
        }
    }
    $actual = @(Get-ChildItem -LiteralPath $extracted -Recurse -File | Where-Object Name -ne 'manifest.sha256')
    if ($actual.Count -ne $listed.Count) { throw 'Demo includes files absent from its checksum manifest.' }
    foreach ($required in @('ForgeLine.Client.exe', 'README.md', 'RuntimeNotices.md', 'PreAlphaVerificationChecklist.md',
        'assets/runtime/manifest.json', 'maps/central-divide.flmap.json', 'maps/split-basin.flmap.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $extracted $required) -PathType Leaf)) {
            throw "Demo package file missing: $required"
        }
    }
    $previousAssets = $env:FORGELINE_RUNTIME_ASSETS
    try {
        $env:FORGELINE_RUNTIME_ASSETS = Join-Path $extracted 'assets/runtime'
        Push-Location $extracted
        try {
            & (Join-Path $extracted 'ForgeLine.Client.exe') --smoke-test
            if ($LASTEXITCODE -ne 0) { throw "Extracted Developer demo smoke failed ($LASTEXITCODE)." }
        }
        finally { Pop-Location }
    }
    finally { $env:FORGELINE_RUNTIME_ASSETS = $previousAssets }
    Write-Host 'Actual demo ZIP checksums, content, variant, provenance and extracted native smoke passed. Menu interaction not exercised.'
}
