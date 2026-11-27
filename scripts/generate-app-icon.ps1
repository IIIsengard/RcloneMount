# Regenerates src/RcloneMount/app.ico: a white "transfer cloud" on a violet tile.
# The design is docs/design/icon/colours/4-transfer-violet.svg and, for frames of
# 24 px and under, 4-transfer-violet-small.svg. Run manually after a design change;
# the build embeds the resulting file as the exe icon and as a resource.
#
# ICO format: 6-byte header + 16-byte directory entry per frame + PNG payloads.
# We emit multi-resolution frames so Explorer / taskbar / tray each pick a
# native size and the icon stays crisp instead of nearest-neighbor scaled.

Add-Type -AssemblyName System.Drawing

$repoRoot = Split-Path -Parent $PSScriptRoot
$outPath  = Join-Path $repoRoot 'src/RcloneMount/app.ico'
$sizes    = 16, 20, 24, 32, 40, 48, 64, 128, 256

function Get-Color([string]$hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }

# Same arguments as an SVG <rect> with rx.
function New-RoundedRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $d = $r * 2
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

# Shapes in each SVG's own coordinates: Box is the viewBox, Tile and Pill are
# x, y, width, height, radius; Circles are cx, cy, r; Arrows are x, y pairs.
$large = @{
    Box     = 512
    Tile    = 16, 16, 480, 480, 112
    Circles = (172, 262, 88), (270, 212, 122), (366, 286, 76)
    Pill    = 72, 262, 380, 138, 69
    # The SVG's translate(0,6) is already added to the y values.
    Arrows  = (204,196, 262,262, 226,262, 226,352, 182,352, 182,262, 146,262),
              (318,368, 260,302, 296,302, 296,212, 340,212, 340,302, 376,302)
}
$small = @{
    Box     = 16
    Tile    = 0, 0, 16, 16, 3.5
    Circles = (5.5, 8, 3), (8.5, 6.5, 4)
    Pill    = 1.5, 7.5, 13, 5.5, 2.75
    Arrows  = (6,6, 8,8.5, 7,8.5, 7,12, 5,12, 5,8.5, 4,8.5),
              (10,12.5, 8,10, 9,10, 9,6.5, 11,6.5, 11,10, 12,10)
}

function New-IconFrame([int]$size) {
    $art = if ($size -le 24) { $small } else { $large }
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g   = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode   = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.ScaleTransform($size / $art.Box, $size / $art.Box)

    $violet = Get-Color '#5B21B6'
    $x, $y, $w, $h, $r = $art.Tile
    $rect = New-Object System.Drawing.RectangleF $x, $y, $w, $h
    $gradient = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, (Get-Color '#8B5CF6'), $violet, 90
    # Without the flip, antialiased edge pixels wrap round to the other gradient colour.
    $gradient.WrapMode = [System.Drawing.Drawing2D.WrapMode]::TileFlipXY
    $tile = New-RoundedRect $x $y $w $h $r
    $g.FillPath($gradient, $tile)
    $tile.Dispose()
    $gradient.Dispose()

    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    foreach ($c in $art.Circles) {
        $cx, $cy, $cr = $c
        $g.FillEllipse($white, [float]($cx - $cr), [float]($cy - $cr), [float]($cr * 2), [float]($cr * 2))
    }
    $x, $y, $w, $h, $r = $art.Pill
    $pill = New-RoundedRect $x $y $w $h $r
    $g.FillPath($white, $pill)
    $pill.Dispose()
    $white.Dispose()

    $ink = New-Object System.Drawing.SolidBrush $violet
    foreach ($arrow in $art.Arrows) {
        $points = for ($i = 0; $i -lt $arrow.Count; $i += 2) {
            New-Object System.Drawing.PointF $arrow[$i], $arrow[($i + 1)]
        }
        $g.FillPolygon($ink, [System.Drawing.PointF[]]$points)
    }
    $ink.Dispose()

    $g.Dispose()
    return $bmp
}

function Convert-BitmapToPng([System.Drawing.Bitmap]$bmp) {
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    return $ms.ToArray()
}

# Build the frames + PNG payloads first so we know payload sizes before we
# write the directory (each entry needs its payload's byte size + offset).
$frames = @()
foreach ($size in $sizes) {
    $bmp = New-IconFrame $size
    $png = Convert-BitmapToPng $bmp
    $frames += [pscustomobject]@{ Size = $size; Png = $png }
    $bmp.Dispose()
}

# Assemble the ICO.
$out = New-Object System.IO.MemoryStream
$bw  = New-Object System.IO.BinaryWriter $out

# ICONDIR (6 bytes): reserved=0, type=1 (ICO), count.
$bw.Write([UInt16]0)
$bw.Write([UInt16]1)
$bw.Write([UInt16]$frames.Count)

# Directory entries start at offset 6; payloads start after all entries.
$dirEntrySize = 16
$dataOffset   = 6 + ($dirEntrySize * $frames.Count)

foreach ($f in $frames) {
    # width/height: 0 signals 256 in the ICO spec.
    $dim = if ($f.Size -ge 256) { [byte]0 } else { [byte]$f.Size }
    $bw.Write([byte]$dim)          # width
    $bw.Write([byte]$dim)          # height
    $bw.Write([byte]0)             # color palette (0 for 32bpp)
    $bw.Write([byte]0)             # reserved
    $bw.Write([UInt16]1)           # color planes
    $bw.Write([UInt16]32)          # bpp
    $bw.Write([UInt32]$f.Png.Length)
    $bw.Write([UInt32]$dataOffset)
    $dataOffset += $f.Png.Length
}

# Write payloads directly to the underlying stream — BinaryWriter.Write on a
# byte[] resolves ambiguously under PowerShell and can end up calling the
# single-byte overload, truncating each PNG to one byte.
foreach ($f in $frames) { $out.Write($f.Png, 0, $f.Png.Length) }

$bw.Flush()
$finalBytes = $out.ToArray()
[System.IO.File]::WriteAllBytes($outPath, $finalBytes)
$bw.Dispose()
$out.Dispose()

Write-Output "Wrote $outPath ($($finalBytes.Length) bytes, $($frames.Count) frames)"
