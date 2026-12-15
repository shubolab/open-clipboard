# Run with Windows PowerShell or pwsh -STA after changing Brand.xaml.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework
$art = Join-Path $PSScriptRoot '../App/Art'
$brand = [Windows.Markup.XamlReader]::Parse([IO.File]::ReadAllText((Join-Path $art 'Brand.xaml')))
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$writer = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $art 'OpenClipboard.ico')))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $streams = @()
    $offset = 6 + $sizes.Count * 16
    foreach ($size in $sizes) {
        $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
        $visual = [Windows.Media.DrawingVisual]::new()
        $draw = $visual.RenderOpen()
        $draw.DrawImage($brand, [Windows.Rect]::new(0, 0, $size, $size))
        $draw.Close()
        $bitmap.Render($visual)
        $png = [Windows.Media.Imaging.PngBitmapEncoder]::new()
        $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
        $stream = [IO.MemoryStream]::new()
        $png.Save($stream)
        $streams += $stream
        $writer.Write([byte]($size % 256))
        $writer.Write([byte]($size % 256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$stream.Length)
        $writer.Write([uint32]$offset)
        $offset += $stream.Length
    }
    foreach ($stream in $streams) {
        $writer.Write($stream.ToArray())
        $stream.Dispose()
    }
} finally {
    $writer.Dispose()
}
