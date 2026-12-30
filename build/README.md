# Build Support

[Development](../docs/Development.md) describes setup and local validation. The [CI workflow](../.github/workflows/ci.yml) defines the complete required checks.

## Common tasks

Run from the repository root with PowerShell 7:

| Task | Command |
| --- | --- |
| Build and launch the Developer client | `pwsh ./build/Start-DevelopmentClient.ps1` |
| Build and qualify runtime assets | `pwsh ./build/Build-RuntimeAssets.ps1 -Mode build` |
| Validate project dependencies | `pwsh ./build/Validate-ProjectReferences.ps1` |
| Show the version of the checkout | `pwsh -c '. ./build/Versioning.ps1; Get-ProductVersion'` |
| Run the tests of one CI job | `pwsh ./build/Invoke-TestGroup.ps1 -Group Game` (or `Presentation`, `Rendering`, `Assets`) |
| Package the Public client | `pwsh ./build/Publish-PreAlpha.ps1 -Configuration Release -VerifyReproducible` |
| Package the Developer demo | `pwsh ./build/Publish-DeveloperDemo.ps1 -Configuration Release -VerifyReproducible` |

Reports and packages go under `artifacts/`. Repository-wide build configuration lives in [Directory.Build.props](../Directory.Build.props), [Directory.Packages.props](../Directory.Packages.props) and [global.json](../global.json).

## Authoring and qualification

`Author-ProductionSurfaces.py` rebuilds native 4096-pixel physical texture
masters (numpy/Pillow). Run `Refine-ProductionMeshes.py` followed by
`Author-IndustrialProps.py` to reproduce the corresponding manufactured
bevels and functional prop silhouettes. Run `Author-UnitRunningGear.py` after
the bevel pass for wheels, track belts and hollow barrels. See
[Production surfaces](../docs/ProductionSurfaceMasters.md).

`Author-Explosions.py` simulates the clouds of the explosion sheet (numpy/Pillow).
See [Layered explosions](../docs/BattlefieldEffectCatalog.md#layered-explosions).

`Export-VisualAssetInventory.ps1` exports source/runtime bindings, LODs, collision,
sockets and source texture dimensions from the compiled catalog.
`Invoke-RtsReferenceQualification.ps1` runs twelve resolution/zoom smoke cases
with isolated settings and flags display clamps. See [RTS visual reference
qualification](../docs/RtsVisualReferenceQualification.md) for acceptance limits.

`Invoke-ScalabilityQualification.ps1` captures the bounded CPU matrix, optional extended samples and opt-in native GPU reports. `Compare-ScalabilityReports.ps1` checks comparison metadata and produces advisory percentile/allocation deltas. See [Scalability qualification](../docs/ScalabilityQualification.md) for prerequisites and interpretation.

The optional [Blender authoring entrypoint](../tools/blender/README.md) lives under
`tools/blender/`. Its protocol contracts run without Blender in normal CI; native
export/compiler/idempotency qualification is available locally and through an
opt-in workflow on a provisioned authoring runner. It does not participate in
player startup or acquire Blender during build/publish.
