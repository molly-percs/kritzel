<#
.SYNOPSIS
Draws the kritzel icon and writes it as src\Kritzel.App\Assets\kritzel.ico.

.DESCRIPTION
kritzel's writing feather, in white, on a rounded square that runs diagonally
from navy at the top left through indigo into plum at the bottom
right. The feather is the one the Amanu icon had —
Lucide's "feather" (ISC licence, see Licenses\Lucide.txt): an outline, a
shaft and one vane stroke, two units wide with round ends on a 24-unit grid —
drawn here as vectors, so every size is drawn on its own and comes out crisp,
rather than being shrunk from a picture.

Below 32 pixels the strokes are a little heavier and the feather a little
larger in its tile: drawn to scale, a two-unit stroke is barely more than one
pixel at 16 and greys out against the navy. At 16 and 20 the vane is left
out; there its three pixels of room ran the shaft, vane and outline into one
grey blot, and outline and shaft alone still read as a feather.

The sizes below 256 are stored as 32-bit bitmaps and 256 as PNG, the layout
every reader of .ico files understands. Running the script again gives the
same file.

.PARAMETER Variant
The background. Plum, the one kritzel ships, runs corner to corner from navy
through indigo into plum. The other two, kept for comparison, run from indigo
at the top into navy at the bottom; Magenta adds a magenta glow at the top right, Quiet adds none.

