# Haalt de Twemoji-SVG's op en zet per emoji uit src/Kniip/Assets/Emoji/emoji.json (ook huidskleuren)
# een <unified>.svg in twemoji-svg.zip. Daarmee tekent de editor emoji's als vector, op elke grootte scherp;
# het spritesheet blijft voor de kiezer. Draaien na fetch-emoji.ps1.
#
# Twemoji-afbeeldingen: (c) Twitter, Inc en andere bijdragers, CC-BY 4.0.

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$twemojiVersion = '15.1.0'

$root = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $root 'src\Kniip\Assets\Emoji'
$work = Join-Path ([IO.Path]::GetTempPath()) "kniip-twemoji-$twemojiVersion"
$svgDir = Join-Path $work "twemoji-$twemojiVersion\assets\svg"

if (-not (Test-Path $svgDir)) {
    New-Item -ItemType Directory -Force -Path $work | Out-Null
    $archive = Join-Path $work 'twemoji.tar.gz'
    Write-Host 'Twemoji downloaden...'
    Invoke-WebRequest -Uri "https://github.com/jdecked/twemoji/archive/refs/tags/v$twemojiVersion.tar.gz" -OutFile $archive -UseBasicParsing
    tar -xzf $archive -C $work "twemoji-$twemojiVersion/assets/svg"
}

# Twemoji laat voorloopnullen en meestal het variatieteken FE0F weg uit de bestandsnaam.
function Find-Svg([string]$unified) {
    $parts = $unified.ToLowerInvariant() -split '-' | ForEach-Object { $_.TrimStart('0') }
    $candidates = @(($parts -join '-'), (($parts | Where-Object { $_ -ne 'fe0f' }) -join '-'))
    foreach ($c in $candidates) {
        $path = Join-Path $svgDir "$c.svg"
        if (Test-Path $path) { return $path }
    }
    $null
}

$emoji = [IO.File]::ReadAllText((Join-Path $outDir 'emoji.json')) | ConvertFrom-Json
$codes = foreach ($e in $emoji) {
    $e.u
    if ($e.t) { foreach ($p in $e.t.PSObject.Properties) { $p.Value[0] } }
}

Add-Type -AssemblyName System.IO.Compression
$zipPath = Join-Path $outDir 'twemoji-svg.zip'
if (Test-Path $zipPath) { Remove-Item $zipPath }
$stream = [IO.File]::Open($zipPath, [IO.FileMode]::CreateNew)
$zip = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create)
$missing = New-Object System.Collections.Generic.List[string]
$count = 0
try {
    foreach ($code in ($codes | Select-Object -Unique)) {
        $path = Find-Svg $code
        if (-not $path) { $missing.Add($code); continue }
        $entry = $zip.CreateEntry("$code.svg", [IO.Compression.CompressionLevel]::Optimal)
        $writer = New-Object IO.StreamWriter($entry.Open(), (New-Object Text.UTF8Encoding $false))
        $writer.Write([IO.File]::ReadAllText($path))
        $writer.Dispose()
        $count++
    }
}
finally {
    $zip.Dispose()
    $stream.Dispose()
}

Write-Host "Klaar: $count SVG's naar $zipPath ($([math]::Round((Get-Item $zipPath).Length / 1MB, 1)) MB)"
if ($missing.Count -gt 0) {
    Write-Host "Zonder SVG (valt terug op het spritesheet): $($missing -join ', ')"
}
