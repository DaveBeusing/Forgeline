#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputRoot,
    [Parameter(Mandatory)][string]$PythonPath,
    [string]$IntactBaseline = 'a0396cdfc03361e0c17be1e05f37cd35116fb77f',
    [ValidateRange(1, 100000)][int]$ExpectedMeshes = 798,
    [ValidateRange(1, 10000)][int]$ExpectedModels = 58,
    [switch]$PublishSource
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath('..', $PSScriptRoot)
$output = [IO.Path]::GetFullPath($OutputRoot, $repository)
$artifactPrefix = [IO.Path]::GetFullPath('artifacts', $repository).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $output.StartsWith($artifactPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Use a fresh output directory inside repository artifacts.' }
if (Test-Path -LiteralPath $output) { throw 'Qualification requires a fresh output directory.' }
if (-not (Test-Path -LiteralPath $PythonPath -PathType Leaf)) { throw 'Supply the existing NumPy/Pillow Python executable.' }
if (@(git -C $repository status --porcelain=v1).Count -ne 0 -or $LASTEXITCODE -ne 0) { throw 'Commit the source first; qualification requires a clean input tree.' }
$head = git -C $repository rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the input source.' }
New-Item -ItemType Directory -Path $output | Out-Null
$meshRoot = Join-Path $repository 'assets/source/world/meshes/settlement'
$damageRoot = Join-Path $meshRoot 'damage'
$intactPaths = @('assets/source/world/meshes/settlement', 'assets/source/world/textures/settlement',
    'assets/source/world/materials/common/settlement.asset.json', 'assets/source/world/materials/common/settlement.material.json')
$status = [ordered]@{ sourceCommit = "$head"; sourceCleanBefore = $true; intactBaseline = $IntactBaseline; status = 'running'; phase = 'inventory';
    startedUtc = (Get-Date).ToUniversalTime().ToString('o'); generatedMeshesPerRun = 0; publishedSource = $false;
    runtimeCompilation = 'not run'; nativeCapture = 'not run'; performance = 'not run' }
function Write-Record([string]$Name, [object]$Value) {
    $Value | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $output $Name) -Encoding utf8NoBOM
}
function Get-Inventory([string]$Root) {
    @(Get-ChildItem -LiteralPath $Root -File -Recurse | Sort-Object FullName | ForEach-Object {
        [pscustomobject]@{ path = [IO.Path]::GetRelativePath($Root, $_.FullName).Replace('\', '/'); bytes = $_.Length;
            sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
    })
}
function Get-IntactInventory {
    $files = @(Get-ChildItem -LiteralPath $meshRoot -File)
    $files += @(Get-ChildItem -LiteralPath (Join-Path $repository $intactPaths[1]) -File -Recurse)
    $files += Get-Item -LiteralPath (Join-Path $repository $intactPaths[2])
    $files += Get-Item -LiteralPath (Join-Path $repository $intactPaths[3])
    @($files | Sort-Object FullName | ForEach-Object { [pscustomobject]@{
        path = [IO.Path]::GetRelativePath($repository, $_.FullName).Replace('\', '/');
        sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() } })
}
function Assert-SameInventory([object[]]$Before, [object[]]$After, [string]$Contract) {
    $left = @($Before | ForEach-Object { $_.path + ':' + $_.sha256 })
    $right = @($After | ForEach-Object { $_.path + ':' + $_.sha256 })
    if (@(Compare-Object -ReferenceObject $left -DifferenceObject $right).Count -ne 0) { throw "$Contract failed; inventories differ." }
}
function Invoke-Python([string]$Phase, [string[]]$Arguments) {
    $status.phase = $Phase; Write-Record 'status.json' $status
    & $PythonPath -I -B @Arguments *> (Join-Path $output ($Phase + '.log'))
    if ($LASTEXITCODE -ne 0) { throw "Python phase $Phase failed ($LASTEXITCODE); inspect its retained log." }
}
try {
    $intactBefore = @(Get-IntactInventory); Write-Record 'intact-before.json' $intactBefore
    $archive = Join-Path $output 'intact-baseline.zip'
    git -C $repository archive --format=zip --output=$archive $IntactBaseline -- @intactPaths
    if ($LASTEXITCODE -ne 0) { throw 'Cannot read the independent committed intact baseline.' }
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        # Git may convert JSON line endings on checkout. Compare committed binary exports independently;
        # the complete original inventory, including JSON, is still compared byte-for-byte before/after.
        $baseline = @($zip.Entries | Where-Object { $_.Name.Length -gt 0 -and $_.FullName -notlike '*/damage/*' -and $_.FullName -notlike '*.json' } | Sort-Object FullName | ForEach-Object {
            $stream = $_.Open()
            try { [pscustomobject]@{ path = $_.FullName; sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() } }
            finally { $stream.Dispose() }
        })
    }
    finally { $zip.Dispose() }
    Write-Record 'intact-committed-baseline.json' $baseline
    Assert-SameInventory $baseline @($intactBefore | Where-Object { $_.path -notlike '*.json' }) 'Independent committed intact binary baseline'
    $status.independentBaselineScope = 'All original GLBs (including LOD1/2) and binary textures; original JSON/manifests/materials are byte-compared before/after and remain Git-clean.'
    Invoke-Python 'versions' @('-c', 'import json,sys,numpy,PIL; print(json.dumps(dict(python=sys.version.split()[0],numpy=numpy.__version__,pillow=PIL.__version__)))')
    $status.python = Get-Content -LiteralPath (Join-Path $output 'versions.log') -Raw | ConvertFrom-Json
    $status.pythonExecutableSha256 = (Get-FileHash -LiteralPath $PythonPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $authoring = Join-Path $repository 'build/settlement'
    $unitCode = 'import runpy,sys; folder=sys.argv[1]; sys.path.insert(0,folder); sys.argv=[folder+"/test_damage.py"]; runpy.run_path(sys.argv[0],run_name="__main__")'
    Invoke-Python 'geometry-contracts' @('-c', $unitCode, $authoring)
    $exportCode = 'import runpy,sys; folder=sys.argv[1]; script=sys.argv[2]; sys.path.insert(0,folder); sys.argv=[script,*sys.argv[3:]]; runpy.run_path(script,run_name="__main__")'
    foreach ($number in 1..2) {
        $target = Join-Path $output "run$number"
        Invoke-Python "export$number" @('-c', $exportCode, (Join-Path $repository 'build'),
            (Join-Path $repository 'build/Author-Settlement.py'), '--damage-only', '--models-only', '--output', $target)
        $inventory = @(Get-Inventory (Join-Path $target 'damage'))
        Write-Record "run$number-inventory.json" $inventory
        if (@($inventory | Where-Object { $_.path.EndsWith('.glb', [StringComparison]::Ordinal) }).Count -ne $ExpectedMeshes -or
            @($inventory | Where-Object { $_.path.EndsWith('.asset.json', [StringComparison]::Ordinal) }).Count -ne $ExpectedMeshes -or
            $inventory.Count -ne 2 * $ExpectedMeshes + 1) { throw 'Generated mesh/manifest/report count differs from the explicit qualification scope.' }
    }
    $first = @(Get-Content -LiteralPath (Join-Path $output 'run1-inventory.json') -Raw | ConvertFrom-Json)
    $second = @(Get-Content -LiteralPath (Join-Path $output 'run2-inventory.json') -Raw | ConvertFrom-Json)
    Assert-SameInventory $first $second 'Two independent damage exports'
    $report = Get-Content -LiteralPath (Join-Path $output 'run1/damage/damage-exports.json') -Raw | ConvertFrom-Json
    if (@($report.models.PSObject.Properties).Count -ne $ExpectedModels -or $report.material -ne 'material.world.settlement') { throw 'Derived model/material coverage differs from the original palette.' }
    $intactAfter = @(Get-IntactInventory); Write-Record 'intact-after.json' $intactAfter
    Assert-SameInventory $intactBefore $intactAfter 'Original intact meshes/manifests/exports/textures/material'
    if (@(git -C $repository diff --name-only HEAD).Count -ne 0 -or $LASTEXITCODE -ne 0) { throw 'Tracked source changed during isolated authoring.' }
    if ($PublishSource) {
        if (Test-Path -LiteralPath $damageRoot) {
            $existing = @(Get-Inventory $damageRoot)
            if ($existing.Count -gt 0) { Assert-SameInventory $first $existing 'Existing generated source' }
            else { Copy-Item -LiteralPath (Join-Path $output 'run1/damage') -Destination $meshRoot -Recurse -Force }
        }
        else { Copy-Item -LiteralPath (Join-Path $output 'run1/damage') -Destination $meshRoot -Recurse }
        Assert-SameInventory $first @(Get-Inventory $damageRoot) 'Published generated source'
        $status.publishedSource = $true
    }
    $status.generatedMeshesPerRun = $ExpectedMeshes; $status.derivedModelCount = $ExpectedModels; $status.repeatedFiles = $first.Count
    $status.generatedGlbBytes = ($first | Where-Object { $_.path.EndsWith('.glb', [StringComparison]::Ordinal) } | Measure-Object -Property bytes -Sum).Sum
    $status.originalIntactFilesUnchanged = $intactBefore.Count; $status.status = 'passed'; $status.phase = 'complete'
}
catch { $status.status = 'failed'; $status.error = $_.Exception.Message; throw }
finally { $status.finishedUtc = (Get-Date).ToUniversalTime().ToString('o'); Write-Record 'status.json' $status }
