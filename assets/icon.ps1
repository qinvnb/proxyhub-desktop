param([switch]$Amber)
# Build the multi-resolution Windows executable and tray icon.
Add-Type -AssemblyName System.Drawing
$sizes = @(16,24,32,48,64,128,256)
$buffer = [System.IO.MemoryStream]::new()
$writer = [System.IO.BinaryWriter]::new($buffer)
$writer.Write([uint16]0)
$writer.Write([uint16]1)
$writer.Write([uint16]$sizes.Count)
$data = [System.IO.MemoryStream]::new()
foreach ($size in $sizes) {
    $bmp = [System.Drawing.Bitmap]::new($size,$size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.ScaleTransform($size/64,$size/64)
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $path.AddArc(1,1,28,28,180,90)
    $path.AddArc(35,1,28,28,270,90)
    $path.AddArc(35,35,28,28,0,90)
    $path.AddArc(1,35,28,28,90,90)
    $path.CloseFigure()
    # Preserve the original switch and filenames for existing build scripts.
    $tile = if ($Amber) {[System.Drawing.Color]::FromArgb(255,136,26)} else {[System.Drawing.Color]::FromArgb(100,83,232)}
    $mark = if ($Amber) {[System.Drawing.Brushes]::Black} else {[System.Drawing.Brushes]::White}
    $fill = [System.Drawing.SolidBrush]::new($tile)
    $g.FillPath($fill,$path)
    $pen = [System.Drawing.Pen]::new($mark,4)
    $pen.StartCap='Round'
    $pen.EndCap='Round'
    foreach($y in 19,45) {
        $g.DrawLine($pen,21,32,43,$y)
        $g.FillEllipse($mark,37,($y-6),12,12)
    }
    $g.FillEllipse($mark,13,25,14,14)
    $png = [System.IO.MemoryStream]::new()
    $bmp.Save($png,[System.Drawing.Imaging.ImageFormat]::Png)
    $writer.Write([byte]($size%256))
    $writer.Write([byte]($size%256))
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]32)
    $writer.Write([uint32]$png.Length)
    $writer.Write([uint32](6+16*$sizes.Count+$data.Length))
    $png.WriteTo($data)
    foreach($o in $png,$pen,$path,$fill,$g,$bmp){$o.Dispose()}
}
$data.WriteTo($buffer)
$name = if ($Amber) {'amber.ico'} else {'proxy-hub.ico'}
[System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot $name),$buffer.ToArray())
$writer.Dispose()
$data.Dispose()
$buffer.Dispose()
