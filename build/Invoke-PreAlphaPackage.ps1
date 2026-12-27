param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$OutputRoot = "artifacts/prealpha",
    [switch]$VerifyReproducible,
    [ValidateSet("Public", "Developer")]
    [string]$BuildVariant = "Public",
    [string]$RuntimeAssetRoot
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest
. "$PSScriptRoot/Versioning.ps1"
$developerTools = $BuildVariant -eq "Developer"
$developerProperty = "-p:ForgeLineEnableDeveloperTools=$($developerTools.ToString().ToLowerInvariant())"
$archiveSuffix = if ($developerTools) { "-developer-demo" } else { "" }
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
$buildVersion = if ($env:FORGELINE_BUILD_VERSION) { $env:FORGELINE_BUILD_VERSION } else { "$(Get-ProductVersion)-dev" }
Assert-BuildVersion -Version $buildVersion
$outputRootAbsolute = [System.IO.Path]::GetFullPath($OutputRoot, $repoRoot)
$allowedRoot = [System.IO.Path]::GetFullPath((Join-Path $repoRoot "artifacts")) + [System.IO.Path]::DirectorySeparatorChar
if (-not ($outputRootAbsolute + [System.IO.Path]::DirectorySeparatorChar).StartsWith($allowedRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Package output must remain inside repository artifacts."
}
# Refuse redirected output ancestors before any recursive cleanup below this root.
$outputAncestor = $outputRootAbsolute
while ($outputAncestor.Length -ge $allowedRoot.TrimEnd([IO.Path]::DirectorySeparatorChar).Length) {
    if (Test-Path -LiteralPath $outputAncestor) {
        $item = Get-Item -LiteralPath $outputAncestor -Force
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Package output cannot traverse a reparse point: $outputAncestor"
        }
    }
    $outputAncestor = Split-Path -Parent $outputAncestor
}
$archivePath = Join-Path $outputRootAbsolute "FORGELINE-$buildVersion$archiveSuffix-win-x64.zip"
foreach ($path in @($archivePath, "$archivePath.sha256", "$archivePath.provenance.json")) {
    if (Test-Path -LiteralPath $path) { throw "Artifact already exists: $path. Refusing replacement." }
}

$sourceRevision = (& git rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or $sourceRevision -notmatch '^[0-9a-f]{40}$') { throw "Full Git SHA required." }
$dirty = @(& git status --porcelain --untracked-files=normal)
if ($LASTEXITCODE -ne 0) { throw "Cannot inspect source cleanliness." }
if ($buildVersion -notmatch '-(dev|pr\.)' -and $dirty.Count) { throw "Published builds require a clean source tree." }
$sdk = (& dotnet --version).Trim()
if ($LASTEXITCODE -ne 0) { throw "Cannot identify SDK." }
$buildTime = [DateTimeOffset]::UtcNow.ToString("O")

$project = Join-Path $repoRoot "src/ForgeLine.Client/ForgeLine.Client.csproj"
$runtimeAssets = $null
$runtimeManifest = $null
$runtimeManifestHash = $null
$checklist = Join-Path $repoRoot "docs/PreAlphaVerificationChecklist.md"
$readme = Join-Path $repoRoot "README.md"

