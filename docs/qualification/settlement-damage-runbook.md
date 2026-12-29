# Settlement damage qualification sequence

This is the executable sequence for #549, not a record of successful qualification. The new asset/readiness/capture harnesses must first compile in an explicitly coordinated local slot. No damage exports, native captures or performance results are established merely by this document. Keep the earlier dirty-source functional evidence bound to its original file manifests.

## Slot and source preparation

Run from the #549 worktree. Root coordinates exclusive build, authoring, native and measurement slots with #550/#551. Before and after every slot retain a process inventory, exact HEAD, Git status and logs in a fresh `artifacts` directory. Do not start a second runner. Do not edit sources or build outputs during a running cohort. A running GitHub job does not block source work or another independent CI job.

```powershell
$ErrorActionPreference = 'Stop'
$env:PATH = (Resolve-Path ../.tools/dotnet).Path + ';' + $env:PATH
$stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssfff')
$run = Join-Path (Get-Location) "artifacts/549-qualification-$stamp"
New-Item -ItemType Directory -Path $run | Out-Null
Get-CimInstance Win32_Process | Where-Object {
    $_.Name -match '^(dotnet|ForgeLine.*|python|blender)\.exe$'
} | Select-Object ProcessId, Name, ExecutablePath, CommandLine |
    ConvertTo-Json -Depth 4 | Set-Content "$run/processes-before.json"
git rev-parse HEAD
git status --short
git var GIT_AUTHOR_IDENT
git var GIT_COMMITTER_IDENT
```

Both Git identities must be Dave Beusing's existing identity. Every native/capture/measurement result must identify the actual compiled assembly SHA and informational source version, the runtime catalog signature, requested/effective quality and actual surface dimensions. A dirty-source compile may diagnose a problem but cannot become a clean-head acceptance record by relabeling its log.

## 1. Small harness compile, then clean source commit

After the explicit slot handoff, first parse the PowerShell runner and compile the new C# fixtures. This does not require the 798 exported assets. Do not execute asset-dependent native facts in this step.

```powershell
$tokens = $null; $parseErrors = $null
[System.Management.Automation.Language.Parser]::ParseFile(
    (Join-Path (Get-Location) 'build/Qualify-SettlementDamageAssets.ps1'),
    [ref]$tokens, [ref]$parseErrors) | Out-Null
if ($parseErrors.Count) { throw ($parseErrors | Out-String) }
dotnet build tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj -c Release
if ($LASTEXITCODE) { throw 'Presentation fixture compilation failed.' }
dotnet test --project tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj -c Release --no-build -- `
    --filter-class '*SettlementBuildingTransitionsTests' --filter-class '*SettlementBuildingParticleOverlayTests' --parallel none
if ($LASTEXITCODE) { throw 'Nonnative transition/overlay regression failed.' }
dotnet test --project tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj -c Release --no-build -- `
    --filter-method '*EveryBuildingAppearanceHasDistinctDamageAssetsOutsideTheProceduralPalette' `
    --filter-method '*ProjectionUsesTheOriginalPlanIdentityAndPreservesPoseAndPicking' `
    --filter-method '*CpuResidencyRetainsUnchangedGenerationButSeparatesFactionsWithEqualRevisions' `
    --filter-method '*KnownRubbleChangesTheCopiedLocalShadowBoxAndGroundsTallCores' `
    --filter-method '*LocalShadowKnowledgeResetsAcrossSessionsAndRewinds' `
    --filter-method '*RewoundCopiedHistoryClearsActualPackedGpuStageWords' `
    --filter-method '*PackedStagesUseOriginalPlanSlotsRatherThanReorderedGpuItemPlaces' `
    --filter-method '*CardFieldKeepsOriginalItemPlacesAndAppendsAllThreeBuildingLooks' --parallel none
