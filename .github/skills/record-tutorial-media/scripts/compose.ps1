param([Parameter(Mandatory)][string]$In, [Parameter(Mandatory)][string]$Out, [Parameter(Mandatory)][string]$Steps, [int]$Crf = 27)
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "filters.ps1")

$source = (Resolve-Path $In).Path
$target = [IO.Path]::GetFullPath($Out)
$work = New-WorkDirectory "compose-"
$statements = New-Object System.Collections.ArrayList
$label = "0:v"
$index = 0

foreach ($line in Get-Content -Encoding UTF8 $Steps) {
    if (-not $line.Trim()) { continue }
    $field = $line.Split('|')
    $index++
    $next = "v$index"
    switch ($field[0]) {
        "caption" {
            $window = "enable='between(t,$(Format-Number $field[1]),$(Format-Number $field[2]))'"
            $file = New-TextFile $work "caption$index.txt" $field[3]
            $filter = Get-TextFilter $file "x=(w-text_w)/2:y=h-70" 26 ":${script:CaptionBox}:$window"
            [void]$statements.Add("[$label]$filter[$next]")
        }
        "box" {
            $x, $y, $w, $h = $field[1..4] | ForEach-Object { [int](Format-Number $_) }
            $window = "enable='between(t,$(Format-Number $field[5]),$(Format-Number $field[6]))'"
            [void]$statements.Add("[$label]drawbox=x=${x}:y=${y}:w=${w}:h=${h}:color=${script:HighlightColor}:t=3:$window[$next]")
        }
        "blur" {
            $x, $y, $w, $h = $field[1..4] | ForEach-Object { [int](Format-Number $_) }
            $radius = [math]::Max(1, [math]::Min(20, [math]::Floor([math]::Min($w, $h) / 4) - 1))
            $window = "enable='between(t,$(Format-Number $field[5]),$(Format-Number $field[6]))'"
            [void]$statements.Add("[$label]split[keep$index][cut$index]")
            [void]$statements.Add("[cut$index]crop=${w}:${h}:${x}:${y},boxblur=${radius}:3[soft$index]")
            [void]$statements.Add("[keep$index][soft$index]overlay=${x}:${y}:$window[$next]")
        }
        default { throw "unknown step '$($field[0])' in: $line" }
    }
    $label = $next
}
if ($index -eq 0) { throw "no steps in $Steps" }

Invoke-FilterGraph $work $statements @(
    "-i", $source, "-/filter_complex", "graph.txt", "-map", "[$label]",
    "-c:v", "libx264", "-preset", "veryfast", "-crf", $Crf, "-pix_fmt", "yuv420p", "-an", "-movflags", "+faststart", $target
)
Remove-Item -Recurse -Force $work
Write-Output $target
