[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$tempParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$root = Join-Path $tempParent ('forgeline-evidence-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
try {
    # Tiny report-contract data; this is not renderer evidence or an accepted golden.
    $baseline = Join-Path $root 'baseline'; $current = Join-Path $root 'current'
    New-Item -ItemType Directory -Path $baseline,$current | Out-Null
    if (-not ('ForgeLine.Client.ReferenceCaptureImage' -as [type])) {
        $source = Get-Content -LiteralPath "$PSScriptRoot/../src/ForgeLine.Client/ReferenceCaptureImage.cs" -Raw
        Add-Type -TypeDefinition ('using System; using System.IO;' + $source.Replace('internal static','public static'))
    }
    foreach ($directory in @($baseline,$current)) { [ForgeLine.Client.ReferenceCaptureImage]::WritePng((Join-Path $directory 'frame.png'),1,1,[byte[]](255,255,255,255)) }
    $hash = (Get-FileHash -LiteralPath (Join-Path $baseline 'frame.png')).Hash
    $capture = @{key='contract';image='frame.png';imageSha256=$hash;fingerprint='stable';repeatPixelsEqual=$true;motionImages=@();
        actualSurface=@{width=1;height=1};requestedDisplay=@{width=1;height=1};instances=@{fallbackMeshInstances=0};materials=@{bindingFailureCount=0};
        graphics=@{resources=@{textureBindingFailureCount=0};device=@{adapterName='report-contract'}};cpu=@{mean=2};gpu=@{mean=1}}
    $manifest = @{schemaVersion=1;status='structural-pass';commit=('a'*40);buildIdentity=('0.1.1-dev+'+('a'*40));runtimeFingerprint=('b'*64);driver='contract';software=$true;captures=@($capture)}
    function Write-Manifests { foreach ($directory in @($baseline,$current)) { $manifest | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $directory 'manifest.json') } }
    function Reject([scriptblock]$Action) { $rejected=$false; try { & $Action } catch { $rejected=$true }; if (-not $rejected) { throw 'Malformed evidence was accepted.' } }
    # Exercise the real runner's parameter block without entering native capture or writing requests.
    $parseTokens=$null;$parseErrors=$null
    $runner=[Management.Automation.Language.Parser]::ParseFile("$PSScriptRoot/Invoke-RtsReferenceQualification.ps1",[ref]$parseTokens,[ref]$parseErrors)
    if ($parseErrors.Count) { throw 'Reference runner contains invalid PowerShell.' }
    $bindScales=[scriptblock]::Create($runner.ParamBlock.Extent.Text + '; return $UiScales')
    $previousCulture=[Threading.Thread]::CurrentThread.CurrentCulture
    try {
        foreach ($culture in @('de-DE','en-US')) {
            [Threading.Thread]::CurrentThread.CurrentCulture=[Globalization.CultureInfo]::GetCultureInfo($culture)
            $scales=@(& $bindScales -UiScales .75,1,2)
            if ($scales.Count -ne 3 -or $scales[0] -ne .75 -or $scales[2] -ne 2) { throw 'UI scale binding depends on locale.' }
            Reject { & $bindScales -UiScales .5 }
        }
    } finally { [Threading.Thread]::CurrentThread.CurrentCulture=$previousCulture }
    $bindDaylights=[scriptblock]::Create($runner.ParamBlock.Extent.Text + '; return $Daylights')
    if ((@(& $bindDaylights) -join ',') -ne 'ClearDay' -or @(& $bindDaylights -Daylights Dusk,Night).Count -ne 2) { throw 'Daylight binding changed.' }
    Reject { & $bindDaylights -Daylights Dawn }
    $bindClimates=[scriptblock]::Create($runner.ParamBlock.Extent.Text + '; return $Climates')
    if ((@(& $bindClimates) -join ',') -ne 'Temperate') { throw 'The climate of a run without the parameter changed.' }
    Reject { & $bindClimates -Climates Jungle }
    Reject { & "$PSScriptRoot/Invoke-RtsReferenceQualification.ps1" -Battle -Zooms Strategic -OutputRoot (Join-Path $root 'battle-zoom') }
    Reject { & "$PSScriptRoot/Invoke-RtsReferenceQualification.ps1" -Theatre -OutputRoot (Join-Path $root 'theatre-alone') }
    Reject { & "$PSScriptRoot/Invoke-RtsReferenceQualification.ps1" -Battle -LiveSeconds 5 -OutputRoot (Join-Path $root 'theatre-seconds') }
    Reject { & "$PSScriptRoot/Invoke-RtsReferenceQualification.ps1" -Battle -Theatre -Scenes BattleVillage -OutputRoot (Join-Path $root 'theatre-scene') }
    Reject { & "$PSScriptRoot/Invoke-RtsReferenceQualification.ps1" -Capture -Daylights Dusk,Night -OutputRoot (Join-Path $root 'two-daylights') }
    Reject { & "$PSScriptRoot/Invoke-RtsReferenceQualification.ps1" -Capture -Climates Autumn,Winter -OutputRoot (Join-Path $root 'two-climates') }
    Reject { & "$PSScriptRoot/Invoke-RtsReferenceQualification.ps1" -Climates Winter -OutputRoot (Join-Path $root 'climate-alone') }
    Reject { & "$PSScriptRoot/Invoke-RtsReferenceQualification.ps1" -Battle -Theatre -Climates Winter -OutputRoot (Join-Path $root 'theatre-climate') }
    # The overview page lists scenes by camera distance and only accepts complete evidence.
    $sheetRoot = Join-Path $root 'battle'; $sheetRun = Join-Path $sheetRoot 'Dusk-far'
    New-Item -ItemType Directory -Path $sheetRun | Out-Null
    '{"daylight":"Dusk"}' | Set-Content -LiteralPath "$sheetRun.request.json"
    $shot = @{kind='BattleVillage';requestedQuality='Medium';actualSurface=@{width=1920;height=1080};camera=@{distance=420.0};image='village.png';gpu=@{p95=1.5}}
    foreach ($status in @('in-progress','structural-pass')) {
        @{status=$status;commit=('a'*40);software=$false;captures=@($shot)} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $sheetRun 'manifest.json')
        if ($status -eq 'in-progress') { Reject { & "$PSScriptRoot/Export-VisualReferenceContactSheet.ps1" -EvidenceRoot $sheetRoot } }
    }
    & "$PSScriptRoot/Export-VisualReferenceContactSheet.ps1" -EvidenceRoot $sheetRoot
    $sheet = Get-Content -LiteralPath (Join-Path $sheetRoot 'contact-sheet.html') -Raw
    foreach ($text in @('<th>420 m</th>','BattleVillage, Dusk, Medium','src="Dusk-far/village.png"','GPU p95 1.50 ms')) {
        if (-not $sheet.Contains($text)) { throw "Contact sheet lacks $text." }
    }
    Reject { & "$PSScriptRoot/Export-VisualReferenceContactSheet.ps1" -EvidenceRoot $sheetRoot }
    # The complete battle command in a repository of its own, with a client that writes report-contract data instead of pictures.
    $battleRepository = Join-Path $root 'battle-repository'
    New-Item -ItemType Directory -Path (Join-Path $battleRepository 'build') | Out-Null
    foreach ($name in @('Invoke-RtsReferenceQualification.ps1','Compare-VisualReferenceEvidence.ps1','Export-VisualReferenceContactSheet.ps1')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination (Join-Path $battleRepository 'build')
    }
    @'
$request = Get-Content -LiteralPath $args[1] -Raw | ConvertFrom-Json
if ($args[0] -eq '--battle-theatre-live-request') { $request | ConvertTo-Json | Set-Content -LiteralPath $request.outputPath; exit 0 }
New-Item -ItemType Directory -Path $request.outputRoot | Out-Null
$unequal = if ($env:FORGELINE_CONTRACT_UNEQUAL -and $request.daylight -eq 'ClearDay' -and $request.inspectionDistanceMeters -eq 40) { 'BattleStress-CloseTactical' }
$captures = foreach ($scene in $request.scenes) { foreach ($zoom in $request.zooms) {
    $key = "$scene-$zoom"
    $climate = if ($request.PSObject.Properties['biomeProfileId']) { $request.biomeProfileId }
    if ($climate) { $key += "-$($climate.Split('.')[1])" }
    [ForgeLine.Client.ReferenceCaptureImage]::WritePng((Join-Path $request.outputRoot "$key.png"),1920,1080,[byte[]]::new(1920*1080*4))
    $distance = $request.inspectionDistanceMeters
    if ($distance -eq 0) { $distance = @{CloseTactical=120;NormalGameplay=420;Strategic=1000}[$zoom] }
    if ($request.PSObject.Properties['wholeMap']) { $distance = 8000 }
    @{key=$key;kind=$scene;requestedQuality='Medium';image="$key.png";imageSha256=(Get-FileHash -LiteralPath (Join-Path $request.outputRoot "$key.png")).Hash
        fingerprint='stable';repeatPixelsEqual=($request.repeatCaptures -eq 2 -and $key -ne $unequal);repeatFailures=@(if ($key -eq $unequal) { @{repetition=2;differences=3;maximumDelta=1} });motionImages=@();camera=@{distance=$distance}
        actualSurface=@{width=1920;height=1080};requestedDisplay=@{width=1920;height=1080};instances=@{fallbackMeshInstances=0};materials=@{bindingFailureCount=0}
        graphics=@{resources=@{textureBindingFailureCount=0};device=@{adapterName='report-contract'}};cpu=@{mean=2};gpu=@{mean=1;p95=1}}
} }
$status = if ($unequal) { 'structural-failure' } else { 'structural-pass' }
@{schemaVersion=1;status=$status;commit=$request.commit;buildIdentity="0.1.1-dev+$($request.commit)";runtimeFingerprint=('b'*64);driver='contract';software=$false;climate=$(if ($request.PSObject.Properties['biomeProfileId']) { $request.biomeProfileId });captures=@($captures)} |
    ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $request.outputRoot 'manifest.json')
