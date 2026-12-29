Add-Type -AssemblyName System.Drawing

function New-DiamondBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g   = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias

    # Align coordinates to pixel edges so the facet seams stay crisp
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half

    # Keep these colors in sync with Services/TrayService.cs
    $light = [System.Drawing.Color]::FromArgb(255, 0x93, 0xc5, 0xfd)
    $mid   = [System.Drawing.Color]::FromArgb(255, 0x4c, 0x8d, 0xff)
    $dark  = [System.Drawing.Color]::FromArgb(255, 0x25, 0x63, 0xeb)

    $m      = [int]([Math]::Round($size * 0.06))
    $half   = [int]($size / 2)
    $center = [System.Drawing.Point]::new($half, $half)
    $top    = [System.Drawing.Point]::new($half, $m)
    $right  = [System.Drawing.Point]::new($size - $m, $half)
    $bottom = [System.Drawing.Point]::new($half, $size - $m)
    $left   = [System.Drawing.Point]::new($m, $half)

    $facets = @(
        @{ Color = $light; Points = @($left, $top, $center) },
        @{ Color = $mid;   Points = @($top, $right, $center) },
        @{ Color = $mid;   Points = @($left, $center, $bottom) },
        @{ Color = $dark;  Points = @($right, $bottom, $center) }
    )
    foreach ($facet in $facets) {
        $brush = New-Object System.Drawing.SolidBrush($facet.Color)
        $g.FillPolygon($brush, [System.Drawing.Point[]]$facet.Points)
        $brush.Dispose()
    }

    $g.Dispose()
    return $bmp
}

function ConvertTo-IcoBytes([int[]]$sizes) {
    $entries  = @()
    $pngChunks = @()

    foreach ($sz in $sizes) {
        $bmp = New-DiamondBitmap $sz
        $ms  = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        $pngChunks += ,$ms.ToArray()
        $ms.Dispose()
    }

    # ICONDIR = 6 bytes, ICONDIRENTRY = 16 bytes each
    $headerSize = 6 + 16 * $sizes.Count
    $offset = $headerSize

    $ico = New-Object System.IO.MemoryStream
    $w   = New-Object System.IO.BinaryWriter($ico)

    # ICONDIR
    $w.Write([uint16]0)               # reserved
    $w.Write([uint16]1)               # type: icon
    $w.Write([uint16]$sizes.Count)    # count

    # ICONDIRENTRY per size
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $sz  = $sizes[$i]
        $dim = if ($sz -ge 256) { 0 } else { [byte]$sz }   # 0 means 256
        $w.Write([byte]$dim)          # width
        $w.Write([byte]$dim)          # height
        $w.Write([byte]0)             # colorCount
        $w.Write([byte]0)             # reserved
        $w.Write([uint16]1)           # planes
        $w.Write([uint16]32)          # bitCount
        $w.Write([uint32]$pngChunks[$i].Length)
        $w.Write([uint32]$offset)
        $offset += $pngChunks[$i].Length
    }

    foreach ($chunk in $pngChunks) { $w.Write($chunk) }
    $w.Flush()
    return $ico.ToArray()
}

$outPath = Join-Path $PSScriptRoot "..\..\Assets\app.ico"
$bytes   = ConvertTo-IcoBytes @(16, 32, 48, 256)
[System.IO.File]::WriteAllBytes($outPath, $bytes)
Write-Host "Generated: $outPath  ($($bytes.Length) bytes)"
