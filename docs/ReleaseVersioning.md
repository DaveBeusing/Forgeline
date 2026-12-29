# PR Versioning

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

FORGELINE assigns the PATCH when a pull request is merged into `master`.
This repository policy supersedes the automatic preview/RC allocation and
publication mapping introduced with Unified Versioning Standard 1.0, and the
later rule that every PR commits its own PATCH increment.

## How the number is found

PATCH is the number of integrations on `master`, that is the commits along the
first parents, plus `ForgeLineVersionOffset` from Directory.Build.props. Nothing
is written back: the same commit always has the same number, on every machine.

| Source | PATCH |
| --- | --- |
| A commit on `master` | its own position |
| A branch or a local change | the position after the last integration it contains |
| A shallow clone or an archive | `ForgeLineVersionPatch`, a stand-in without meaning |

`origin/master` of the clone decides what counts as integrated, so fetch before
you compare numbers. `Get-ProductVersion` in `build/Versioning.ps1` and
`build/Version.proj` apply the same rule to scripts and to local builds.

## Pull requests

A PR does not touch the version settings. It stays valid when another one is
merged first, and each merge gets a number of its own. CI rejects a PR that
changes MAJOR, MINOR or the offset. A `ForgeLineVersionPatch` that a branch
still raised under the former rule has no effect.

MAJOR/MINOR boundaries require a separate policy change that also sets the
offset. The history of `master` must never be rewritten, because the number
depends on it. PATCH never wraps beyond the .NET numeric metadata limit.

The offset continues the former numbers: 490 integrations and the offset 119
give 0.1.609, the version of `master` before this rule. Under the former rule
two PRs could be merged with the same number, for example #254 and #255 with
0.1.418 and #675 and #676 with 0.1.609.

## CI and metadata

CI has contents: read and performs no remote writes. The version-assignment
script only sets a local build environment variable. There is no automatic tag
creation, preview/RC reservation, publication claim or GitHub release job.
PR builds use X.Y.Z-pr.PR.RUN.ATTEMPT; master and manual validation builds use
X.Y.Z-dev. Run and attempt identify validation artifacts without consuming a
product version or claiming a published release.

Version and PackageVersion retain the full validation identity. AssemblyVersion
remains MAJOR.MINOR.0.0; FileVersion remains MAJOR.MINOR.PATCH.0.
InformationalVersion retains the full source SHA through the SDK. Package
checksums and source provenance remain in place. Existing tags and history are
preserved. CI artifacts remain available through the workflow's retention policy.

Release tags and GitHub releases, if wanted, require an explicit separate manual
release procedure. No release is published by a PR, master push or CI rerun.

## Validation

Version contracts cover concurrent PRs, integrations in any order, .NET limits,
equal numbers in scripts and MSBuild, PR/master identities and tag-free reruns.
The isolated repository test exercises the actual scripts and rejects any GitHub
transport call. Run:

```powershell
pwsh ./build/Test-Versioning.ps1
pwsh ./build/Test-VersionAllocation.ps1
pwsh ./build/Validate-SemVer.ps1 -BaseRef origin/master
```

The existing build, test, architecture, asset, smoke and match gates remain in CI.
This change does not modify simulation, rendering, native startup or game logic.
