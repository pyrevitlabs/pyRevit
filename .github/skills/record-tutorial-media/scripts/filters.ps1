$script:HighlightColor = "0xE53935"
$script:FontFile = "C\:/Windows/Fonts/segoeuib.ttf"
$script:CaptionBox = "box=1:boxcolor=0x000000@0.78:boxborderw=14"

function Format-Number([string]$Text) {
    $value = 0.0
    if (-not [double]::TryParse($Text, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$value)) {
        throw "not a number: '$Text'"
    }
    return $value.ToString([Globalization.CultureInfo]::InvariantCulture)
}

function New-WorkDirectory([string]$Prefix) {
    $path = Join-Path ([IO.Path]::GetTempPath()) ($Prefix + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $path | Out-Null
    return $path
}

function New-TextFile([string]$Directory, [string]$Name, [string]$Text) {
    [IO.File]::WriteAllText((Join-Path $Directory $Name), $Text, (New-Object Text.UTF8Encoding($false)))
    return $Name
}

function Get-TextFilter([string]$TextFile, [string]$Position, [int]$FontSize, [string]$Extra = "") {
    return "drawtext=fontfile='$script:FontFile':textfile=${TextFile}:expansion=none:${Position}:fontsize=${FontSize}:fontcolor=white${Extra}"
}

function Invoke-FilterGraph([string]$Directory, [string[]]$Statements, [string[]]$Arguments) {
    Set-Content -Path (Join-Path $Directory "graph.txt") -Value ($Statements -join ";`n") -Encoding ASCII
    Push-Location $Directory
    try {
        & ffmpeg -loglevel error -y @Arguments
        if ($LASTEXITCODE -ne 0) { throw "ffmpeg failed with exit code $LASTEXITCODE" }
    } finally {
        Pop-Location
    }
}
