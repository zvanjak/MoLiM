# Draws dotnet\Molim.Desktop\MoLiM.ico: the green tile with the M that the window shows. Only needed when the icon changes.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase
$target = Join-Path (Split-Path $PSScriptRoot -Parent) 'dotnet\Molim.Desktop\MoLiM.ico'
$images = foreach ($size in 16, 20, 24, 32, 40, 48, 64, 256) {
  $visual = [Windows.Media.DrawingVisual]::new()
  $draw = $visual.RenderOpen()
  $green = [Windows.Media.SolidColorBrush]::new([Windows.Media.Color]::FromRgb(0x4B, 0x9B, 0x2A))
  $draw.DrawRoundedRectangle($green, $null, [Windows.Rect]::new(0, 0, $size, $size), $size * 0.24, $size * 0.24)
  $face = [Windows.Media.Typeface]::new([Windows.Media.FontFamily]::new('Segoe UI'), 'Normal', 'Bold', 'Normal')
  $text = [Windows.Media.FormattedText]::new('M', [cultureinfo]::InvariantCulture, 'LeftToRight', $face, $size * 0.66, [Windows.Media.Brushes]::White, 1.0)
  $shape = $text.BuildGeometry([Windows.Point]::new(0, 0))
  $box = $shape.Bounds
  $draw.PushTransform([Windows.Media.TranslateTransform]::new(($size - $box.Width) / 2 - $box.X, ($size - $box.Height) / 2 - $box.Y))
  $draw.DrawGeometry([Windows.Media.Brushes]::White, $null, $shape)
  $draw.Close()
  $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
  $bitmap.Render($visual)
  $bytes = [IO.MemoryStream]::new()
  if ($size -eq 256) {
    $png = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $png.Save($bytes)
  }
  else {
    # The small ones as bitmaps, which every program can read: a header, the lines from the bottom up, and an empty mask.
    $plain = [Windows.Media.Imaging.FormatConvertedBitmap]::new($bitmap, [Windows.Media.PixelFormats]::Bgra32, $null, 0)
    $pixels = [byte[]]::new($size * $size * 4)
    $plain.CopyPixels($pixels, $size * 4, 0)
    $writer = [IO.BinaryWriter]::new($bytes)
    foreach ($n in 40, $size, (2 * $size)) { $writer.Write([int]$n) }
    $writer.Write([int16]1); $writer.Write([int16]32)
    foreach ($n in 1..6) { $writer.Write([int]0) }
    for ($y = $size - 1; $y -ge 0; $y--) { $writer.Write($pixels, $y * $size * 4, $size * 4) }
    $writer.Write([byte[]]::new([math]::Ceiling($size / 32) * 4 * $size))
  }
  [pscustomobject]@{ Size = $size; Bytes = $bytes.ToArray() }
}
$file = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($file)
foreach ($n in 0, 1, $images.Count) { $writer.Write([int16]$n) }
$offset = 6 + 16 * $images.Count
foreach ($image in $images) {
  $side = [byte]($image.Size % 256)
  foreach ($b in $side, $side, 0, 0) { $writer.Write([byte]$b) }
  $writer.Write([int16]1); $writer.Write([int16]32)
  $writer.Write([int]$image.Bytes.Length); $writer.Write([int]$offset)
  $offset += $image.Bytes.Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image.Bytes) }
[IO.File]::WriteAllBytes($target, $file.ToArray())
"Wrote $target"
