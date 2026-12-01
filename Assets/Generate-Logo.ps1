$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

# The vector master drives every raster size, including the Windows icon.
[xml]$source = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'enigma-control-mark.svg') -Raw

function Render-Logo([int] $size, [string] $layer) {
    $visual = [Windows.Media.DrawingVisual]::new()
    $context = $visual.RenderOpen()
    $context.PushTransform([Windows.Media.ScaleTransform]::new($size / 64.0, $size / 64.0))
    foreach ($shape in $source.svg.ChildNodes) {
        if ($shape.LocalName -notin 'path', 'rect') { continue }
        if ($layer -and $shape.GetAttribute('data-layer') -ne $layer) { continue }
        $brush = [Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString($shape.fill))
        if ($shape.LocalName -eq 'rect') {
            $rect = [Windows.Rect]::new([double]$shape.x, [double]$shape.y, [double]$shape.width, [double]$shape.height)
            $context.DrawRoundedRectangle($brush, $null, $rect, [double]$shape.rx, [double]$shape.rx)
        } else {
            $prefix = if ($shape.GetAttribute('fill-rule') -eq 'evenodd') { 'F0 ' } else { 'F1 ' }
            $geometry = [Windows.Media.Geometry]::Parse($prefix + $shape.d)
            $context.DrawGeometry($brush, $null, $geometry)
        }
    }
    $context.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.MemoryStream]::new()
    try { $encoder.Save($stream); $stream.ToArray() } finally { $stream.Dispose() }
}

[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'enigma-control.png'), [byte[]](Render-Logo 512))
# Keep the artboard identical so the animated layers share the same center.
$layers = $source.svg.ChildNodes | Where-Object { $_ -is [Xml.XmlElement] -and $_.HasAttribute('data-layer') } |
    ForEach-Object { $_.GetAttribute('data-layer') } | Select-Object -Unique
foreach ($layer in $layers) {
    [IO.File]::WriteAllBytes((Join-Path $PSScriptRoot "intro-$layer.png"), [byte[]](Render-Logo 512 $layer))
}
$sizes = @(16, 20, 24, 32, 40, 48, 64, 256)
$images = foreach ($size in $sizes) { ,([byte[]](Render-Logo $size)) }
$writer = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot 'enigma-control.ico')))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $edge = [byte]($sizes[$i] % 256)
        $writer.Write($edge)
        $writer.Write($edge)
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$images[$i].Length)
        $writer.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    foreach ($entry in $images) { $writer.Write([byte[]]$entry) }
} finally { $writer.Dispose() }