if ($LASTEXITCODE) { throw 'Nonnative stage/packing regression failed.' }
```

The two test invocations cover the14 nonnative transition, packing and overlay cases and exclude the asset-dependent test. Knowledge/destruction and independent0/20/seed831 golden probes remain part of the final integrated Game verification. Preserve failures and frozen source manifests. Fix actual compiler/contract failures before proceeding, review the diff, and commit the checked source under Dave. The authoring runner requires a clean input tree.

## 2. Two complete exports and intact byte proof

The existing settlement exporter is a standalone NumPy/Pillow exporter. It does not invoke Blender. The pinned Blender version remains relevant to other authored workflows; absence of Blender is not a reason to substitute a new settlement authoring pipeline. Use the already available real Python interpreter with NumPy and Pillow, not a WindowsApps launcher alias or a newly installed dependency.

```powershell
$python = 'C:\Program Files\WindowsApps\OpenAI.CodexPrimaryRuntime.v26-1130-87-0_26.1130.87.0_x64__3k8sg7r9htsxt\dependencies\python\python.exe'
pwsh ./build/Qualify-SettlementDamageAssets.ps1 `
    -OutputRoot "$run/assets" -PythonPath $python `
    -IntactBaseline a0396cdfc03361e0c17be1e05f37cd35116fb77f -PublishSource
if ($LASTEXITCODE) { throw 'Settlement asset qualification failed.' }
```

The runner executes the complete geometry contracts and two independent damage-only exports. Each run must contain exactly 522 state GLBs plus 276 section GLBs, their 798 manifests, and one report: 1,597 files. Every relative file/hash must match between runs. The independent committed baseline covers every original GLB, including LOD1/2, and binary texture. All original manifests, exports, materials and texture/mesh bytes are also inventoried before/after; Git must show no tracked source mutation during authoring. Committed JSON and working-tree JSON may differ by Git's checkout line-ending conversion, so the baseline's binary identity is kept separate from the complete working-tree before/after byte proof.

Publish only the verified derived `damage` directory. Existing mismatching output is an error, not permission to delete or overwrite it. Review size growth and commit the generated assets separately under Dave. Do not alter the original 105-model palette, original IDs, material or LOD distances.

## 3. Complete runtime compilation and native correctness

On the new clean generated-asset head, rebuild the compiler and test assembly. Native tests use `assets/runtime`; the output/progress records are unique to this run.

```powershell
dotnet build tools/ForgeLine.AssetCompiler/ForgeLine.AssetCompiler.csproj -c Release
if ($LASTEXITCODE) { throw 'Asset compiler build failed.' }
pwsh ./build/Build-RuntimeAssets.ps1 -Mode build -NoBuild `
    -QualificationOutput "$run/runtime-assets.json" -ProgressLog "$run/runtime-assets.jsonl"
if ($LASTEXITCODE) { throw 'Runtime asset compilation failed.' }
dotnet build tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj -c Release
if ($LASTEXITCODE) { throw 'Exact-head test build failed.' }
dotnet test --project tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj -c Release --no-build -- `
    --filter-class '*SettlementBuildingDamageRenderingTests' --filter-class '*SettlementBuildingTransitionsTests' `
    --filter-class '*SettlementBuildingParticleOverlayTests' --parallel none
if ($LASTEXITCODE) { throw 'Settlement source/state regressions failed.' }
dotnet test --project tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj -c Release --no-build -- `
    --filter-class '*SettlementDamageRuntimeReadinessTests' --parallel none
if ($LASTEXITCODE) { throw 'Complete damage-catalog native readiness failed.' }
dotnet test --project tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj -c Release --no-build -- `
    --filter-method '*CopiedSettlementStagesAndFactionSwitchUseTheSameCpuAndCardMeshes' `
    --filter-method '*WitnessedCollapseSectionsKeepMainShadowAndMovingRowsOnCpuAndCardPaths' --parallel none
