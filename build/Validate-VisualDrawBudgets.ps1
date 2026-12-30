[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [object]$Metrics
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# One draw holds all patches of the map and a second one the country around it, whatever the viewport shows.
$terrainDrawBudget = 2
if ($Metrics.visibleTerrainChunks -le 0 -or
    $Metrics.visibleTerrainChunks -gt $Metrics.totalTerrainChunks -or
    $Metrics.terrainDrawCalls -le 0 -or
    $Metrics.terrainDrawCalls -gt $terrainDrawBudget) {
    throw "Terrain needs visible chunks and one to $terrainDrawBudget draw calls."
}

# Eleven canonical base batches, and four for the antennas and hatches that move on the two trucks of the start.
# Each additional LOD can split those same families.
# A LOD with fewer instances cannot introduce more batches than it has instances.
$canonicalBatches = 15
$instanceBatchBudget = $canonicalBatches
$lodProperties = @('lod1Instances', 'lod2Instances')
$presentLods = @($lodProperties | Where-Object { $null -ne $Metrics.PSObject.Properties[$_] })
if ($presentLods.Count -ne 0 -and $presentLods.Count -ne 2) {
    throw 'LOD draw qualification requires both instance counts.'
}
$additionalLodInstances = 0
foreach ($name in $presentLods) {
    $count = $Metrics.$name
    if ($null -eq $count -or -not [double]::IsFinite([double]$count) -or
        $count -lt 0 -or [Math]::Floor([double]$count) -ne $count) {
        throw 'LOD instance counts must be finite nonnegative integers.'
    }
    $additionalLodInstances += $count
    $instanceBatchBudget += [Math]::Min($canonicalBatches, $count)
}
if ($presentLods.Count -gt 0 -and $additionalLodInstances -gt $Metrics.visibleInstances) {
    throw 'LOD instances exceeded the visible instance count.'
}
if ($Metrics.instanceDrawCalls -le 0 -or $Metrics.instanceDrawCalls -gt $instanceBatchBudget) {
    throw "Instance draw calls exceeded the canonical LOD-aware batch budget of $instanceBatchBudget."
}

# Unit highlights reuse the mesh batches of units, at most once as silhouette and once as outline.
$highlightDrawCalls = 0
if ($null -ne $Metrics.PSObject.Properties['highlightDrawCalls']) {
    $highlightDrawCalls = $Metrics.highlightDrawCalls
    if ($highlightDrawCalls -lt 0 -or $highlightDrawCalls -gt 2 * $Metrics.instanceDrawCalls) {
        throw 'Unit highlight draws exceeded two per instance batch.'
    }
}

# Objects that the last picture did not show follow in calls of their own, at most once for each batch.
$lateDrawCalls = 0
if ($null -ne $Metrics.PSObject.Properties['lateInstanceDrawCalls']) {
    $lateDrawCalls = $Metrics.lateInstanceDrawCalls
    if ($null -eq $lateDrawCalls -or -not [double]::IsFinite([double]$lateDrawCalls) -or
        [Math]::Floor([double]$lateDrawCalls) -ne $lateDrawCalls -or
        $lateDrawCalls -lt 0 -or $lateDrawCalls -gt $instanceBatchBudget -or $lateDrawCalls -gt $Metrics.instanceDrawCalls) {
        throw 'Late instance draws exceeded one per instance batch.'
    }
}

$compositeDrawCalls = 0
if ($null -ne $Metrics.PSObject.Properties['framePasses'] -and $null -ne $Metrics.framePasses -and
    $null -ne $Metrics.framePasses.PSObject.Properties['compositeDrawCalls']) {
    $compositeDrawCalls = $Metrics.framePasses.compositeDrawCalls
    if ($compositeDrawCalls -lt 0 -or $compositeDrawCalls -gt 1) {
        throw 'Scene composition must submit at most one fullscreen draw.'
    }
}

$backgroundDrawCalls = 0
if ($null -ne $Metrics.PSObject.Properties['framePasses'] -and $null -ne $Metrics.framePasses -and
    $null -ne $Metrics.framePasses.PSObject.Properties['backgroundDrawCalls']) {
    $backgroundDrawCalls = $Metrics.framePasses.backgroundDrawCalls
    if ($null -eq $backgroundDrawCalls -or $backgroundDrawCalls -notin @(0, 1)) {
        throw 'Scene background must submit zero or one fullscreen draw.'
    }
}

$shadowDrawCalls = 0
if ($null -ne $Metrics.PSObject.Properties['directionalShadows'] -and $null -ne $Metrics.directionalShadows) {
    $shadowDrawCalls = $Metrics.directionalShadows.drawCalls
    if ($shadowDrawCalls -lt 0 -or $shadowDrawCalls -gt 256) {
        throw 'Directional shadow draws exceeded the bounded quality budget of 256.'
    }
}

if ($Metrics.totalMeasuredDrawCalls -ne ($Metrics.terrainDrawCalls + $Metrics.instanceDrawCalls + $highlightDrawCalls + $lateDrawCalls + $compositeDrawCalls + $backgroundDrawCalls + $shadowDrawCalls) -or
    $Metrics.totalMeasuredDrawCalls -gt ($terrainDrawBudget + $instanceBatchBudget + $highlightDrawCalls + $lateDrawCalls + $compositeDrawCalls + $backgroundDrawCalls + $shadowDrawCalls)) {
    throw 'Measured draw calls exceeded the terrain plus instance-batch budget.'
}