.PARAMETER Preview
A folder to also write each size to as PNG, and the sizes up to 24 blown up
eight times, for looking at.
#>
[CmdletBinding()]
param(
    [string]$Output = (Join-Path $PSScriptRoot "..\src\Kritzel.App\Assets\kritzel.ico"),
    [ValidateSet("Quiet", "Plum", "Magenta")]
    [string]$Variant = "Plum",
    [string]$Preview
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

# The colours of Brand.cs.
$navy = [System.Drawing.Color]::FromArgb(255, 0x21, 0x2B, 0x55)
$indigo = [System.Drawing.Color]::FromArgb(255, 0x3C, 0x43, 0x70)
$plum = [System.Drawing.Color]::FromArgb(255, 0x88, 0x33, 0x69)
$magenta = [System.Drawing.Color]::FromArgb(255, 0xE5, 0x00, 0x64)
$white = [System.Drawing.Color]::White
$sizes = 16, 20, 24, 32, 40, 48, 64, 256

function New-RoundedSquare([float]$x, [float]$y, [float]$side, [float]$radius) {
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $d = 2 * $radius
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $side - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $side - $d, $y + $side - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $side - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $path
}

# An arc by its centre, as SVG arcs resolve to: GDI+ wants the bounding square
# and angles clockwise from three o'clock, which on a y-down grid is how the
# angles below are measured.
function Add-Arc([System.Drawing.Drawing2D.GraphicsPath]$path, [float]$cx, [float]$cy, [float]$r, [float]$start, [float]$sweep) {
    $path.AddArc($cx - $r, $cy - $r, 2 * $r, 2 * $r, $start, $sweep)
}

# Lucide's feather on its 24-unit grid:
#   M12.67 19 a2 2 0 0 0 1.416-.588 l6.154-6.172 a6 6 0 0 0-8.49-8.49
#   L5.586 9.914 A2 2 0 0 0 5 11.328 V18 a1 1 0 0 0 1 1 z
#   M16 8 2 22    M17.5 15H9
# GDI+ joins each arc to the end of the one before with a straight line, which
# is what the path's L and V segments are.
function New-Feather([bool]$vane) {
    $outline = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $outline.StartFigure()
    Add-Arc $outline 12.67 17 2 90 -45       # the bottom right corner
    Add-Arc $outline 16 8 6 45 -180          # the round tip, through the top right
    Add-Arc $outline 7 11.328 2 225 -45      # the corner where the back turns down
    Add-Arc $outline 6 18 1 180 -90          # the bottom left corner
    $outline.CloseFigure()
    $outline.StartFigure()
    # Typed as floats: given whole numbers, PowerShell picks the integer
    # overload and rounds the vane's 17.5 to 18, which then pokes out of the outline.
    $outline.AddLine([float]16, [float]8, [float]2, [float]22)      # the shaft
    if ($vane) {
        $outline.StartFigure()
        $outline.AddLine([float]17.5, [float]15, [float]9, [float]15)   # the vane
    }
    $outline
}

function New-Background([System.Drawing.Graphics]$g, [System.Drawing.Drawing2D.GraphicsPath]$tile, [System.Drawing.RectangleF]$bounds) {
    if ($Variant -eq "Plum") {
        # Corner to corner, navy through indigo into plum. The first plum was a
        # glow at half strength over navy, and at taskbar size nobody saw it: a
        # change of colour across the whole tile is what still reads at 32.
        $diagonal = [System.Drawing.Drawing2D.LinearGradientBrush]::new($bounds, $navy, $plum, [System.Drawing.Drawing2D.LinearGradientMode]::ForwardDiagonal)
        $colors = [System.Drawing.Drawing2D.ColorBlend]::new(5)
        $colors.Colors = [System.Drawing.Color[]]@($navy, $navy, $indigo, $plum, $plum)
        # Full plum arrives before the corner, which the rounding cuts off, so
        # the tile's lower right is plainly plum and not just a hint of it.
        $colors.Positions = [float[]](0, 0.1, 0.45, 0.88, 1)
        $diagonal.InterpolationColors = $colors
        $g.FillPath($diagonal, $tile)
        $diagonal.Dispose()
        return
    }
    # Light from above: indigo at the top, navy from just past the middle down.
    $fall = [System.Drawing.Drawing2D.LinearGradientBrush]::new($bounds, $indigo, $navy, [System.Drawing.Drawing2D.LinearGradientMode]::Vertical)
    $blend = [System.Drawing.Drawing2D.Blend]::new(3)
    $blend.Positions = [float[]](0, 0.6, 1)
    $blend.Factors = [float[]](0, 0.8, 1)
    $fall.Blend = $blend
    $g.FillPath($fall, $tile)
    $fall.Dispose()
    if ($Variant -eq "Quiet") { return }

    # A glow from one corner, clipped to the tile, fading to nothing before the middle.
    $color, $alpha, $cx, $cy = $magenta, 64, ($bounds.Right), ($bounds.Top)
    $reach = $bounds.Width * 0.85
    $glow = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $glow.AddEllipse($cx - $reach, $cy - $reach, 2 * $reach, 2 * $reach)
    $brush = [System.Drawing.Drawing2D.PathGradientBrush]::new($glow)
    $brush.CenterPoint = [System.Drawing.PointF]::new($cx, $cy)
    $brush.CenterColor = [System.Drawing.Color]::FromArgb($alpha, $color)
    $brush.SurroundColors = [System.Drawing.Color[]]@([System.Drawing.Color]::FromArgb(0, $color))
    $state = $g.Save()
    $g.SetClip($tile)
    $g.FillPath($brush, $glow)
    $g.Restore($state)
    $brush.Dispose()
    $glow.Dispose()
}

function New-IconImage([int]$size) {
    # Every size drawn at eight times its pixels and scaled down: enough for the
    # round ends and the diagonal shaft to come out smooth.
    $scale = 8
    $big = $size * $scale
    $canvas = [System.Drawing.Bitmap]::new($big, $big, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($canvas)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # The tile stops a hair short of the edge from 32 up, as Windows' own large
    # icons do; below that every pixel is needed.
    $small = $size -lt 32
    $inset = if ($small) { 0 } else { $big * 0.03 }
    $side = $big - 2 * $inset
    $tile = New-RoundedSquare $inset $inset $side ($side * $(if ($small) { 0.2 } else { 0.22 }))
    New-Background $g $tile ([System.Drawing.RectangleF]::new($inset, $inset, $side, $side))

    # Where Amanu had it: the 24-unit grid 0.6 of the tile, its middle a
    # touch above the tile's, because the feather's weight is at the top.
    $grid, $stroke = switch ($size) {
        16 { 0.84, 2.4 }
        20 { 0.76, 2.4 }
        24 { 0.71, 2.4 }
        default { 0.60, 2.0 }
    }
    $unit = $side * $grid / 24
    $c = $big / 2
    $g.TranslateTransform($c - 12 * $unit, $c - 12 * $unit - $side * 0.016)
    $g.ScaleTransform($unit, $unit)
    $pen = [System.Drawing.Pen]::new($white, $stroke)
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $g.DrawPath($pen, (New-Feather ($size -gt 20)))
    $pen.Dispose()
    $g.Dispose()

    $image = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($image)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
    $g.DrawImage($canvas, [System.Drawing.Rectangle]::new(0, 0, $size, $size))
    $g.Dispose()
    $canvas.Dispose()
    $image
}

# BGRA rows from the bottom up, then the 1-bit mask .ico readers still expect.
function Get-DibBytes([System.Drawing.Bitmap]$image) {
    $size = $image.Width
    $data = $image.LockBits([System.Drawing.Rectangle]::new(0, 0, $size, $size), [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $pixels = [byte[]]::new($size * $size * 4)
    for ($row = 0; $row -lt $size; $row++) {
        [System.Runtime.InteropServices.Marshal]::Copy([IntPtr]::Add($data.Scan0, $row * $data.Stride), $pixels, $row * $size * 4, $size * 4)
    }
    $image.UnlockBits($data)
    $maskStride = [int]([Math]::Ceiling($size / 32.0) * 4)
    $stream = [System.IO.MemoryStream]::new()
    $writer = [System.IO.BinaryWriter]::new($stream)
    $writer.Write([int]40); $writer.Write([int]$size); $writer.Write([int]($size * 2))
    $writer.Write([int16]1); $writer.Write([int16]32); $writer.Write([int]0)
    $writer.Write([int]($size * $size * 4 + $maskStride * $size))
    $writer.Write([int]0); $writer.Write([int]0); $writer.Write([int]0); $writer.Write([int]0)
    for ($row = $size - 1; $row -ge 0; $row--) { $writer.Write($pixels, $row * $size * 4, $size * 4) }
    for ($row = $size - 1; $row -ge 0; $row--) {
        $mask = [byte[]]::new($maskStride)
        for ($x = 0; $x -lt $size; $x++) {
            if ($pixels[($row * $size + $x) * 4 + 3] -eq 0) { $mask[[int][Math]::Floor($x / 8)] = $mask[[int][Math]::Floor($x / 8)] -bor (0x80 -shr ($x % 8)) }
        }
        $writer.Write($mask)
    }
    $writer.Flush()
    # The comma keeps PowerShell from unrolling the array into a list of loose bytes.
    , $stream.ToArray()
}

function Get-PngBytes([System.Drawing.Bitmap]$image) {
    $stream = [System.IO.MemoryStream]::new()
    $image.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    , $stream.ToArray()
}

$name = if ($Variant -eq "Plum") { "kritzel" } else { "kritzel-$($Variant.ToLowerInvariant())" }
$frames = foreach ($size in $sizes) {
    $image = New-IconImage $size
    if ($Preview) {
        New-Item -ItemType Directory -Force $Preview | Out-Null
        $image.Save((Join-Path $Preview "$name-$size.png"), [System.Drawing.Imaging.ImageFormat]::Png)
        if ($size -le 24) {
            $blown = [System.Drawing.Bitmap]::new($size * 8, $size * 8)
            $g = [System.Drawing.Graphics]::FromImage($blown)
            $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
            $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
            $g.DrawImage($image, [System.Drawing.Rectangle]::new(0, 0, $size * 8, $size * 8))
            $g.Dispose()
            $blown.Save((Join-Path $Preview "$name-$size-x8.png"), [System.Drawing.Imaging.ImageFormat]::Png)
            $blown.Dispose()
        }
    }
    $bytes = if ($size -ge 256) { Get-PngBytes $image } else { Get-DibBytes $image }
    $image.Dispose()
    [pscustomobject]@{ Size = $size; Bytes = [byte[]]$bytes }
}

$stream = [System.IO.MemoryStream]::new()
$writer = [System.IO.BinaryWriter]::new($stream)
$writer.Write([int16]0); $writer.Write([int16]1); $writer.Write([int16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($frame in $frames) {
    $dimension = if ($frame.Size -ge 256) { 0 } else { $frame.Size }
    $writer.Write([byte]$dimension); $writer.Write([byte]$dimension); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([int16]1); $writer.Write([int16]32)
    $writer.Write([int]$frame.Bytes.Length); $writer.Write([int]$offset)
    $offset += $frame.Bytes.Length
}
foreach ($frame in $frames) { $writer.Write([byte[]]$frame.Bytes) }
$writer.Flush()
[System.IO.File]::WriteAllBytes([System.IO.Path]::GetFullPath($Output), $stream.ToArray())
Write-Host "Wrote $([System.IO.Path]::GetFullPath($Output)) with $($frames.Count) sizes."