if ($LASTEXITCODE) { throw 'CPU/card main-shadow-motion parity failed.' }
```

The coverage test reads all 798 actual GLBs/manifests, their hashes, IDs, material and LOD links, including all 276 section GLBs. The readiness fixture uses the existing complete-catalog `AllMesh` root and strict bindings, requires all mesh assets Ready with no fallbacks, and validates actual GPU index/48-byte vertex-corner data. Its post-readback memory includes test-owned copies and is not a runtime memory-budget claim. Native parity includes copied states, faction 1→2→1, same-faction rewind, session switch and moving collapse companions; main, strict shadow union and motion rows are separate assertions. Current GPU665 choose/count/write stage bindings must compile and execute, rather than silently falling back to CPU scenery.

### Decisions to review: bounded startup preparation

The original128MiB default measures serialized visual payload admitted during startup preparation. On clean historical79ea7194 it rejected the complete catalog before any mesh publication. Read-only dependency closure and actual container payload-length headers measured121,346,593bytes without the new damage meshes and224,594,413bytes with them on the283 asset input. All798 states/sections/LODs therefore require a bounded256MiB startup default, as permitted by the measurement rule in#533. The dependency roots, strict bindings,4,096-asset plan limit,16MiB per-container limit,4MiB preparation steps and4ms step time remain unchanged. Explicit small-payload limits still reject a closure one byte too large; an exact-fit closure succeeds. Container and pinned-residency failure tests retain their original conditions.

This serialized-payload allowance is not a GPU resident or process-memory budget and is not a#549 reference-machine acceptance target. Record decoded prepared arrays, deduplicated vertex/index pools, pinned GPU resources, allocator heaps, managed observations and retirement separately; these views overlap and must not be blindly summed. Validation readbacks and test-owned copies begin only after the native Ready checkpoint and must remain a separate cohort. Refresh the actual closure and ownership evidence after any master/asset integration; historical224,594,413bytes must not be relabeled as the current integrated catalog.

After the d2cd3d94 infantry-master integration, exact deaafded preparation measured236,393,323bytes and passed the256MiB startup guard; the separate existing96MiB fully pinned resident policy then rejected publication. That historical failure motivated the separately measured192MiB policy below. The same run found196,903,080bytes of pool backing capacity still reachable from an explicitly retained disposed store. Vertex lookup is only needed during construction: freezing now detaches that lookup in constant time, and final clearing drops pool metadata capacities. Published vertex/index values and ordinary list growth capacity remain unchanged. Two-generation corner/streaming/lifetime and explicit budget regressions passed29/29 on the frozen precommit source. These observations do not establish a reference-machine memory or frame-budget pass.

Exact5f516bae remeasurement confirmed retired pool backing of108bytes and a conservative logical fully pinned requirement of186,295,104bytes:115,098,192pooled vertex bytes,18,039,168index bytes,2,809,200unpooled vertex bytes and50,348,544texture mip bytes. The separately bounded fully pinned default is therefore192MiB (201,326,592bytes), leaving15,031,488bytes over that upper bound; runtime aliases may reduce actual usage. Explicit lower budgets still fail when exhausted. The limit counts logical pinned mesh/mip bytes, not allocator alignment or heap residency, and excludes separately bounded skin/clip caches, staging, targets and shared catalog ownership. It changes neither streaming/frame budgets nor the4,096-asset/16MiB-container/strict-readiness guards. Reference-machine aggregate RAM/VRAM and frame acceptance remain open. Subsequent native Ready/byte/state/image and real-command results must use their exact new source identity and the unchanged qualified catalog signature.

After integrating the view cards of master 6b8ee61e, the complete catalog of 2,478 assets measured 255,689,939 serialized payload bytes and a conservative logical fully pinned requirement of 205,589,016 bytes: 115,093,008 pooled vertex bytes, 18,038,808 index bytes, 2,809,200 unpooled vertex bytes and 69,648,000 texture mip bytes. The startup allowance stays at 256 MiB. The pinned default is now 224 MiB, because 192 MiB no longer holds the additional card textures. This measurement ran on a software adapter and is not a reference-machine memory result. Damaged stages have no view card and keep their last mesh at a distance.

Native parity also checks stage tint and actual motion matrices. The GPU look bake applies the copied stage multiplier as well as item tint. Falling sections have distinct stable reserved presentation IDs and explicit transform-motion metadata, never newly allocated simulation entities. Their private copied-part world keeps the previous pose, resetting history for source/session/faction/rewind or resumed admission; it owns no live simulation or full intelligence/knowledge reference. Static decorations keep their previous behavior. Fixtures publish chunk revisions consistently with production knowledge capture. The strict main/shadow/motion assertions and original tolerances remain intact.

Exact clean a9ca728d subsequently passed29 residency/pool cases, complete All798 native readiness and two strict native state/section cases (32cases total, no skips). All2,145 catalog meshes became Ready; every damage variant was checked, including2,656,686 GPU-indexed corners byte-identical to source. Logical resident mesh135,946,560bytes plus mip50,348,544bytes totaled186,295,104bytes. Retired managed pool backing was108bytes after the last owner released. Those logical and backing-array values remain separate from allocator, native resource, GPU residency and process observations. The same source produced52 native1920×1080 Low/Medium images with strict repeat equality. These are functional results; human/reference readability and frame/memory acceptance remain open. The integrated catalog signature is6719224bf45cbe7473c8112a059a4d65259047c2126f0a9d798fe1453af43695.

## 4. All-family visual captures

Use a fresh native slot after runtime correctness. A successful image capture is input for visual review, not automatic acceptance of state readability.

```powershell
$env:FORGELINE_SETTLEMENT_CAPTURE_OUTPUT = "$run/families-native"
$env:FORGELINE_SETTLEMENT_CAPTURE_WARP = $null
try {
    dotnet test --project tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj -c Release --no-build -- `
        --filter-class '*SettlementDamageFamilyCaptureTests' --parallel none
    if ($LASTEXITCODE) { throw 'All-family capture failed.' }
} finally {
    $env:FORGELINE_SETTLEMENT_CAPTURE_OUTPUT = $null
    $env:FORGELINE_SETTLEMENT_CAPTURE_WARP = $null
}
```

Expect 52 images: 13 forms ×120/420m ×requested Low/Medium, each showing all four copied final states. The manifest records actual surface size, camera, effective profile, software flag, stable fixture positions and source/catalog signatures. Images must repeat byte-for-byte after detail settlement and contain no fallback meshes. Inspect holes, exposed floors, roofs, grounded low debris and the tall 40% core at both distances. WARP may be run separately with `FORGELINE_SETTLEMENT_CAPTURE_WARP=1`, but its effective Low downgrade cannot establish Medium/reference-hardware acceptance. Human review of all forms remains explicit.

## 5. Genuine ten-collapse event and frame qualification

`SettlementDamagePerformanceQualificationTests` is a separately coordinated opt-in fixture; compile it before enabling its output variable. It writes `qualification.json` inside a fresh output directory. Its first workload uses ten small one-section wood houses and does not establish a forty-section large-block budget. Its protocol must remain an actual command-driven finite event, with no replaced health mutation or reset witness times:

The first actual version1 episode on clean99330241 used ten regular guns with two rounds each. All ten command objects were accepted, ten collapses were witnessed and observer-free replay matched the authoritative state at tick184. Two houses collapsed at tick35 and eight at tick76:41ticks/2.0467423seconds, so the ten-per-second gate **failed**. Maximum scheduling lag was0.0019342seconds; no rate or age assertion was relaxed. Two earlier attempts were setup-only failures before any measured episode and are not cohort results.

Version2 is a new workload: each target receives one command selecting two distinct regular guns, one round per gun. Twenty gun actors replace the earlier ten-gun roster; total requested rounds remain twenty. Guns start135/145m east of their assigned targets. The original factory-transform, civil-footprint and36m blast-plus-dispersion safety assertions remain. Unit health, weapon parameters, seed, stock settings, rate gates and witnessed ages remain unchanged. New actors alter RNG assignment and render/snapshot payloads, so this fixture uses a new composition key, command-control hash and fresh intact/active/final controls. Version1 evidence remains a failed historical workload, never a version2 baseline or pass. The report separates ten accepted command objects from twenty accepted artillery units (the API's `AcceptedTargetCount` counts units), records each target-to-two-gun grouping and rejected unit count, and rebuilds the exact version2 fixture for replay. Version2 must still prove the actual20tick/1second window in a coordinated fresh run; source preparation alone establishes no pass.

1. Use seed2026, ten deterministic settlement targets, production artillery/scout units and the normal copied presentation extractor. Keep original IDs, command parameters and participant/stock settings fixed across repetitions.
2. Warm 64 intact frames with the simulation tick frozen. Only then submit ten real `FireMissionCoordinate` commands and begin the 20Hz wallclock-driven simulation/render loop. No collapse lifetime is consumed by warmup.
3. Record actual authoritative stage transitions and copied `WitnessedAtTick`; require ten rubble transitions within at most20 ticks. Also report the real wallclock interval and scheduler catch-up. Failing the rate condition fails the fixture rather than shifting ages.
4. Separate intact, active finite event and final cohorts. Never count final-state frames as active because a finite event produced fewer than512 frames. If repetitions are needed, run complete fresh runtimes with the same commands/seed and report their per-episode counts and age distributions.
5. Map `IGraphicsFrameObservation.LastSubmittedFence` to the original sample phase/tick and later query `TryGetPassTimings(fence)` exactly once. Exclude warmup fences. Drain only after the measured phase; no `WaitForIdle`, capture readback, JSON serialization or authoritative hashing inside the measured frame loop.
6. Report simulation/observer, preparation, render submission including Present/fence reuse, total/world/particle GPU passes, active sections/particles, allocations and resource/residency peaks separately. Actual Low/Medium1080p and120/420m must be recorded. A small isolated geometry fixture does not establish full-match frame acceptance; the integrated scene/reference-machine remainder must remain visible.

The intended invocation, once the fixture is compiled and Root grants the isolated measurement slot, is:

```powershell
$env:FORGELINE_SETTLEMENT_TRANSITION_QUALIFICATION_OUTPUT = "$run/ten-collapse"
try {
    dotnet test --project tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj -c Release --no-build -- `
        --filter-class '*SettlementDamagePerformanceQualificationTests' --parallel none
    if ($LASTEXITCODE) { throw 'Ten-collapse qualification failed.' }
} finally { $env:FORGELINE_SETTLEMENT_TRANSITION_QUALIFICATION_OUTPUT = $null }
```

For the first coordinated workload validation before handing the machine to another issue, use the separate `ValidateFirstRealTenCollapseCommandEpisodeWithoutRestartingAges` method with the same output variable and `FORGELINE_SETTLEMENT_TRANSITION_FIRST_ONLY=1`. It runs one fresh Medium120m episode with all actual rate, timing and replay controls intact and records that the twelve-episode matrix was not run. Clear both variables afterward. The original complete three-repetition Low/Medium by120/420m fact remains separate and unchanged in scope.

## 6. Integration and final acceptance

Integrate#549 first, then#550, then#551 in separate PRs and complete CI gates. The external infantry-model PR moved master to d2cd3d94/PATCH604 while#549 was being qualified; normally merge that master into#549 under Dave, retain schema24→25, and use one PATCH605 against that base. If master changes again, resolve the PATCH from its actual version. Later#550 takes schema26 and then#551 schema27, each with its own single PATCH against its eventual master. Historical283/79ea source and catalog evidence remains unchanged. Preserve both scenery/building copied views, RuntimeIdentity, owner reductions, stable-ID parity, complete appended-look metadata arrays and explicit merged GPU bindings during the later integrations. Reprobe independent current schema goldens after integration; do not relabel historical24/23 hashes or remove unrelated domains to make them match.

Run the complete current `docs/Development.md` and `.github/workflows/ci.yml` canonical sequence on the final clean committed head, including full solution modules serially, reproducible Public and DeveloperDemo packages, recovery/startup boundaries, and the natural seed2026 terminal match with stock unchanged and `--require-terminal`. Use unique package output roots. Push/PR/merge remains coordinated with Root; all full exact-head remote workflows and branch requirements must pass. Keep human/reference-machine remainders explicitly in #583, without publishing local hardware identifiers or absolute artifact paths.
