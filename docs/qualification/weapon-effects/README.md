# Weapon-effect qualification (#547)

[Rendering guide](../../CombatIndustrialRendering.md) · [Portable summary](qualification.json)

These are supplementary local functional and cost observations. Named reference-machine timing remains open in #583, and image art/readability acceptance requires human review. Hardware identifiers, process identifiers and local artifact paths are excluded from these records.

The baseline DLLs and canonical images were built from `d5cd828c755c8bd1bb83f915b5703885d5112df9`; the compared CPU/current canonical DLLs were built from `8c6790b37652e56ce3bb30ac280d73c8dfe5b04f`. The corrected gallery was built from `9e0885a73dddb12e66e10b1b846d67682dfdbede`. The gallery-only correction changes its actor selection and frozen particle phase; it does not rename earlier measurements or imply that earlier DLLs were rebuilt from the corrected gallery commit.

`qualification.json` includes twelve canonical cases, eight rejected initial-gallery cases and eight corrected-gallery cases. Canonical Low/Medium pictures match the baseline pixels despite different scene/recipe fingerprints. The gallery adds twenty-two explicit functional effects and is a separate input. Its static costs do not establish peak natural firing performance. WARP requested Medium uses active Low capability fallback.

The four `cpu-live-*.json` records retain all 128 measured extraction rows, visibility/admission checks and authoritative control hashes. Each run starts a real match on the 6,009-object settled map with computer opponents disabled. Both observed and control matches receive the same synthetic elevated viewing sensor. The observed match adds 128 controlled existing `Impact` events every 32 ticks and executes the real extractor every tick: 512 warmup ticks followed by 4,096 measured ticks, with 128 recorded bursts. Spacing avoids retaining an unrepresentative stack of thousands of long-lived effects and permits exact 128-effect admission in both versions. This is a controlled live extraction workload, not a natural battle or a latency claim for every intervening tick.

The [shared probe source](live-extraction-probe.cs.txt) deliberately uses only APIs available on both versions. Its [standalone project](live-extraction-probe.csproj.txt) references already-built client assemblies. Build each source revision cleanly in its own worktree. Copy both text files into a separate temporary directory as `Program.cs` and `ForgeLine.WeaponEffectProbe.csproj`, then build the probe separately for each exact client bin:

```powershell
dotnet build ForgeLine.WeaponEffectProbe.csproj --configuration Release `
  "-p:QualifiedClientBin=$qualifiedClientBin" "-p:OutputPath=$probeOutput" `
  -p:AppendTargetFrameworkToOutputPath=false
Copy-Item (Join-Path $qualifiedClientBin '*.dll') $probeOutput -Force
Copy-Item (Join-Path $qualifiedClientBin 'maps') $probeOutput -Recurse
dotnet (Join-Path $probeOutput 'ForgeLine.WeaponEffectProbe.dll') $newOutputJson $exactSourceCommit
```

Provide absolute, separate `$qualifiedClientBin` and `$probeOutput` paths; the client Release bin is under `src/ForgeLine.Client/bin/Release/net10.0-windows/win-x64`. The probe rejects a mismatched assembly source identity and existing output file. Use the same probe source and ABBA order for both versions, retain failed attempts, and keep measured worktrees/build outputs unchanged throughout the runs. Initial probe setup attempts failed to compile an integer tick argument and then lacked copied map files; neither emitted timing records. The retained successful records use the corrected common source and complete dependencies.

For `cpu-material-query.json`, run the existing opt-in `WeaponImpactQueryQualificationTests` with `FORGELINE_WEAPON_IMPACT_MEASUREMENT_OUTPUT` pointing to a new output file. It compares the new bounded index with the presentation reference scan on identical 128-position batches, rather than comparing game versions.

Reproduce canonical pictures using `Invoke-RtsReferenceQualification.ps1 -Capture`, scene `BattleOpenField`, Low/Medium, CloseTactical, inspection distance 120 m, 1,920 × 1,080, 64 warmups, 512 samples and two repeated readbacks. Use the exact same validated runtime catalog for both versions and run before/after/after/before. For corrected gallery functional pictures use scene `WeaponEffectsGalleryV1`, both 40/120 m and 128 samples; run WARP separately at 640 × 360, three warmups and eight samples. The recipe preserves gallery effects at their authored one-tick phase; canonical scenes retain their existing priming. Do not silently substitute the gallery for canonical OpenField or compare different fixtures as identical payloads.