function Publish-Client {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Destination
    )

    if (Test-Path -LiteralPath $Destination) {
        Remove-Item -LiteralPath $Destination -Recurse -Force
    }

    New-Item $Destination -ItemType Directory -Force | Out-Null

    $publishArguments = @(
        "publish",
        $project,
        "--configuration", $Configuration,
        "--runtime", "win-x64",
        "--self-contained", "false",
        "-p:ContinuousIntegrationBuild=true",
        "-p:Deterministic=true",
        $developerProperty,
        "--output", $Destination
    )

    & dotnet @publishArguments

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }

    if ($developerTools) {
        & "$PSScriptRoot/Assert-DeveloperBuild.ps1" -PublishRoot $Destination
    }
    else {
        & "$PSScriptRoot/Assert-PublicBuild.ps1" -PublishRoot $Destination
    }
    & "$PSScriptRoot/Validate-ScenarioPackage.ps1" -PublishRoot $Destination
    & "$PSScriptRoot/Validate-UiFonts.ps1" -PublishRoot $Destination
    & "$PSScriptRoot/Test-WindowsApplicationIcon.ps1" -ClientPath (Join-Path $Destination 'ForgeLine.Client.exe')

    if (-not (Test-Path $runtimeAssets)) {
        throw "Compiled runtime assets are missing: $runtimeAssets"
    }

    $assetDestination = Join-Path $Destination "assets/runtime"
    New-Item $assetDestination -ItemType Directory -Force | Out-Null
    # Copy only qualified records; stale payloads, lock files and interrupted writes are never exported.
    $inputManifest = Join-Path $runtimeAssets "manifest.json"
    if ((Get-FileHash -LiteralPath $inputManifest -Algorithm SHA256).Hash -ne $runtimeManifestHash) {
        throw "Qualified runtime manifest changed before packaging."
    }
    Copy-Item -LiteralPath $inputManifest -Destination (Join-Path $assetDestination "manifest.json")
    if ((Get-FileHash -LiteralPath (Join-Path $assetDestination "manifest.json") -Algorithm SHA256).Hash -ne $runtimeManifestHash) {
        throw "Qualified runtime manifest changed during copying."
    }
    foreach ($record in $runtimeManifest.assets) {
        $assetPath = [IO.Path]::GetFullPath($record.runtimePath, $runtimeAssets)
        $targetPath = [IO.Path]::GetFullPath($record.runtimePath, $assetDestination)
        foreach ($bound in @(@($assetPath, $runtimeAssets), @($targetPath, $assetDestination))) {
            $prefix = $bound[1].TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
            if (-not $bound[0].StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Runtime record escapes its package root: $($record.id)"
            }
        }
        New-Item (Split-Path -Parent $targetPath) -ItemType Directory -Force | Out-Null
        Copy-Item -LiteralPath $assetPath -Destination $targetPath
        $copied = Get-Item -LiteralPath $targetPath
        if ($copied.Length -ne $record.runtimeBytes -or
            (Get-FileHash -LiteralPath $targetPath -Algorithm SHA256).Hash.ToLowerInvariant() -ne $record.runtimeHash) {
            throw "Qualified runtime asset changed during packaging: $($record.id)"
        }
    }
    Copy-Item (Join-Path $repoRoot "assets/RuntimeNotices.md") (Join-Path $Destination "RuntimeNotices.md") -Force
    foreach ($notice in @(Get-ChildItem -LiteralPath $repoRoot -File | Where-Object { $_.Name -match "^(LICENSE|NOTICE)(\.|$)" })) {
        Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $Destination $notice.Name)
    }

    Copy-Item $readme (Join-Path $Destination "README.md") -Force
    if ($developerTools) {
        Copy-Item (Join-Path $repoRoot "docs/DeveloperDemoReadme.md") (Join-Path $Destination "README.md") -Force
    }
    Copy-Item $checklist (Join-Path $Destination "PreAlphaVerificationChecklist.md") -Force

    # The same approved inputs and timestamp are reused for reproducibility.
    @{
        product = "FORGELINE"; productVersion = Get-ProductVersion
        version = $buildVersion; informationalVersion = "$buildVersion+$sourceRevision"
        sourceRevision = $sourceRevision; repository = "https://github.com/DaveBeusing/Forgeline"
        channel = if ($buildVersion.Contains('-')) { $buildVersion.Split('-')[1].Split('.')[0] } else { "stable" }
        buildTimeUtc = $buildTime; runId = $env:GITHUB_RUN_ID; runAttempt = $env:GITHUB_RUN_ATTEMPT
        runUrl = if ($env:GITHUB_RUN_ID) { "https://github.com/DaveBeusing/Forgeline/actions/runs/$env:GITHUB_RUN_ID" } else { $null }
        targetFramework = "net10.0-windows"; runtimeIdentifier = "win-x64"
        configuration = $Configuration; sdk = $sdk; sourceTreeClean = ($dirty.Count -eq 0)
        buildVariant = $BuildVariant; developerToolsEnabled = $developerTools
        runtimeAssetSignature = $runtimeManifest.contentSignature; runtimeAssetCompiler = $runtimeManifest.compilerVersion
        scenarioMaps = @(Get-ChildItem -LiteralPath (Join-Path $Destination 'maps') -Filter '*.flmap.json' -File | Sort-Object Name | ForEach-Object {
            @{ file = $_.Name; sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
        })
        scenarioMapSha256 = (Get-FileHash -LiteralPath (Join-Path $Destination "maps/central-divide.flmap.json") -Algorithm SHA256).Hash.ToLowerInvariant()
    } | ConvertTo-Json -Depth 10 | Set-Content (Join-Path $Destination "build-provenance.json") -Encoding utf8NoBOM

    $manifestPath = Join-Path $Destination "manifest.sha256"
    Get-ChildItem $Destination -File -Recurse |
        Where-Object { $_.FullName -ne $manifestPath } |
        Sort-Object FullName |
        ForEach-Object {
            $relative = [System.IO.Path]::GetRelativePath($Destination, $_.FullName).Replace("\", "/")
            $hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            "$hash  $relative"
        } |
        Set-Content $manifestPath -Encoding utf8NoBOM

    return $manifestPath
}

function Compare-PublishTrees {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Left,
        [Parameter(Mandatory = $true)]
        [string]$Right
    )

    $leftManifest = Get-Content (Join-Path $Left "manifest.sha256")
    $rightManifest = Get-Content (Join-Path $Right "manifest.sha256")
    $difference = Compare-Object $leftManifest $rightManifest

    if ($difference) {
        $difference | Format-Table | Out-String | Write-Error
        throw "Pre-alpha publish output is not reproducible."
    }
}

