# Renders the GuardianEye mark (docs/brand) to the PNG icons the gateway serves.
# Run with Windows PowerShell 5.1 (it ships WPF): powershell.exe -STA -File scripts\build-brand-icons.ps1
# Keep the path and colors in step with docs/brand/guardian-eye-mark.svg and guardian-eye-mark-light.svg.
param([string]$OutDir = (Join-Path $PSScriptRoot '..\GuardianEye.Gateway\Brand'))

Add-Type -AssemblyName PresentationCore, WindowsBase
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path

$band = 'M14 64C32 42 48 36 58 36L57 44L68 36C80 36 96 42 114 64C96 86 80 92 70 92L71 84L60 92C48 92 32 86 14 64ZM30 64C42 53 52 49 60 49L64 56L68 49C76 49 86 53 98 64C86 75 76 79 68 79L64 72L60 79C52 79 42 75 30 64Z'

function Brush($hex) { $b = [Windows.Media.BrushConverter]::new().ConvertFromString($hex); $b.Freeze(); $b }

function Render([int]$size, [bool]$light, [string]$file) {
    $geo = [Windows.Media.Geometry]::Parse('F0 ' + $band)   # F0 = even-odd, so the eye opening stays clear
    $geo.Freeze()
    $dv = [Windows.Media.DrawingVisual]::new()
    $dc = $dv.RenderOpen()
    $dc.PushTransform([Windows.Media.ScaleTransform]::new($size / 128.0, $size / 128.0))
    if ($light) {
        $pen = [Windows.Media.Pen]::new((Brush '#B8C6D2'), 2)
        $dc.DrawRoundedRectangle((Brush '#F2F6F8'), $pen, [Windows.Rect]::new(7, 7, 114, 114), 29, 29)
        $lo = '#087F80'; $hi = '#12A6A0'
    } else {
        $dc.DrawRoundedRectangle((Brush '#172638'), $null, [Windows.Rect]::new(6, 6, 116, 116), 30, 30)
        $lo = '#087F80'; $hi = '#63D2C5'
    }
    $g = [Windows.Media.TransformGroup]::new()
    $g.Children.Add([Windows.Media.ScaleTransform]::new(0.9, 0.9))
    $g.Children.Add([Windows.Media.TranslateTransform]::new(6.4, 6.4))
    $dc.PushTransform($g)
    $dc.DrawGeometry((Brush $lo), $null, $geo)
    $dc.PushClip([Windows.Media.RectangleGeometry]::new([Windows.Rect]::new(0, 0, 128, 64)))
    $dc.DrawGeometry((Brush $hi), $null, $geo)
    $dc.Pop()
    $dc.DrawEllipse((Brush '#E7A947'), $null, [Windows.Point]::new(64, 64), 7, 7)
    $dc.Pop(); $dc.Pop()
    $dc.Close()
    $bmp = [Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($dv)
    $enc = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $fs = [IO.File]::Create((Join-Path $OutDir $file)); $enc.Save($fs); $fs.Close()
}

foreach ($s in 16, 32, 48) { Render $s $false "icon-$s.png" }
Render 180 $false 'apple-touch-icon.png'
Render 256 $false 'icon-256.png'
Render 256 $true 'icon-256-light.png'
Render 512 $false 'icon-512.png'

# favicon.ico: three PNG-compressed frames (16, 32, 48).
$sizes = 16, 32, 48
$frames = $sizes | ForEach-Object { , [IO.File]::ReadAllBytes((Join-Path $OutDir "icon-$_.png")) }
$ms = [IO.MemoryStream]::new(); $w = [IO.BinaryWriter]::new($ms)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $w.Write([byte]$sizes[$i]); $w.Write([byte]$sizes[$i]); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$frames[$i].Length); $w.Write([uint32]$offset)
    $offset += $frames[$i].Length
}
foreach ($f in $frames) { $w.Write($f) }
$w.Flush(); [IO.File]::WriteAllBytes((Join-Path $OutDir 'favicon.ico'), $ms.ToArray())

# SVGs are copied from the brand folder so the gateway embeds exactly what the style guide ships.
Copy-Item (Join-Path $PSScriptRoot '..\docs\brand\guardian-eye-mark.svg') (Join-Path $OutDir 'icon.svg') -Force
Copy-Item (Join-Path $PSScriptRoot '..\docs\brand\guardian-eye-mark-light.svg') (Join-Path $OutDir 'icon-light.svg') -Force
Get-ChildItem $OutDir | Select-Object Name, Length
