# Renders the app icon (two overlapping circles, trans-flag blue + pink, purple overlap)
# into a multi-size .ico: BMP frames up to 64 px for compatibility, PNG for 128/256.
# Usage: powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
param([string]$Out = "$PSScriptRoot\..\src\HueDualSync\Assets\app.ico")

Add-Type -AssemblyName System.Drawing
$blue   = [System.Drawing.Color]::FromArgb(255, 0x5B, 0xCE, 0xFA)   # trans flag blue
$pink   = [System.Drawing.Color]::FromArgb(255, 0xF5, 0xA9, 0xB8)   # trans flag pink
$purple = [System.Drawing.Color]::FromArgb(255, 0xA4, 0x7F, 0xE8)   # overlap
$white  = [System.Drawing.Color]::White

function New-Frame([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)

    $r = $s * 0.31; $off = $s * 0.16; $cy = $s / 2
    $left  = New-Object System.Drawing.RectangleF (($s / 2 - $off - $r), ($cy - $r), (2 * $r), (2 * $r))
    $right = New-Object System.Drawing.RectangleF (($s / 2 + $off - $r), ($cy - $r), (2 * $r), (2 * $r))
    $pl = New-Object System.Drawing.Drawing2D.GraphicsPath; $pl.AddEllipse($left)
    $pr = New-Object System.Drawing.Drawing2D.GraphicsPath; $pr.AddEllipse($right)

    $g.FillPath((New-Object System.Drawing.SolidBrush $blue), $pl)
    $g.FillPath((New-Object System.Drawing.SolidBrush $pink), $pr)
    $overlap = New-Object System.Drawing.Region $pl; $overlap.Intersect($pr)
    $g.FillRegion((New-Object System.Drawing.SolidBrush $purple), $overlap)

    if ($s -ge 32) {   # thin white outline on larger sizes; too muddy at 16/24 px
        $pen = New-Object System.Drawing.Pen $white, ([Math]::Max(1.0, $s / 40.0))
        $g.DrawPath($pen, $pl); $g.DrawPath($pen, $pr)
    }
    $g.Dispose()
    return $bmp
}

function Get-DibBytes($bmp) {
    # BITMAPINFOHEADER (height doubled for XOR+AND), 32bpp bottom-up BGRA, zero AND mask
    $s = $bmp.Width
    $ms = New-Object System.IO.MemoryStream; $w = New-Object System.IO.BinaryWriter $ms
    $w.Write([int]40); $w.Write([int]$s); $w.Write([int]($s * 2)); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
    for ($y = $s - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $s; $x++) {
            $c = $bmp.GetPixel($x, $y); $w.Write([byte]$c.B); $w.Write([byte]$c.G); $w.Write([byte]$c.R); $w.Write([byte]$c.A)
        }
    }
    $maskRow = [int]([Math]::Ceiling($s / 32.0) * 4)
    $w.Write((New-Object byte[] ($maskRow * $s)))
    $w.Flush(); return ,$ms.ToArray()   # comma: keep it a byte[] (PowerShell would unroll it)
}

New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$Out = (Resolve-Path (Split-Path $Out)).Path + "\" + (Split-Path $Out -Leaf)
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$frames = foreach ($s in $sizes) {
    $bmp = New-Frame $s
    if ($s -le 64) { $data = Get-DibBytes $bmp }
    else { $ms = New-Object System.IO.MemoryStream; $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $data = $ms.ToArray() }
    if ($s -eq 256) { $bmp.Save([System.IO.Path]::ChangeExtension($Out, ".png")) }   # preview for README/GitHub
    $bmp.Dispose()
    [pscustomobject]@{ Size = $s; Data = [byte[]]$data }
}

$fs = [System.IO.File]::Create($Out); $w = New-Object System.IO.BinaryWriter $fs
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $dim = if ($f.Size -ge 256) { 0 } else { $f.Size }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]$f.Data.Length); $w.Write([int]$offset)
    $offset += $f.Data.Length
}
foreach ($f in $frames) { $w.Write([byte[]]$f.Data) }
$w.Close()
"Wrote $Out ($((Get-Item $Out).Length) bytes, sizes: $($sizes -join ', '))"
