# SageFramePacer, 2026. GPL-3.0-or-later.
# Summarize complete samples in a user-selected section of one diagnostic CSV.
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)] [string] $Path,
    [ValidateRange(0, 2147483647)] [int] $StartMs = 0,
    [ValidateRange(1, 2147483647)] [int] $EndMs = [int]::MaxValue
)
$ErrorActionPreference = 'Stop'
if ($StartMs -ge $EndMs) { throw 'EndMs must be greater than StartMs.' }
$rows = foreach ($row in (Import-Csv -LiteralPath $Path)) {
    $end = [long]$row.elapsed_ms
    $wall = [double]::Parse($row.interval_ms, [Globalization.CultureInfo]::InvariantCulture)
    if ($wall -le 0 -or !$row.cap) { throw 'Invalid SageFramePacer sample.' }
    if ($end -le $EndMs -and ($end - $wall) -ge $StartMs) {
        [pscustomobject]@{
            Cap = $row.cap
            WallMs = $wall
            ClientMs = [long]$row.client_ms
            Ticks = [long]$row.ticks
            Frames = [long]$row.frames
        }
    }
}
if (!$rows) { throw 'The time window contains no complete samples.' }
$rows | Group-Object Cap | ForEach-Object {
    $items = $_.Group
    $seconds = ($items | Measure-Object WallMs -Sum).Sum / 1000
    [pscustomobject]@{
        Cap = $_.Name
        Samples = $_.Count
        WallSeconds = [math]::Round($seconds, 3)
        ClientSeconds = ($items | Measure-Object ClientMs -Sum).Sum / 1000
        FPS = [math]::Round(($items | Measure-Object Frames -Sum).Sum / $seconds, 2)
        TicksPerSecond = [math]::Round(($items | Measure-Object Ticks -Sum).Sum / $seconds, 3)
    }
}
