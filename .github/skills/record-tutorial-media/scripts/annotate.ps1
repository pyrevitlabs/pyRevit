param([Parameter(Mandatory)][string]$In, [Parameter(Mandatory)][string]$Out, [Parameter(Mandatory)][string]$Steps, [int]$FontSize = 20, [int]$LineHeight = 34)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing
. (Join-Path $PSScriptRoot "filters.ps1")

$source = (Resolve-Path $In).Path
$target = [IO.Path]::GetFullPath($Out)
$image = [System.Drawing.Image]::FromFile($source)
$width = $image.Width
$height = $image.Height
$image.Dispose()

$tabWidth = 26
$tabHeight = 28
$work = New-WorkDirectory "annotate-"
$filters = New-Object System.Collections.ArrayList
$legend = New-Object System.Collections.ArrayList
$index = 0

foreach ($line in Get-Content -Encoding UTF8 $Steps) {
    if (-not $line.Trim()) { continue }
    $field = $line.Split('|')
    $index++
    switch ($field[0]) {
        "mark" {
            $number = $field[1]
            $x, $y, $w, $h = $field[2..5] | ForEach-Object { [int](Format-Number $_) }
            $tabX = if ($x + $w + $tabWidth -le $width) { $x + $w } elseif ($x - $tabWidth -ge 0) { $x - $tabWidth } else { $x }
            [void]$filters.Add("drawbox=x=${x}:y=${y}:w=${w}:h=${h}:color=${script:HighlightColor}:t=3")
            [void]$filters.Add("drawbox=x=${tabX}:y=${y}:w=${tabWidth}:h=${tabHeight}:color=${script:HighlightColor}:t=fill")
            $file = New-TextFile $work "number$index.txt" $number
            [void]$filters.Add((Get-TextFilter $file "x=${tabX}+(${tabWidth}-text_w)/2:y=${y}+(${tabHeight}-text_h)/2" $FontSize))
        }
        "legend" { [void]$legend.Add(("{0}  {1}" -f $field[1], $field[2])) }
        default { throw "unknown step '$($field[0])' in: $line" }
    }
}
if ($legend.Count -eq 0) { throw "no legend lines in $Steps" }

$stripHeight = 14 + $legend.Count * $LineHeight
$chain = New-Object System.Collections.ArrayList
[void]$chain.Add("pad=iw:ih+${stripHeight}:0:0:color=0x1B1B1B")
$chain.AddRange($filters)
for ($i = 0; $i -lt $legend.Count; $i++) {
    $file = New-TextFile $work "legend$i.txt" $legend[$i]
    $top = $height + 12 + $i * $LineHeight
    [void]$chain.Add((Get-TextFilter $file "x=18:y=${top}" $FontSize))
}

Invoke-FilterGraph $work @("[0:v]" + ($chain -join ",") + "[out]") @(
    "-i", $source, "-/filter_complex", "graph.txt", "-map", "[out]", "-frames:v", "1", "-update", "1", $target
)
Remove-Item -Recurse -Force $work
Write-Output $target
