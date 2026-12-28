[CmdletBinding()]
param([Parameter(Mandatory)][string]$PublishRoot)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($PublishRoot)
foreach ($required in @('ForgeLine.Client.dll', 'ForgeLine.Game.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $required) -PathType Leaf)) { throw "Developer package assembly missing: $required" }
}
# Inspect metadata without invoking any product entry point or static capability factory.
$context = [System.Runtime.Loader.AssemblyLoadContext]::new("DeveloperBuild-$([Guid]::NewGuid())", $true)
try {
    foreach ($file in @(Get-ChildItem -LiteralPath $root -Filter 'ForgeLine.*.dll' -File)) {
        # Unloading is deferred by the runtime; inspect bytes without retaining a file lock.
        $stream = [IO.MemoryStream]::new([IO.File]::ReadAllBytes($file.FullName), $false)
        try { $assembly = $context.LoadFromStream($stream) }
        finally { $stream.Dispose() }
        $metadata = @($assembly.GetCustomAttributes([System.Reflection.AssemblyMetadataAttribute], $false))
        $variant = @($metadata | Where-Object Key -eq 'BuildVariant')
        $capability = @($metadata | Where-Object Key -eq 'DeveloperToolsEnabled')
        if ($variant.Count -ne 1 -or $variant[0].Value -cne 'Developer' -or
            $capability.Count -ne 1 -or $capability[0].Value -ine 'true') {
            throw "Refusing non-developer or contradictory assembly: $($file.Name)"
        }
    }
}
finally { $context.Unload() }
Write-Host 'Developer build metadata verified.'
