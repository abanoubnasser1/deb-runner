# Draws icon.ico (16 to 256 px) and icon.png: an open container with a play mark inside.
param([string]$OutDir = $PSScriptRoot)
Add-Type -AssemblyName System.Drawing
function New-Brush($hex) { New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml($hex)) }

function New-Face([int]$px) {
    $b = New-Object Drawing.Bitmap $px, $px
    $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $g.ScaleTransform($px / 64, $px / 64)
    $g.FillRectangle((New-Brush '#7F260A'), 2, 4, 60, 56)          # frame
    $g.FillRectangle((New-Brush '#0D181C'), 7, 9, 50, 46)          # interior
    foreach ($x in 7, 45) {
        $g.FillRectangle((New-Brush '#D9481C'), $x, 9, 12, 46)     # door leaf
        if ($px -ge 32) {
            $g.FillRectangle((New-Brush '#A83410'), $x + 3, 9, 2.5, 46)
            $g.FillRectangle((New-Brush '#EE7A52'), $x + 7.5, 9, 1.5, 46)
        }
    }
    $p = [Drawing.PointF[]]@((New-Object Drawing.PointF 24, 19), (New-Object Drawing.PointF 43, 32), (New-Object Drawing.PointF 24, 45))
    $g.FillPolygon((New-Brush '#FFC72C'), $p)
    $g.Dispose(); $b
}

$sizes = 16, 20, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) {
    $b = New-Face $s; $m = New-Object IO.MemoryStream; $b.Save($m, [Drawing.Imaging.ImageFormat]::Png)
    if ($s -eq 256) { [IO.File]::WriteAllBytes("$OutDir\icon.png", $m.ToArray()) }
    , $m.ToArray()
}
$w = New-Object IO.BinaryWriter ([IO.File]::Create("$OutDir\icon.ico"))
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count); $at = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $d = [byte]($sizes[$i] % 256)
    $w.Write($d); $w.Write($d); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$at); $at += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