# Rebuild and qualify the same registered map contract before exporting client content.
& dotnet run --project (Join-Path $repoRoot 'tools/ForgeLine.MapCompiler/ForgeLine.MapCompiler.csproj') --configuration $Configuration -- --output (Join-Path $repoRoot 'artifacts/maps/package-central-divide.flmap.json') --qualification-output (Join-Path $repoRoot 'artifacts/maps/package-qualification.json')
if ($LASTEXITCODE -ne 0) { throw 'Registered scenario qualification failed before packaging.' }
& dotnet run --project (Join-Path $repoRoot 'tools/ForgeLine.MapCompiler/ForgeLine.MapCompiler.csproj') --configuration $Configuration -- --scenario split-basin --output (Join-Path $repoRoot 'artifacts/maps/package-split-basin.flmap.json') --qualification-output (Join-Path $repoRoot 'artifacts/maps/package-split-basin-qualification.json')
if ($LASTEXITCODE -ne 0) { throw 'Split Basin qualification failed before packaging.' }

# Default publishing builds an owned cache, including on a clean checkout. CI may supply
# the exact previously built/tested root; validate mode never touches sources or recompiles it.
$assetMode = if ($RuntimeAssetRoot) { "validate" } else { "build" }
$runtimeAssets = if ($RuntimeAssetRoot) { [IO.Path]::GetFullPath($RuntimeAssetRoot, $repoRoot) } else { Join-Path $outputRootAbsolute "compiled-assets" }
& "$PSScriptRoot/Build-RuntimeAssets.ps1" -Mode $assetMode -SourceRoot (Join-Path $repoRoot "assets/source") `
    -RuntimeRoot $runtimeAssets -QualificationOutput (Join-Path $outputRootAbsolute "asset-qualification.json") `
    -ProgressLog (Join-Path $outputRootAbsolute "asset-compilation.jsonl")
$runtimeManifest = Get-Content -LiteralPath (Join-Path $runtimeAssets "manifest.json") -Raw | ConvertFrom-Json
$runtimeManifestHash = (Get-FileHash -LiteralPath (Join-Path $runtimeAssets "manifest.json") -Algorithm SHA256).Hash
$publishDirectory = Join-Path $outputRootAbsolute "win-x64/publish"

if ($VerifyReproducible) {
    $verificationRoot = Join-Path $outputRootAbsolute "reproducibility"
    $first = Join-Path $verificationRoot "first"
    $second = Join-Path $verificationRoot "second"

    Publish-Client -Destination $first | Out-Null
    Publish-Client -Destination $second | Out-Null
    Compare-PublishTrees -Left $first -Right $second

    if (Test-Path -LiteralPath $publishDirectory) {
        Remove-Item -LiteralPath $publishDirectory -Recurse -Force
    }

    New-Item (Split-Path -Parent $publishDirectory) -ItemType Directory -Force | Out-Null
    Copy-Item $first $publishDirectory -Recurse -Force
    Remove-Item -LiteralPath $verificationRoot -Recurse -Force
}
else {
    Publish-Client -Destination $publishDirectory | Out-Null
}

& "$PSScriptRoot/Validate-UiSkinPackage.ps1" -PublishRoot $publishDirectory
& "$PSScriptRoot/Validate-UiAudio.ps1" -PublishRoot $publishDirectory
& "$PSScriptRoot/Validate-WorldAudio.ps1" -PublishRoot $publishDirectory

Compress-Archive -Path (Join-Path $publishDirectory "*") -DestinationPath $archivePath -CompressionLevel Optimal
$archiveHash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
"$archiveHash  $([System.IO.Path]::GetFileName($archivePath))" | Set-Content "$archivePath.sha256" -Encoding utf8NoBOM
Copy-Item (Join-Path $publishDirectory "build-provenance.json") "$archivePath.provenance.json"

Write-Output "$BuildVariant pre-alpha publish: $publishDirectory"
Write-Output "$BuildVariant pre-alpha archive: $archivePath"

}
finally { Pop-Location }
