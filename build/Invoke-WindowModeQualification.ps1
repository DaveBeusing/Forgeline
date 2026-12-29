[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [int]$RenderStressInstances = 1000,
    [string]$SettingsRoot = "artifacts/window-mode-settings",
    [string]$WindowedReport = "artifacts/visual-qualification.json",
    [string]$BorderlessReport = "artifacts/borderless-startup-qualification.json",
    [string]$AssetQualificationReport = "artifacts/asset-qualification.json"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$clientProject = Join-Path $repositoryRoot "src/ForgeLine.Client/ForgeLine.Client.csproj"
$settingsRootPath = [System.IO.Path]::GetFullPath($SettingsRoot, $repositoryRoot)
$windowedReportPath = [System.IO.Path]::GetFullPath($WindowedReport, $repositoryRoot)
$borderlessReportPath = [System.IO.Path]::GetFullPath($BorderlessReport, $repositoryRoot)
$assetQualificationReportPath = [System.IO.Path]::GetFullPath($AssetQualificationReport, $repositoryRoot)
$ownedSettingsRoot = [System.IO.Path]::GetFullPath('artifacts', $repositoryRoot) + [System.IO.Path]::DirectorySeparatorChar
if (-not $settingsRootPath.StartsWith($ownedSettingsRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Window qualification settings must remain inside the repository artifacts directory.'
}

function Invoke-ClientSmoke {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ReportPath,
        [Parameter(Mandatory = $true)]
        [string]$ExpectedMode
    )

    $dotnetArguments = @(
        "run",
        "--project", $clientProject,
        "--configuration", $Configuration,
        "--no-build",
        "--",
        "--smoke-test",
        "--render-stress", $RenderStressInstances,
        "--settings-root", $settingsRootPath,
        "--visual-qualification-output", $ReportPath
    )

    $previousDebugLayer = $env:FORGELINE_D3D12_DEBUG_LAYER
    $env:FORGELINE_D3D12_DEBUG_LAYER = "1"
    try {
        & dotnet @dotnetArguments
    }
    finally {
        $env:FORGELINE_D3D12_DEBUG_LAYER = $previousDebugLayer
    }

    if ($LASTEXITCODE -ne 0) {
        throw "Client smoke qualification failed for expected mode '$ExpectedMode' with exit code $LASTEXITCODE."
    }

    if (-not (Test-Path $ReportPath)) {
        throw "Client smoke qualification did not create report '$ReportPath'."
    }

    $report = Get-Content -Path $ReportPath -Raw | ConvertFrom-Json -Depth 32
    $surface = $report.metrics.surface

    if ($report.settings.requestedMode -ne $ExpectedMode) {
        throw "Expected requested window mode '$ExpectedMode' but report contains '$($report.settings.requestedMode)'."
    }

    if ($report.window.mode -ne $ExpectedMode) {
        throw "Expected active window mode '$ExpectedMode' but report contains '$($report.window.mode)'."
    }

    if ($report.window.isMinimized) {
        throw "Qualified client window remained minimized at the end of the smoke run."
    }

    if ($report.window.clientWidth -le 0 -or $report.window.clientHeight -le 0) {
        throw "Qualified client window reported invalid client dimensions $($report.window.clientWidth)x$($report.window.clientHeight)."
    }

    if ($surface.isSuspended) {
        throw "Graphics surface remained suspended at the end of the '$ExpectedMode' smoke run."
    }

    if ($surface.resizePending) {
        throw "Graphics surface retained a pending resize at the end of the '$ExpectedMode' smoke run."
    }

    if ($surface.isOccluded) {
        throw "Graphics surface remained occluded at the end of the '$ExpectedMode' smoke run."
    }

    if ($surface.width -ne $report.window.clientWidth -or
        $surface.height -ne $report.window.clientHeight) {
        throw "Graphics surface $($surface.width)x$($surface.height) does not match final client size $($report.window.clientWidth)x$($report.window.clientHeight)."
    }

    if ($surface.submittedFrameCount -le 0) {
        throw "No graphics frames were submitted during the '$ExpectedMode' smoke run."
    }

    if ($surface.presentedFrameCount -le 0) {
        throw "No successful Presents were observed during the '$ExpectedMode' smoke run."
    }

    if ($surface.frameIndex -lt 0 -or
        $surface.frameIndex -ge $surface.bufferCount) {
        throw "Graphics surface reported invalid back-buffer index $($surface.frameIndex) for $($surface.bufferCount) buffers."
    }

    if ($surface.resizeGeneration -ne $surface.appliedResizeGeneration) {
        throw "Graphics resize generation $($surface.resizeGeneration) was not fully applied; last applied generation is $($surface.appliedResizeGeneration)."
    }

    $metrics = $report.metrics

    if ($metrics.gameplayHudState -ne 2 -or $metrics.gameplayHudVertexCount -le 0) {
        throw "Gameplay HUD did not bind player data and submit geometry during '$ExpectedMode' qualification."
    }

    $rates = $metrics.lastMeasuredRunningRates
    if ($null -eq $rates -or $rates.framesPerSecond -le 0 -or $rates.ticksPerSecond -le 0) {
        throw "No completed running FPS/TPS window was observed during '$ExpectedMode' qualification."
    }

    if ($metrics.textureBindingFailureCount -ne 0 -or
        $metrics.materialBindingFailureCount -ne 0) {
        throw "Texture/material binding failures were reported during '$ExpectedMode' qualification."
    }

    if ($metrics.runtimeMeshInstances -le 0) {
        throw "No runtime mesh instances were rendered during '$ExpectedMode' qualification; production geometry may have fallen back to development primitives."
    }

    if ($metrics.texturedRuntimeMeshInstances -le 0) {
        throw "No textured runtime mesh instances were rendered during '$ExpectedMode' qualification; production material sampling was not exercised."
    }

    if ($metrics.visibleTerrainChunks -le 0 -or
        $metrics.terrainDrawCalls -le 0) {
        throw "No visible terrain draw was submitted during '$ExpectedMode' qualification."
    }

    # Ground, material shares, four points of the worked ground, three textures for each of four materials, and the next level.
    # All of them come from the shared texture table, so a draw binds none.
    if ($metrics.terrainTextureBindingsPerDraw -gt 0 -or
        $metrics.terrainMaximumTextureSamplesPerPixel -gt 20) {
        throw "Terrain uses $($metrics.terrainTextureBindingsPerDraw) texture bindings and $($metrics.terrainMaximumTextureSamplesPerPixel) samples and exceeded its budget of 0 and 20 during '$ExpectedMode' qualification."
    }

    & (Join-Path $PSScriptRoot 'Validate-VisualDrawBudgets.ps1') -Metrics $metrics

    # Textures and meshes share the budget of the quality level. Control, UI and effect textures have 8 MiB more.
    if ($null -eq $metrics.PSObject.Properties['assetStreaming'] -or $null -eq $metrics.assetStreaming -or $metrics.assetStreaming.budgetBytes -le 0) {
        throw "No memory budget for textures and meshes was reported during '$ExpectedMode' qualification."
    }
    if ($metrics.assetStreaming.residentBytes -gt $metrics.assetStreaming.budgetBytes) {
        throw "Textures and meshes use $($metrics.assetStreaming.residentBytes) bytes and exceeded their budget of $($metrics.assetStreaming.budgetBytes)."
    }
    if ($metrics.peakResidentTextureBytes -gt $metrics.assetStreaming.budgetBytes + 8388608) {
        throw "Peak resident texture bytes $($metrics.peakResidentTextureBytes) exceeded the scene budget of $($metrics.assetStreaming.budgetBytes) bytes and 8 MiB."
    }

    # Each of the 144 terrain chunks has up to three textures of its own, and the coarser levels of the whole map stay loaded.
    if ($metrics.peakShaderResourceDescriptorsUsed -gt 768) {
        throw "Peak SRV descriptor use $($metrics.peakShaderResourceDescriptorsUsed) exceeded the accepted budget of 768."
    }

    if ($metrics.textureUploadCount -ne
        ($metrics.loadedTextureCount + $metrics.textureReleaseCount)) {
        throw "Texture lifetime accounting indicates repeated or unbalanced uploads during '$ExpectedMode' qualification."
    }

    $sceneDescriptors = 0
    if ($null -ne $metrics.PSObject.Properties['framePasses'] -and $null -ne $metrics.framePasses -and
        $null -ne $metrics.framePasses.plan.scene) {
        $sceneDescriptors = $metrics.framePasses.plan.scene.resourceCount
        if ($sceneDescriptors -ne 1) {
            throw "All frames must share one scene target during '$ExpectedMode' qualification."
        }
    }
    $shadowDescriptors = 0
    if ($null -ne $metrics.PSObject.Properties['directionalShadows'] -and $null -ne $metrics.directionalShadows) {
        $shadowDescriptors = $metrics.directionalShadows.shaderResourceDescriptors
        if ($shadowDescriptors -notin @(0, 1)) {
            throw "All frames must share at most one shadow map during '$ExpectedMode' qualification."
        }
    }
    $atmosphereDescriptors = 0
    if ($null -ne $metrics.PSObject.Properties['atmosphere'] -and $null -ne $metrics.atmosphere) {
        $atmosphereDescriptors = $metrics.atmosphere.depthDescriptors
        if ($atmosphereDescriptors -notin @(0, 1)) {
            throw "Atmosphere must reuse the surface depth with at most one SRV during '$ExpectedMode' qualification."
        }
    }
    if ($metrics.shaderResourceDescriptorsUsed -ne
        ($metrics.loadedTextureCount + $sceneDescriptors + $shadowDescriptors + $atmosphereDescriptors + $metrics.workDescriptorsUsed)) {
        throw "Current SRV descriptor usage does not match asset textures, scene targets and compute views during '$ExpectedMode' qualification."
    }

    if ($metrics.gpuTimingAvailable -and
        $null -eq $metrics.gpuMilliseconds) {
        throw "GPU timing was reported available but no completed frame timing was published."
    }

    if ($metrics.debugLayerEnabled -and
        ($metrics.debugLayerWarningCount -ne 0 -or
         $metrics.debugLayerErrorCount -ne 0)) {
        throw "D3D12 debug-layer warnings/errors were reported during '$ExpectedMode' qualification."
    }

    if ($metrics.lightingDirectionalIntensity -le 0 -or
        $metrics.lightingAmbientIntensity -lt 0 -or
        $metrics.lightingExposure -le 0) {
        throw "Scene lighting/exposure diagnostics were invalid during '$ExpectedMode' qualification."
    }

    if ($metrics.lightingToneMapping -ne "AcesFitted") {
        throw "Expected AcesFitted scene tone mapping during '$ExpectedMode' qualification but observed '$($metrics.lightingToneMapping)'."
    }

    Write-Host (
        "Window mode qualification passed: mode={0}; client={1}x{2}; surface={3}x{4}; submitted={5}; presented={6}; frameIndex={7}/{8}" -f
        $ExpectedMode,
        $report.window.clientWidth,
        $report.window.clientHeight,
        $surface.width,
        $surface.height,
        $surface.submittedFrameCount,
        $surface.presentedFrameCount,
        $surface.frameIndex,
        $surface.bufferCount
    )
}

if (-not (Test-Path -LiteralPath $assetQualificationReportPath)) { throw "Required asset qualification report is absent: $assetQualificationReportPath" }
if (Test-Path -LiteralPath $assetQualificationReportPath) {
    $assetQualification = Get-Content -Path $assetQualificationReportPath -Raw | ConvertFrom-Json -Depth 32

    if (-not $assetQualification.success) { throw 'Asset qualification report was unsuccessful.' }
    $totalTextureBytes = [long]$assetQualification.textureRuntimeBytes
    $studioTextureBytes = [long]$assetQualification.studioSplashTextureRuntimeBytes
    if ($totalTextureBytes -le 0 -or $studioTextureBytes -lt 0 -or $studioTextureBytes -gt $totalTextureBytes) {
        throw 'Invalid texture footprint totals in asset qualification report.'
    }
    $gameplayTextureBytes = [long]$assetQualification.textureRuntimeBytes - $studioTextureBytes

    # The lowest quality level can still hold every texture in full.
    if ($gameplayTextureBytes -gt 268435456) {
        throw "Compiled gameplay texture footprint $gameplayTextureBytes bytes exceeded the 256 MiB production catalog budget."
    }

    if ($studioTextureBytes -gt 3145728) {
        throw "Compiled startup studio texture footprint $studioTextureBytes bytes exceeded the 3 MiB intro budget."
    }

    Write-Host "Qualified texture budgets: gameplay=$gameplayTextureBytes bytes (256 MiB max); startupStudio=$studioTextureBytes bytes (3 MiB max)."
}

if (Test-Path $settingsRootPath) {
    Remove-Item -LiteralPath $settingsRootPath -Recurse -Force
}

New-Item -Path $settingsRootPath -ItemType Directory -Force | Out-Null

Invoke-ClientSmoke -ReportPath $windowedReportPath -ExpectedMode "Windowed"

$settingsPath = Join-Path $settingsRootPath "FORGELINE/settings.json"
if (-not (Test-Path $settingsPath)) {
    throw "Default Windowed smoke did not create persisted settings at '$settingsPath'."
}

$settings = Get-Content -Path $settingsPath -Raw | ConvertFrom-Json -Depth 32
$settings.borderlessFullscreen = $true
$settings | ConvertTo-Json -Depth 32 | Set-Content -Path $settingsPath -Encoding utf8

Invoke-ClientSmoke -ReportPath $borderlessReportPath -ExpectedMode "BorderlessFullscreen"
