# Draws the DriverFlow icon: a chip with an arrow flowing into it. Writes a multi-size .ico file.
param([string]$Out = (Join-Path $PSScriptRoot '..\src\DriverFlow.App\Assets\DriverFlow.ico'))
Add-Type -AssemblyName System.Drawing
$frames = foreach ($size in 16, 20, 24, 32, 40, 48, 64, 128, 256) {
    $bitmap = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = 'AntiAlias'
    $g.ScaleTransform($size / 64, $size / 64)
    $teal = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 15, 108, 116))
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    foreach ($p in 16, 28, 40) {
        foreach ($r in @($p, 2, 8, 8), @($p, 54, 8, 8), @(2, $p, 8, 8), @(54, $p, 8, 8)) { $g.FillRectangle($teal, $r[0], $r[1], $r[2], $r[3]) }
    }
    $body = New-Object System.Drawing.Drawing2D.GraphicsPath
    foreach ($a in @(7, 7, 180), @(41, 7, 270), @(41, 41, 0), @(7, 41, 90)) { $body.AddArc($a[0], $a[1], 16, 16, $a[2], 90) }
    $body.CloseFigure()
    $g.FillPath($teal, $body)
    $points = @(@(27, 16), @(37, 16), @(37, 31), @(46, 31), @(32, 47), @(18, 31), @(27, 31)) | ForEach-Object { New-Object System.Drawing.PointF $_[0], $_[1] }
    $g.FillPolygon($white, [System.Drawing.PointF[]]$points)
    $g.Dispose()
    $stream = New-Object System.IO.MemoryStream
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    [pscustomobject]@{ Size = $size; Data = $stream.ToArray() }
}
$file = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $file
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $edge = [byte]($f.Size % 256)
    $w.Write($edge); $w.Write($edge); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$f.Data.Length); $w.Write([uint32]$offset)
    $offset += $f.Data.Length
}
foreach ($f in $frames) { $w.Write([byte[]]$f.Data) }
[System.IO.File]::WriteAllBytes([System.IO.Path]::GetFullPath($Out), $file.ToArray())
