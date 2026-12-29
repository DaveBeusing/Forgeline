# Exercise actual scripts in an isolated repository; no remote/tag writes allowed.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$temporary = Join-Path ([IO.Path]::GetTempPath()) ("version-allocation-" + [guid]::NewGuid().ToString('N'))
$shallow = "$temporary-shallow"
$names = @('GITHUB_EVENT_NAME','GITHUB_EVENT_PATH','GITHUB_RUN_ID','GITHUB_RUN_ATTEMPT','GITHUB_ENV','FORGELINE_BUILD_VERSION')
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
function gh { throw 'Version scripts must never call GitHub.' }
function Run-Git([string[]]$Arguments) {
    & git @Arguments | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "git $Arguments failed." }
}
function Add-Commit([string]$Name) {
    $Name | Set-Content "$Name.txt"
    Run-Git @('add', "$Name.txt")
    Run-Git @('commit', '--quiet', '-m', $Name)
}
# What git fetch leaves behind after somebody merged on GitHub.
function Publish-Master { Run-Git @('update-ref', 'refs/remotes/origin/master', 'refs/heads/master') }
function Merge-Branch([string]$Name) {
    Run-Git @('checkout', '--quiet', 'master')
    Run-Git @('merge', '--quiet', '--no-ff', '--no-edit', $Name)
    Publish-Master
}
function Assert-Patch([long]$Expected, [string]$Ref = 'HEAD') {
    $actual = Get-ProductVersion -Ref $Ref -Repository (Get-Location).Path
    if ($actual -ne "0.1.$Expected") { throw "Expected 0.1.$Expected for $Ref, received $actual." }
}
function Assert-MSBuildPatch([long]$Expected) {
    $settings = Read-VersionSettings (Get-Content Directory.Build.props -Raw)
    $answer = (& dotnet msbuild build/Version.proj -nologo -t:GetProductVersion -getTargetResult:GetProductVersion `
        "-p:ForgeLineMajorMinor=$($settings.Major).$($settings.Minor)" "-p:ForgeLineOffset=$($settings.Offset)" "-p:ForgeLineFallbackPatch=$($settings.Patch)") -join "`n"
    if ($LASTEXITCODE -ne 0) { throw "MSBuild version target failed: $answer" }
    $actual = ($answer | ConvertFrom-Json).TargetResults.GetProductVersion.Items[0].Identity
    if ($actual -ne "0.1.$Expected") { throw "MSBuild built 0.1.$Expected as $actual." }
}
function Assert-Rejected([scriptblock]$Action, [string]$Message) {
    $rejected = $false
    try { & $Action } catch { $rejected = $true }
    if (-not $rejected) { throw $Message }
}
New-Item -ItemType Directory -Path "$temporary/build" | Out-Null
foreach ($file in 'Versioning.ps1','Version.proj','Validate-SemVer.ps1','Set-BuildVersion.ps1') {
    Copy-Item "$PSScriptRoot/$file" "$temporary/build/$file"
}
$props = Get-Content "$PSScriptRoot/../Directory.Build.props" -Raw
$props = [regex]::Replace($props, '(?<=<ForgeLineVersion(Major)>)[0-9]+', '0')
$props = [regex]::Replace($props, '(?<=<ForgeLineVersion(Minor)>)[0-9]+', '1')
$props = [regex]::Replace($props, '(?<=<ForgeLineVersion(Patch)>)[0-9]+', '100')
$props = [regex]::Replace($props, '(?<=<ForgeLineVersionOffset>)-?[0-9]+', '100')
Set-Content "$temporary/Directory.Build.props" $props -NoNewline
Push-Location $temporary
try {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $null) }
    Run-Git @('init','--quiet')
    Run-Git @('symbolic-ref','HEAD','refs/heads/master')
    foreach ($setting in @(@('core.autocrlf','false'), @('commit.gpgsign','false'), @('user.name','Version test'), @('user.email','version@example.invalid'))) {
        Run-Git (@('config') + $setting)
    }
    Run-Git @('add','.')
    Run-Git @('commit','--quiet','-m','Base')
    Publish-Master
    . ./build/Versioning.ps1
    Assert-Patch 101
    Assert-MSBuildPatch 101

    # Two PRs start from the same master. Neither prepares a number, however many commits it has.
    foreach ($branch in 'first', 'second') {
        Run-Git @('checkout','--quiet','-b',$branch,'refs/remotes/origin/master')
        Add-Commit "$branch-one"
        Add-Commit "$branch-two"
        Assert-Patch 102
        Assert-MSBuildPatch 102
        ./build/Validate-SemVer.ps1 -BaseRef refs/remotes/origin/master
    }
    # The second one stays valid as it is after the first merge, and both get their own number.
    Merge-Branch first
    $firstIntegration = (& git rev-parse HEAD).Trim()
    Assert-Patch 102
    Assert-MSBuildPatch 102
    ./build/Validate-SemVer.ps1 -BaseRef refs/remotes/origin/master -HeadRef second
    Merge-Branch second
    Assert-Patch 103
    Assert-MSBuildPatch 103
    # An integration keeps its number when master moves on.
    Assert-Patch 102 $firstIntegration
    # A branch that merges master again gets the number after the current one.
    Run-Git @('checkout','--quiet','-b','third',$firstIntegration)
    Add-Commit 'third-one'
    Assert-Patch 103
    Run-Git @('merge','--quiet','--no-edit','refs/remotes/origin/master')
    Assert-Patch 104
    Assert-MSBuildPatch 104

    # A PATCH that a branch still prepared under the former policy has no effect.
    $text = Get-Content Directory.Build.props -Raw
    $text.Replace('<ForgeLineVersionPatch>100<', '<ForgeLineVersionPatch>101<') | Set-Content Directory.Build.props -NoNewline
    Run-Git @('commit','--quiet','-am','Former policy')
    ./build/Validate-SemVer.ps1 -BaseRef refs/remotes/origin/master
    Assert-Patch 104
    $text.Replace('<ForgeLineVersionOffset>100<', '<ForgeLineVersionOffset>101<') | Set-Content Directory.Build.props -NoNewline
    Run-Git @('commit','--quiet','-am','Changed offset')
    Assert-Rejected { ./build/Validate-SemVer.ps1 -BaseRef refs/remotes/origin/master } 'A changed offset was accepted.'
    # HeadRef is authoritative, not the working tree.
    ./build/Validate-SemVer.ps1 -BaseRef refs/remotes/origin/master -HeadRef HEAD~1
    Run-Git @('reset','--quiet','--hard','HEAD~2')

    '{"number":42}' | Set-Content event.json
    $env:GITHUB_EVENT_NAME = 'pull_request'
    $env:GITHUB_EVENT_PATH = Join-Path $temporary 'event.json'
    $env:GITHUB_RUN_ID = '123'
    $env:GITHUB_RUN_ATTEMPT = '1'
    $env:GITHUB_ENV = Join-Path $temporary 'identity.txt'
    ./build/Set-BuildVersion.ps1
    if ((Get-Content $env:GITHUB_ENV -Raw).Trim() -ne 'FORGELINE_BUILD_VERSION=0.1.104-pr.42.123.1') { throw 'PR identity mismatch.' }
    $env:GITHUB_RUN_ATTEMPT = '2'
    ./build/Set-BuildVersion.ps1
    Assert-Patch 104
    Run-Git @('checkout','--quiet','master')
    $env:GITHUB_EVENT_NAME = 'push'
    ./build/Set-BuildVersion.ps1
    if ((Get-Content $env:GITHUB_ENV | Select-Object -Last 1) -ne 'FORGELINE_BUILD_VERSION=0.1.103-dev') { throw 'Master identity mismatch.' }
    if (@(& git tag --list).Count) { throw 'Unexpected automatic tag.' }

    # Without history nothing can be counted; the tracked PATCH stands in.
    Run-Git @('clone','--quiet','--depth','1',"file:///$($temporary.Replace('\','/').TrimStart('/'))",$shallow)
    Push-Location $shallow
    try {
        Assert-Patch 100
        Assert-MSBuildPatch 100
    }
    finally { Pop-Location }
    Write-Host 'Numbers by integration, concurrent PRs, MSBuild parity, PR/master identities and tag-free reruns passed.'
} finally {
    Pop-Location
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    Remove-Item Function:gh
    # Only remove the unique test-owned temporary directories.
    foreach ($owned in $temporary, $shallow) {
        if ((Test-Path -LiteralPath $owned) -and [IO.Path]::GetFullPath($owned).StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))) {
            Remove-Item -LiteralPath $owned -Recurse -Force
        }
    }
}