if ($unequal) {
    $failure = @{status=$status;error='unequal'}
    if ($env:FORGELINE_CONTRACT_UNEQUAL -eq 'finished') { $failure.failedCaptures = @($unequal) }
    $failure | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $request.outputRoot 'failure.json')
    exit 1
}
exit 0
'@ | Set-Content -LiteralPath (Join-Path $battleRepository 'client.ps1')
    foreach ($arguments in @(@('init','-q'),@('add','-A'),@('-c','user.name=contract','-c','user.email=contract@localhost','-c','commit.gpgsign=false','commit','-q','-m','contract'))) {
        & git -C $battleRepository @arguments
        if ($LASTEXITCODE -ne 0) { throw 'Cannot prepare the battle contract repository.' }
    }
    if (-not (Get-Command Get-CimInstance -ErrorAction SilentlyContinue)) { function Get-CimInstance { } }
    foreach ($output in @('battle-first','battle-second')) {
        $options = @{Battle=$true;Daylights=@('ClearDay','Night');ClientPath=(Join-Path $battleRepository 'client.ps1');OutputRoot=(Join-Path $root $output)}
        if ($output -eq 'battle-second') { $options.BaselineRoot = Join-Path $root 'battle-first' }
        & (Join-Path $battleRepository 'build/Invoke-RtsReferenceQualification.ps1') @options
        $sheet = Get-Content -LiteralPath (Join-Path $root "$output/contact-sheet.html") -Raw
        if ([regex]::Matches($sheet,'<img ').Count -ne 24) { throw 'The battle command must show 3 battles at 4 distances under 2 daylights.' }
        foreach ($text in @('<th>40 m</th>','<th>1000 m</th>','BattleStress, Night, Medium')) { if (-not $sheet.Contains($text)) { throw "Battle sheet lacks $text." } }
    }
    $matched = Get-Content -LiteralPath (Join-Path $root 'battle-second/Night-far/comparison.json') -Raw | ConvertFrom-Json
    if (@($matched.captures | Where-Object comparison -EQ 'exact-file-match').Count -ne 9) { throw 'The battle command did not compare with its baseline.' }
    # The other climates join the same command and the same page. The pictures of the temperate one stay as they are.
    foreach ($output in @('climates-first','climates-second')) {
        $options = @{Battle=$true;Climates=@('Temperate','Autumn','Winter','Desert');ClientPath=(Join-Path $battleRepository 'client.ps1');OutputRoot=(Join-Path $root $output)}
        if ($output -eq 'climates-second') { $options.BaselineRoot = Join-Path $root 'climates-first' }
        & (Join-Path $battleRepository 'build/Invoke-RtsReferenceQualification.ps1') @options
    }
    $sheet = Get-Content -LiteralPath (Join-Path $root 'climates-first/contact-sheet.html') -Raw
    if ([regex]::Matches($sheet,'<img ').Count -ne 48) { throw 'The climates must add 3 scenes at 2 distances under 2 daylights each.' }
    foreach ($text in @('BattleVillage, ClearDay, Medium','MapForest, autumn, Overcast, Medium','MapFields, winter, Night, Medium','MapRiver, desert, Dusk, Medium')) {
        if (-not $sheet.Contains($text)) { throw "Climate sheet lacks $text." }
    }
    if ((Get-Content -LiteralPath (Join-Path $root 'climates-first/Winter-Night/manifest.json') -Raw | ConvertFrom-Json).climate -ne 'biome.winter.v1') { throw 'The manifest lacks the climate.' }
    foreach ($part in @('ClearDay-near','ClearDay-far')) {
        $old = Get-Content -LiteralPath (Join-Path $root "battle-first/$part.request.json") -Raw | ConvertFrom-Json
        $new = Get-Content -LiteralPath (Join-Path $root "climates-first/$part.request.json") -Raw | ConvertFrom-Json
        foreach ($request in @($old,$new)) { $request.PSObject.Properties.Remove('outputRoot') }
        if (($old | ConvertTo-Json -Depth 8) -cne ($new | ConvertTo-Json -Depth 8)) { throw "The climates changed $part." }
    }
    $matched = Get-Content -LiteralPath (Join-Path $root 'climates-second/Desert-Dusk/comparison.json') -Raw | ConvertFrom-Json
    if (@($matched.captures | Where-Object comparison -EQ 'exact-file-match').Count -ne 6) { throw 'The climates were not compared with their baseline.' }
    # A picture that differs between its renderings is in the first part. The run still ends with every picture, marks it and fails last.
    # Without the switch, and for a part that broke off, it stops at once.
    try {
        foreach ($case in @(
            @{Name='unequal-finished';Failure='finished';Continue=$true;Parts=4}
            @{Name='unequal-stopped';Failure='finished';Continue=$false;Parts=1}
            @{Name='unequal-broken';Failure='broken';Continue=$true;Parts=1})) {
            $env:FORGELINE_CONTRACT_UNEQUAL = $case.Failure
            $output = Join-Path $root $case.Name
            Reject { & (Join-Path $battleRepository 'build/Invoke-RtsReferenceQualification.ps1') -Battle -Daylights ClearDay,Night -ContinueAfterMismatch:$case.Continue `
                -ClientPath (Join-Path $battleRepository 'client.ps1') -OutputRoot $output 3>$null }
            if (@(Get-ChildItem -LiteralPath $output -Recurse -Filter 'manifest.json').Count -ne $case.Parts) { throw "$($case.Name) must end after $($case.Parts) parts." }
            if ((Test-Path -LiteralPath (Join-Path $output 'contact-sheet.html')) -ne ($case.Parts -eq 4)) { throw "$($case.Name) has the wrong contact sheet." }
        }
    } finally { Remove-Item Env:FORGELINE_CONTRACT_UNEQUAL -ErrorAction SilentlyContinue }
    $sheet = Get-Content -LiteralPath (Join-Path $root 'unequal-finished/contact-sheet.html') -Raw
    if ([regex]::Matches($sheet,'<img ').Count -ne 24 -or [regex]::Matches($sheet,'<td class="unequal">').Count -ne 1) { throw 'The sheet must show every picture and mark the one that differs.' }
    foreach ($text in @('1 of 24 pictures differ','Differs in rendering 2: 3 color values, by up to 1 of 255')) { if (-not $sheet.Contains($text)) { throw "The sheet lacks $text." } }
    # The large battle: three bookmarks, the whole map, the way along the fronts and the live run.
    & (Join-Path $battleRepository 'build/Invoke-RtsReferenceQualification.ps1') -Battle -Theatre -LiveSeconds 5 `
        -ClientPath (Join-Path $battleRepository 'client.ps1') -OutputRoot (Join-Path $root 'theatre')
    $sheet = Get-Content -LiteralPath (Join-Path $root 'theatre/contact-sheet.html') -Raw
    foreach ($text in @('<th>8000 m</th>','BattleTheatre, ClearDay, Medium')) { if (-not $sheet.Contains($text)) { throw "Theatre sheet lacks $text." } }
    if ([regex]::Matches($sheet,'<img ').Count -ne 5) { throw 'The large battle must show 5 pictures.' }
    $tour = Get-Content -LiteralPath (Join-Path $root 'theatre/ClearDay-tour.request.json') -Raw | ConvertFrom-Json
    if ($tour.cameraPath -ne 'Fronts' -or $tour.samples -ne 3600) { throw 'The way along the fronts must take 60 seconds at 60 pictures per second.' }
    $live = Get-Content -LiteralPath (Join-Path $root 'theatre/live.json') -Raw | ConvertFrom-Json
    if ($live.seconds -ne 5 -or $live.width -ne 1920 -or $live.quality -ne 'Medium') { throw 'The live run lost its settings.' }
    $alone = Get-Content -LiteralPath (Join-Path $root 'theatre/live-beside-alone.json') -Raw | ConvertFrom-Json
    $helped = Get-Content -LiteralPath (Join-Path $root 'theatre/live-beside-helped.json') -Raw | ConvertFrom-Json
    if ($live.ticksBesidePictures -or -not $alone.ticksBesidePictures -or -not $helped.ticksBesidePictures -or $alone.frameHelpers -ne 0 -or $null -ne $helped.frameHelpers) {
        throw 'The live runs must compare ticks beside pictures with and without helpers.'
    }
    Write-Manifests
    $baselineManifestHash = (Get-FileHash -LiteralPath (Join-Path $baseline 'manifest.json')).Hash
    & "$PSScriptRoot/Compare-VisualReferenceEvidence.ps1" -CurrentRoot $current -BaselineRoot $baseline
    $report = Get-Content -LiteralPath (Join-Path $current 'comparison.json') -Raw | ConvertFrom-Json
    if ($report.captures[0].comparison -ne 'exact-file-match' -or $report.visualAcceptance -ne 'pending') { throw 'Comparison fabricated visual acceptance.' }
    Reject { & "$PSScriptRoot/Compare-VisualReferenceEvidence.ps1" -CurrentRoot $current -BaselineRoot $baseline }
    Reject { & "$PSScriptRoot/Compare-VisualReferenceEvidence.ps1" -CurrentRoot $current -BaselineRoot $baseline -ReportPath (Join-Path $baseline 'new-report.json') }
    if ((Get-FileHash -LiteralPath (Join-Path $baseline 'manifest.json')).Hash -ne $baselineManifestHash -or (Test-Path (Join-Path $baseline 'new-report.json'))) { throw 'Baseline evidence was modified.' }
    $capture.actualSurface.width=2; Write-Manifests
    Reject { & "$PSScriptRoot/Compare-VisualReferenceEvidence.ps1" -CurrentRoot $current -ReportPath (Join-Path $root 'wrong-size.json') }
    $capture.actualSurface.width=1; $capture.imageSha256='0'*64; Write-Manifests
    Reject { & "$PSScriptRoot/Compare-VisualReferenceEvidence.ps1" -CurrentRoot $current -ReportPath (Join-Path $root 'wrong-hash.json') }
    $capture.imageSha256=$hash; $capture.image='../frame.png'; Write-Manifests
    Reject { & "$PSScriptRoot/Compare-VisualReferenceEvidence.ps1" -CurrentRoot $current -ReportPath (Join-Path $root 'escaped.json') }
    $capture.image='frame.png'; $capture.repeatPixelsEqual=$false; Write-Manifests
    Reject { & "$PSScriptRoot/Compare-VisualReferenceEvidence.ps1" -CurrentRoot $current -ReportPath (Join-Path $root 'unstable.json') }
    $capture.repeatPixelsEqual=$true; $manifest.status='in-progress'; Write-Manifests
    Reject { & "$PSScriptRoot/Compare-VisualReferenceEvidence.ps1" -CurrentRoot $current -ReportPath (Join-Path $root 'incomplete.json') }
    $manifest.status='structural-failure'; Write-Manifests
    Reject { & "$PSScriptRoot/Compare-VisualReferenceEvidence.ps1" -CurrentRoot $current -ReportPath (Join-Path $root 'failed-complete.json') }
    $manifest.status='structural-pass';$manifest.buildIdentity='wrong-build'; Write-Manifests
    Reject { & "$PSScriptRoot/Compare-VisualReferenceEvidence.ps1" -CurrentRoot $current -ReportPath (Join-Path $root 'wrong-build.json') }
    $manifest.buildIdentity='0.1.1-dev+'+('a'*40); Write-Manifests
    & "$PSScriptRoot/Export-VisualReferenceReview.ps1" -EvidenceRoot $baseline -OutputPath (Join-Path $root 'pending-review.json')
    Reject { & "$PSScriptRoot/Compare-VisualReferenceEvidence.ps1" -CurrentRoot $current -BaselineRoot $baseline -GateImages -ApprovalPath (Join-Path $root 'pending-review.json') -ReportPath (Join-Path $root 'unapproved.json') }
    Reject { & "$PSScriptRoot/Compare-VisualReferenceEvidence.ps1" -CurrentRoot $current -BaselineRoot $baseline -GateImages -ReportPath (Join-Path $root 'missing-approval.json') }
    foreach ($failedRoot in @($current,$baseline)) {
        $failurePath=Join-Path $failedRoot 'failure.json'
        '{}' | Set-Content -LiteralPath $failurePath
        Reject { & "$PSScriptRoot/Compare-VisualReferenceEvidence.ps1" -CurrentRoot $current -BaselineRoot $baseline -ReportPath (Join-Path $root 'recorded-failure.json') }
        Reject { & "$PSScriptRoot/Export-VisualReferenceReview.ps1" -EvidenceRoot $failedRoot -OutputPath (Join-Path $root 'failed-review.json') }
        Remove-Item -LiteralPath $failurePath
    }
    Write-Output 'Reference dimensions/checksums, incomplete-state rejection and read-only baseline contracts passed.'
} finally {
    $resolved = [IO.Path]::GetFullPath($root)
    if (-not $resolved.StartsWith($tempParent,[StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($resolved) -notlike 'forgeline-evidence-*') { throw 'Unsafe temporary cleanup path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
