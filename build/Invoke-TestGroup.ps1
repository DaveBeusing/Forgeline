# Runs the complete test projects of one CI job, one module at a time.
# -Verify checks that every test project of the solution belongs to exactly one group and that CI runs every group.
[CmdletBinding()]
param([string]$Group, [switch]$Verify)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$groups = [ordered]@{
    Game         = @('Core', 'Ecs', 'Jobs', 'Input', 'World', 'Simulation', 'Navigation', 'Logistics', 'Platform.Windows', 'Game')
    Presentation = @('Presentation')
    Rendering    = @('Graphics', 'Client')
    Assets       = @('Assets')
}
if ($Verify) {
    $solution = Get-Content (Join-Path $repository 'ForgeLine.sln') -Raw
    $expected = @([regex]::Matches($solution, '"tests\\[^"]*\\ForgeLine\.([^"\\]+)\.Tests\.csproj"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object)
    $actual = @($groups.Values | ForEach-Object { $_ } | Sort-Object)
    if ($expected.Count -eq 0) { throw 'The solution lists no test projects.' }
    $difference = @(Compare-Object $expected $actual)
    if ($difference.Count) { throw "Test groups differ from ForgeLine.sln: $(($difference | ForEach-Object { "$($_.InputObject) $($_.SideIndicator)" }) -join ', ')" }
    $workflow = Get-Content (Join-Path $repository '.github/workflows/ci.yml') -Raw
    foreach ($name in $groups.Keys) {
        if ([regex]::Matches($workflow, "Invoke-TestGroup\.ps1 -Group $name\b").Count -ne 1) { throw "CI must run the test group $name exactly once." }
    }
    Write-Host "All $($expected.Count) test projects run in exactly one of $($groups.Count) groups."
    return
}
if (-not $groups.Contains($Group)) { throw "Unknown test group '$Group'. Choose one of $($groups.Keys -join ', ')." }
# Run the remaining projects after a failure too, so that one run shows everything that is broken.
$failed = @()
foreach ($name in $groups[$Group]) {
    Write-Host "Testing ForgeLine.$name.Tests"
    & dotnet test --project (Join-Path $repository "tests/ForgeLine.$name.Tests/ForgeLine.$name.Tests.csproj") --configuration Release --no-build
    if ($LASTEXITCODE -ne 0) { $failed += $name }
}
if ($failed.Count) { throw "Failed test projects: $($failed -join ', ')" }
