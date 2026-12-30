# Draws the program's icon from its shapes and writes App\Assets\app.ico. Each size is drawn large and
# brought down smoothly. -Preview <folder> also saves the 16 and 32 pictures.
param([string]$Preview)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase, System.Drawing
$root = Split-Path $PSScriptRoot

function New-Brush($hex) { $b = [Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString($hex)); $b.Freeze(); $b }
function New-Pen($width) {
    $p = [Windows.Media.Pen]::new((New-Brush '#151515'), $width)
    $p.StartLineCap = $p.EndLineCap = 'Round'; $p.LineJoin = 'Round'; $p
}

# Coordinates are of a 256 by 256 square. Up to 24 the strokes are heavier.
$large = @{ plate = 12, 12, 232, 232, 52; frame = 'M94 116V82a20 20 0 0 1 20 -20h70a20 20 0 0 1 20 20v70a20 20 0 0 1 -20 20h-34'
    pen = 'M54 204L134 124'; width = 22; dot = 141, 117, 19 }
$small = @{ plate = 4, 4, 248, 248, 44; frame = 'M88 112V78a18 18 0 0 1 18 -18h80a18 18 0 0 1 18 18v80a18 18 0 0 1 -18 18h-34'
    pen = 'M46 212L128 130'; width = 28; dot = 136, 122, 25 }

function New-Picture([int]$size) {
    $shape = if ($size -ge 32) { $large } else { $small }
    $factor = 8
    $visual = [Windows.Media.DrawingVisual]::new()
    $dc = $visual.RenderOpen()
    $dc.PushTransform([Windows.Media.ScaleTransform]::new($size * $factor / 256.0, $size * $factor / 256.0))
    $x, $y, $w, $h, $r = $shape.plate
    $dc.DrawRoundedRectangle((New-Brush '#E6E6E6'), $null, [Windows.Rect]::new($x, $y, $w, $h), $r, $r)
    $dc.DrawGeometry($null, (New-Pen $shape.width), [Windows.Media.Geometry]::Parse($shape.frame))
    $dc.DrawGeometry($null, (New-Pen $shape.width), [Windows.Media.Geometry]::Parse($shape.pen))
    $cx, $cy, $radius = $shape.dot
    $dc.DrawEllipse((New-Brush '#3F8F66'), $null, [Windows.Point]::new($cx, $cy), $radius, $radius)
    $dc.Pop(); $dc.Close()
    $big = [Windows.Media.Imaging.RenderTargetBitmap]::new($size * $factor, $size * $factor, 96, 96, 'Pbgra32')
    $big.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($big))
    $stream = [IO.MemoryStream]::new(); $encoder.Save($stream); $stream.Position = 0
    $source = [Drawing.Bitmap]::new($stream)
    $out = [Drawing.Bitmap]::new($size, $size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($out)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $wrap = [Drawing.Imaging.ImageAttributes]::new(); $wrap.SetWrapMode('TileFlipXY')
    $g.DrawImage($source, [Drawing.Rectangle]::new(0, 0, $size, $size), 0, 0, $source.Width, $source.Height, 'Pixel', $wrap)
    $g.Dispose(); $source.Dispose(); $out
}

# One entry of the file: PNG for 256, the older bitmap form for the rest, which everything reads.
function Get-Entry([Drawing.Bitmap]$picture) {
    $size = $picture.Width
    $stream = [IO.MemoryStream]::new()
    if ($size -eq 256) { $picture.Save($stream, [Drawing.Imaging.ImageFormat]::Png); return , $stream.ToArray() }
    $w = [IO.BinaryWriter]::new($stream)
    $w.Write([int]40); $w.Write([int]$size); $w.Write([int]($size * 2)); $w.Write([int16]1); $w.Write([int16]32)
    foreach ($i in 1..6) { $w.Write([int]0) }
    for ($y = $size - 1; $y -ge 0; $y--) { for ($x = 0; $x -lt $size; $x++) { $w.Write([int]$picture.GetPixel($x, $y).ToArgb()) } }
    $maskRow = [int][Math]::Floor(($size + 31) / 32) * 4
    $w.Write([byte[]]::new($maskRow * $size))
    $w.Flush()
    , $stream.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$entries = foreach ($size in $sizes) {
    $picture = New-Picture $size
    if ($Preview -and ($size -eq 16 -or $size -eq 32)) { $picture.Save((Join-Path $Preview "icon-$size.png"), [Drawing.Imaging.ImageFormat]::Png) }
    , (Get-Entry $picture)
    $picture.Dispose()
}
$file = [IO.MemoryStream]::new(); $w = [IO.BinaryWriter]::new($file)
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $side = [byte]($sizes[$i] % 256)
    $w.Write($side); $w.Write($side); $w.Write([byte]0); $w.Write([byte]0); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]$entries[$i].Length); $w.Write([int]$offset)
    $offset += $entries[$i].Length
}
foreach ($entry in $entries) { $w.Write([byte[]]$entry) }
$w.Flush()
[IO.File]::WriteAllBytes("$root\App\Assets\app.ico", $file.ToArray())
"app.ico: $($file.Length) bytes, sizes $($sizes -join ', ')"
