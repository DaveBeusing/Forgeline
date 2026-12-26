[CmdletBinding()]
param([Parameter(Mandatory)][string]$EvidenceRoot)
# One page with every picture below the evidence folder: a row per scene and daylight, a column per camera distance.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $EvidenceRoot).Path
$sheet = Join-Path $root 'contact-sheet.html'
if (Test-Path -LiteralPath $sheet) { throw 'The contact sheet already exists; existing evidence is never overwritten.' }
$pictures = foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -File -Filter 'manifest.json') {
    $manifest = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
    if ($manifest.status -ne 'structural-pass') { throw "Incomplete evidence: $($file.FullName)" }
    $request = Get-Content -LiteralPath "$($file.DirectoryName).request.json" -Raw | ConvertFrom-Json
    foreach ($capture in $manifest.captures) {
        [pscustomobject]@{
            Row = "$($capture.kind), $($request.daylight), $($capture.requestedQuality), $($capture.actualSurface.width) x $($capture.actualSurface.height)"
            Distance = [int][Math]::Round($capture.camera.distance)
            Image = [IO.Path]::GetRelativePath($root, (Join-Path $file.DirectoryName $capture.image)).Replace('\','/')
            Gpu = $capture.gpu.p95; Commit = $manifest.commit; Software = $manifest.software
        }
    }
}
if (-not $pictures) { throw 'The evidence folder contains no pictures.' }
$encode = { param($text) [Net.WebUtility]::HtmlEncode([string]$text) }
$culture = [Globalization.CultureInfo]::InvariantCulture
$distances = @($pictures.Distance | Sort-Object -Unique)
$html = [Text.StringBuilder]::new()
[void]$html.Append('<!doctype html><html lang="en"><meta charset="utf-8"><title>Reference pictures</title><style>' +
    'body{font:14px system-ui,sans-serif;margin:16px;background:#15181b;color:#e6e6e6}table{border-collapse:collapse;width:100%}' +
    'th,td{padding:4px;text-align:left;vertical-align:top}img{width:100%;display:block}a{color:inherit}</style>')
[void]$html.Append("<h1>Reference pictures</h1><p>Commit $(& $encode $pictures[0].Commit)</p><table><tr><th>Scene</th>")
foreach ($distance in $distances) { [void]$html.Append("<th>$distance m</th>") }
[void]$html.Append('</tr>')
foreach ($row in $pictures | Group-Object Row) {
    [void]$html.Append("<tr><th>$(& $encode $row.Name)</th>")
    foreach ($distance in $distances) {
        [void]$html.Append('<td>')
        foreach ($picture in $row.Group | Where-Object Distance -EQ $distance) {
            $time = if ($picture.Software) { 'software rendering, no timing' } elseif ($null -eq $picture.Gpu) { 'GPU time not measured' }
                else { "GPU p95 $(([double]$picture.Gpu).ToString('0.00', $culture)) ms" }
            $link = & $encode $picture.Image
            [void]$html.Append("<a href=`"$link`"><img src=`"$link`" alt=`"$(& $encode $row.Name), $distance m`" loading=`"lazy`"></a>$time")
        }
        [void]$html.Append('</td>')
    }
    [void]$html.Append('</tr>')
}
[void]$html.Append('</table></html>')
[IO.File]::WriteAllText($sheet, $html.ToString())
Write-Output "Contact sheet: $sheet"
