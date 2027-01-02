[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [int]$RenderStressInstances = 1000,
    [string]$OutputRoot = 'artifacts/rts-reference',
    [switch]$Capture,
    [switch]$Battle,
    [switch]$Theatre,
    [ValidateRange(1,600)][double]$LiveSeconds = 60,
    [switch]$LongMatch,
    [ValidateRange(0,100)][int]$AirUnitsPerSide = 0,
    [switch]$LargestMap,
    [ValidateRange(1,20)][int]$Battles = 1,
    [switch]$DebugLayer,
    [switch]$Software,
    [ValidateSet('Inherit','Default','Upload')][string]$StaticUploadFallback = 'Inherit',
    [ValidatePattern('^[^,]+$')][string[]]$Scenes = @('DaylightTerrain','IndustrialBase','FormationConvoy','LogisticsCorridor','DamageDestruction','BattlefieldCombat'),
    [ValidatePattern('^[^,]+$')][string[]]$Profiles = @('Low','Medium','High','Ultra'),
    [ValidatePattern('^[^,]+$')][string[]]$Zooms = @('CloseTactical','NormalGameplay','Strategic'),
    [ValidateSet('640x360','1280x720','1920x1080','2560x1440','3840x2160','3440x1440')][string[]]$Displays = @('1920x1080','2560x1440','3840x2160','3440x1440'),
    [ValidatePattern('^[^,]+$')][string[]]$UiScenarios = @('World'),
    [ValidateScript({ $_ -in @(.75,1,2) })][float[]]$UiScales = @(1),
    [switch]$CinematicFrontend,
    [ValidateRange(3,4096)][int]$Warmups = 32,
    [ValidateRange(8,8192)][int]$Samples = 128,
    [ValidateRange(2,128)][int]$RepeatCaptures = 8,
    [switch]$ContinueAfterMismatch,
    [ValidateSet(0,96,120,144,192)][uint]$RasterDpi = 0,
    [ValidateRange(0,360)][float]$YawDegrees = 45,
    [ValidateRange(0,256)][int]$SequenceFrames = 0,
    [ValidateRange(0,120)][float]$InspectionDistanceMeters = 0,
    [Nullable[double]]$MechanicalSeconds = $null,
    [ValidateSet('Warm','RendererCold')][string]$RunProfile = 'Warm',
    [ValidateSet('Fixed','Sweep','Traverse','Fronts')][string]$CameraPath = 'Fixed',
    [switch]$WholeMap,
    [ValidateSet('ClearDay','Overcast','Dusk','Night')][string[]]$Daylights = @('ClearDay'),
    [ValidateSet('Temperate','Autumn','Winter','Desert')][string[]]$Climates = @('Temperate'),
    [ValidateRange(0,1)][float]$WorldDaylight = 1,
    [ValidateRange(0,1)][float]$CloudCover = 0,
    [ValidateRange(0,1)][float]$Wetness = 0,
    [ValidateRange(0,1)][float]$VegetationDensity = 1,
    [ValidateRange(100,4000)][float]$VegetationDistance = 4000,
    [ValidateRange(1,4096)][int]$TerrainResidentChunks = 128,
    [switch]$EagerTerrain,
    [switch]$LocalizedHaze,
    [switch]$SurfaceTracks,
    [ValidateRange(.5,1)][float]$ResolutionScale = 1,
    [ValidateSet('','Full','Half','Quarter')][string]$TextureQuality = '',
    [ValidateSet('','Disabled','Low','High','Temporal')][string]$Antialiasing = '',
    [ValidateSet('','Disabled','Low','Medium','High')][string]$ShadowQuality = '',
    [ValidateSet('','Disabled','Low','High')][string]$AmbientOcclusion = '',
    [ValidateSet('','Off','Low','Medium','High')][string]$GroundCover = '',
    [ValidateSet('','Disabled','Distance','Height')][string]$AtmosphereQuality = '',
    [ValidateSet('','Disabled','Low','Medium','High','Ultra')][string]$ParticleQuality = '',
    [string]$RuntimeAssetRoot,
    [string]$ClientPath,
    [string]$BaselineRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$referenceRoot = [IO.Path]::GetFullPath($OutputRoot, $repositoryRoot)
function Invoke-ReferenceClient([string]$Command, [string]$RequestPath, [hashtable]$Request) {
    New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($RequestPath)) -Force | Out-Null
    $stream = [IO.File]::Open($RequestPath, [IO.FileMode]::CreateNew)
    try { $bytes = [Text.Encoding]::UTF8.GetBytes(($Request | ConvertTo-Json -Depth 8)); $stream.Write($bytes) }
    finally { $stream.Dispose() }
    if ($ClientPath) {
        # A GUI apphost invoked outside a pipeline can return before its process exits.
        & ([IO.Path]::GetFullPath($ClientPath)) $Command $RequestPath | Out-Host
    } else {
        & dotnet run --project (Join-Path $repositoryRoot 'src/ForgeLine.Client/ForgeLine.Client.csproj') `
            --configuration $Configuration --no-build -- $Command $RequestPath | Out-Host
    }
}
if ($Theatre -and -not $Battle) { throw 'The large battle is part of the battle mode; add -Battle.' }
if ($PSBoundParameters.ContainsKey('LiveSeconds') -and -not $Theatre) { throw 'Only the large battle has a live run; add -Battle -Theatre.' }
if ($LongMatch -and -not $Theatre) { throw 'The long match is fought in the large battle; add -Battle -Theatre.' }
if ($AirUnitsPerSide -and -not $Theatre) { throw 'Units in the air belong to the live run of the large battle; add -Battle -Theatre.' }
if ($LongMatch -and $PSBoundParameters.ContainsKey('LiveSeconds')) { throw 'The long match always lasts 30 minutes; leave out -LiveSeconds.' }
if (($LargestMap -or $Battles -gt 1 -or $DebugLayer) -and -not $Theatre) { throw 'The largest map, battles in a row and the debug layer belong to the live run of the large battle; add -Battle -Theatre.' }
if ($LongMatch -and ($LargestMap -or $Battles -gt 1 -or $DebugLayer)) { throw 'The long match has a fixed map and is fought once without the debug layer.' }
if ($Theatre -and $PSBoundParameters.ContainsKey('Climates')) { throw 'The large battle has one climate; leave out -Climates.' }
if ($Battle) {
    # The three battles at 40, 120, 420 and 1000 m, each picture rendered twice, with one overview page.
    # Every climate besides the temperate one adds forest edge, fields or yards, and river at 120 and 420 m under two daylights.
    # The large battle at 120, 420 and 1000 m, as a whole map, on the way along its fronts and in motion.
    if ($Capture) { throw 'Battle mode already captures; use either -Battle or -Capture.' }
    foreach ($fixed in @('Zooms','InspectionDistanceMeters','CameraPath','WholeMap') + $(if ($Theatre) { 'Scenes' })) {
        if ($PSBoundParameters.ContainsKey($fixed)) { throw "Battle mode sets $fixed itself." }
    }
    if (Test-Path -LiteralPath $referenceRoot) { throw 'Use a new evidence directory; existing references are never overwritten.' }
    $battleRun = @{} + $PSBoundParameters
    foreach ($name in @('Battle','Theatre','LiveSeconds','LongMatch','AirUnitsPerSide','LargestMap','Battles','DebugLayer','Daylights','Climates','OutputRoot','BaselineRoot')) { $battleRun.Remove($name) }
    $battleRun.Capture = $true
    if (-not $battleRun.ContainsKey('Scenes')) { $battleRun.Scenes = if ($Theatre) { @('BattleTheatre') } else { @('BattleVillage','BattleOpenField','BattleStress') } }
    if (-not $battleRun.ContainsKey('Profiles')) { $battleRun.Profiles = @('Medium') }
    if (-not $battleRun.ContainsKey('Displays')) { $battleRun.Displays = @('1920x1080') }
    if (-not $battleRun.ContainsKey('RepeatCaptures')) { $battleRun.RepeatCaptures = 2 }
    $liveOnly = $LongMatch -or $LargestMap -or $Battles -gt 1 -or $DebugLayer
    $parts = if ($liveOnly) { @() } elseif ($Theatre) {
        # 3,600 samples are 60 seconds at 60 pictures per second.
        @{ Name = 'bookmarks'; Zooms = @('CloseTactical','NormalGameplay','Strategic') }
        @{ Name = 'map'; Zooms = @('Strategic'); WholeMap = $true }
        @{ Name = 'tour'; Zooms = @('CloseTactical'); CameraPath = 'Fronts'; Samples = $(if ($PSBoundParameters.ContainsKey('Samples')) { $Samples } else { 3600 }) }
    } else {
        @{ Name = 'near'; Zooms = @('CloseTactical'); InspectionDistanceMeters = 40 }
        @{ Name = 'far'; Zooms = @('CloseTactical','NormalGameplay','Strategic') }
    }
    $recordings = @(
        if ($Climates -contains 'Temperate') { foreach ($daylight in $Daylights) { foreach ($part in $parts) {
            $recording = @{} + $part; $recording.Name = "$daylight-$($part.Name)"; $recording.Daylights = $daylight; $recording
        } } }
        # The second daylight is the one that changes this climate most: rain in autumn, blue snow in winter, low sun on sand.
        $secondDaylight = @{ Autumn = 'Overcast'; Winter = 'Night'; Desert = 'Dusk' }
        foreach ($climate in $Climates | Where-Object { $_ -ne 'Temperate' } | Select-Object -Unique) { foreach ($daylight in @('ClearDay', $secondDaylight[$climate])) {
            @{ Name = "$climate-$daylight"; Climates = $climate; Daylights = $daylight; Scenes = @('MapForest','MapFields','MapRiver'); Zooms = @('CloseTactical','NormalGameplay') }
        } }
    )
    $unequalParts = [Collections.Generic.List[string]]::new()
    foreach ($recording in $recordings) {
        $run = @{} + $battleRun; $name = $recording.Name
        foreach ($key in $recording.Keys) { if ($key -ne 'Name') { $run[$key] = $recording[$key] } }
        if ($BaselineRoot) { $run.BaselineRoot = Join-Path ([IO.Path]::GetFullPath($BaselineRoot)) $name }
        $partRoot = Join-Path $referenceRoot $name
        try { & $PSCommandPath @run -OutputRoot $partRoot }
        catch {
            # Only a finished part names its unequal pictures in failure.json. Every other failure ends the run.
            $failure = Join-Path $partRoot 'failure.json'
            if (-not $ContinueAfterMismatch -or -not (Test-Path -LiteralPath $failure) -or
                -not (Get-Content -LiteralPath $failure -Raw | ConvertFrom-Json).PSObject.Properties['failedCaptures']) { throw }
            Write-Warning "${name}: two renderings of a picture differ. The run goes on; this part is not compared with a baseline."
            $unequalParts.Add($name)
        }
    }
    if (-not $liveOnly) { & "$PSScriptRoot/Export-VisualReferenceContactSheet.ps1" -EvidenceRoot $referenceRoot }
    if ($Theatre) {
        $size = @($battleRun.Displays)[0].Split('x')
        # The last two run ticks and pictures side by side, with and without helpers for the render thread. Their ticks show
        # what the helpers cost the simulation.
        # The long match has 200 units on each side for 30 minutes, and every quality gets its own report.
        $lives = if ($LongMatch) {
            foreach ($quality in $battleRun.Profiles) { @{ Name = "match-$quality"; Beside = $true; Helpers = $null; Quality = $quality; Seconds = 1800; Units = 200 } }
        } elseif ($liveOnly) {
            # One round of the camera takes 60 seconds, or 240 on the largest map.
            foreach ($quality in $battleRun.Profiles) { @{ Name = "live-$quality"; Beside = $true; Helpers = $null; Quality = $quality
                Seconds = $(if ($LargestMap -and -not $PSBoundParameters.ContainsKey('LiveSeconds')) { 240 } else { $LiveSeconds }); Units = $(if ($LargestMap) { 500 } else { $null }) } }
        } else { @(
            @{ Name = 'live'; Beside = $false; Helpers = $null }
            @{ Name = 'live-beside-alone'; Beside = $true; Helpers = 0 }
            @{ Name = 'live-beside-helped'; Beside = $true; Helpers = $null }
        ) }
        foreach ($live in $lives) {
            $livePath = Join-Path $referenceRoot "$($live.Name).json"
            Invoke-ReferenceClient '--battle-theatre-live-request' (Join-Path $referenceRoot "$($live.Name).request.json") @{
                ticksBesidePictures = $live.Beside; frameHelpers = $live.Helpers
                outputPath = $livePath; commit = (& git -C $repositoryRoot rev-parse HEAD).Trim()
                runtimeRoot = $(if ($RuntimeAssetRoot) { [IO.Path]::GetFullPath($RuntimeAssetRoot) } else { Join-Path $repositoryRoot 'assets/runtime' })
                software = [bool]$Software; width = [int]$size[0]; height = [int]$size[1]
                quality = $(if ($liveOnly) { $live.Quality } else { @($battleRun.Profiles)[0] })
                seconds = $(if ($liveOnly) { $live.Seconds } else { $LiveSeconds })
                unitsPerSide = $(if ($liveOnly) { $live.Units } else { $null }); frontsInTurns = [bool]$LongMatch
                airUnitsPerSide = $AirUnitsPerSide
                mapScale = $(if ($LargestMap) { 2 } else { 1 }); battles = $Battles; debugLayer = [bool]$DebugLayer
                resolutionScale = $(if ($battleRun.ContainsKey('ResolutionScale')) { $ResolutionScale } else { $null }) }
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $livePath)) { throw 'The live battle failed; inspect the client output.' }
            Write-Output "Live battle: $livePath"
        }
    }
    if ($unequalParts.Count) { throw "Two renderings of a picture differ in $($unequalParts -join ', '); the contact sheet marks the pictures." }
    return
}
if ($Capture) {
    if ($Daylights.Count -ne 1) { throw 'One capture uses one daylight; -Battle accepts several.' }
    if ($Climates.Count -ne 1) { throw 'One capture uses one climate; -Battle accepts several.' }
    # Source identity and runtime payloads must represent the binaries being reviewed.
    $commit = (& git -C $repositoryRoot rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Cannot resolve capture source identity.' }
    if ((& git -C $repositoryRoot status --porcelain)) { throw 'Commit capture changes and rebuild before exporting acceptance evidence.' }
    if (Test-Path -LiteralPath $referenceRoot) { throw 'Use a new evidence directory; existing references are never overwritten.' }
    $drivers = @(Get-CimInstance Win32_VideoController | ForEach-Object { "$($_.Name): $($_.DriverVersion)" }) -join '; '
    $graphicsSettings = @{ resolutionScale = $ResolutionScale;
        environment = @{daylight=$WorldDaylight;cloudCover=$CloudCover;wetness=$Wetness};
        vegetation = @{density=$VegetationDensity;maximumDistanceMeters=$VegetationDistance};
        terrainResidency = @{enabled= !$EagerTerrain;maximumResidentChunks=$TerrainResidentChunks} }
    foreach ($choice in @(@('textures',$TextureQuality),@('antialiasing',$Antialiasing),@('shadows',$ShadowQuality),@('ambientOcclusion',$AmbientOcclusion),@('groundCover',$GroundCover),
        @('atmosphere',$AtmosphereQuality),@('particles',$ParticleQuality))) {
        if ($choice[1]) { $graphicsSettings[$choice[0]] = $choice[1] }
    }
    $request = @{
        graphicsSettings = $graphicsSettings
        localHaze = $(if($LocalizedHaze){@{center=@{x=900;y=15;z=750};radiusMeters=450;density=.001}}else{$null})
        surfaceMarks = @($(if($SurfaceTracks){@(
            @{kind='TireTrack';start=@{x=630;y=505};end=@{x=690;y=535};widthMeters=3;strength=.35},
            @{kind='TrackedVehicle';start=@{x=810;y=690};end=@{x=980;y=840};widthMeters=5;strength=.45},
            @{kind='RoadWear';start=@{x=880;y=510};end=@{x=1030;y=600};widthMeters=8;strength=.35})}))
        outputRoot = $referenceRoot; commit = $commit
        runtimeRoot = $(if ($RuntimeAssetRoot) { [IO.Path]::GetFullPath($RuntimeAssetRoot) } else { Join-Path $repositoryRoot 'assets/runtime' })
        daylight = $Daylights[0]; runProfile = $RunProfile; cameraPath = $CameraPath
        driver = $drivers; software = [bool]$Software; warmups = $Warmups; samples = $Samples; repeatCaptures = $RepeatCaptures; continueAfterMismatch = [bool]$ContinueAfterMismatch; rasterDpi = $RasterDpi; yawDegrees = $YawDegrees; inspectionDistanceMeters = $InspectionDistanceMeters; mechanicalSeconds = $MechanicalSeconds; sequenceFrames = $SequenceFrames
        scenes = $Scenes; profiles = $Profiles; zooms = $Zooms
        uiScenarios = $UiScenarios; uiScales = $UiScales; cinematicFrontend = [bool]$CinematicFrontend
        displays = @($Displays | ForEach-Object { $parts = $_.Split('x'); @{ width = [int]$parts[0]; height = [int]$parts[1] } })
    }
    if ($WholeMap) { $request.wholeMap = $true }
    if ($Climates[0] -ne 'Temperate') { $request.biomeProfileId = "biome.$($Climates[0].ToLowerInvariant()).v1" }
    $oldFallback = [Environment]::GetEnvironmentVariable('FORGELINE_STATIC_BUFFER_UPLOAD_FALLBACK', 'Process')
    try {
        if ($StaticUploadFallback -eq 'Default') { Remove-Item Env:FORGELINE_STATIC_BUFFER_UPLOAD_FALLBACK -ErrorAction SilentlyContinue }
        elseif ($StaticUploadFallback -eq 'Upload') { [Environment]::SetEnvironmentVariable('FORGELINE_STATIC_BUFFER_UPLOAD_FALLBACK', '1', 'Process') }
    Invoke-ReferenceClient '--reference-capture-request' "$referenceRoot.request.json" $request
    if ($LASTEXITCODE -ne 0) { throw "Native reference capture failed; inspect $referenceRoot/failure.json and client output." }
    } finally {
        if ($null -eq $oldFallback) { Remove-Item Env:FORGELINE_STATIC_BUFFER_UPLOAD_FALLBACK -ErrorAction SilentlyContinue }
        else { [Environment]::SetEnvironmentVariable('FORGELINE_STATIC_BUFFER_UPLOAD_FALLBACK', $oldFallback, 'Process') }
    }

    & "$PSScriptRoot/Compare-VisualReferenceEvidence.ps1" -CurrentRoot $referenceRoot -BaselineRoot $BaselineRoot
    return
}
if ($StaticUploadFallback -ne 'Inherit' -or ($Daylights -join ',') -ne 'ClearDay' -or ($Climates -join ',') -ne 'Temperate' -or $null -ne $MechanicalSeconds -or $Software -or $BaselineRoot -or $RasterDpi -or $YawDegrees -ne 45 -or $InspectionDistanceMeters -ne 0 -or $SequenceFrames -ne 0 -or $RunProfile -ne 'Warm' -or $CameraPath -ne 'Fixed' -or $WholeMap -or $RuntimeAssetRoot -or $ClientPath -or $CinematicFrontend -or ($UiScenarios -join ',') -ne 'World' -or ($UiScales -join ',') -ne '1') { throw 'Capture options require explicit -Capture mode.' }
$displays = @(@(1920, 1080), @(2560, 1440), @(3840, 2160), @(3440, 1440))
foreach ($display in $displays) {
    foreach ($zoom in @('CloseTactical', 'NormalGameplay', 'Strategic')) {
        $name = "$($display[0])x$($display[1])-$zoom"
        $settingsRoot = Join-Path $referenceRoot "$name/settings"
        $settingsDirectory = Join-Path $settingsRoot 'FORGELINE'
        New-Item -ItemType Directory -Path $settingsDirectory -Force | Out-Null
        @{
            schemaVersion = 1; windowWidth = $display[0]; windowHeight = $display[1]
            uiScale = 1.0; edgeScrollEnabled = $false; showOnboarding = $false; showStudioSplash = $false
        } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $settingsDirectory 'settings.json') -Encoding utf8
        $reportPath = Join-Path $referenceRoot "$name/metrics.json"
        & dotnet run --project (Join-Path $repositoryRoot 'src/ForgeLine.Client/ForgeLine.Client.csproj') `
            --configuration $Configuration --no-build -- --smoke-test --render-stress $RenderStressInstances `
            --reference-zoom $zoom --settings-root $settingsRoot --visual-qualification-output $reportPath
        if ($LASTEXITCODE -ne 0) { throw "Reference qualification failed for $name." }
        $report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
        if ($report.metrics.textureBindingFailureCount -ne 0 -or $report.metrics.materialBindingFailureCount -ne 0) {
            throw "Runtime resource binding failures in $name."
        }
        if ($report.metrics.surface.width -ne $display[0] -or $report.metrics.surface.height -ne $display[1]) {
            Write-Warning "Display limited $name to $($report.metrics.surface.width)x$($report.metrics.surface.height); requested resolution is unqualified."
        }
    }
}
