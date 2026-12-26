# Draws src/Talkie/Views/talkie.ico: a handheld radio whose speaker grille is three lines of subtitles.
Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot '..\src\Talkie\Views\talkie.ico'
$images = foreach ($s in 256, 64, 48, 32, 16) {
  $b = New-Object Drawing.Bitmap $s, $s
  $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'; $k = $s / 32.0
  function Box($x, $y, $w, $h, $r, $c) {
    $p = New-Object Drawing.Drawing2D.GraphicsPath; $d = 2 * $r * $k
    $p.AddArc($x*$k, $y*$k, $d, $d, 180, 90); $p.AddArc(($x+$w)*$k-$d, $y*$k, $d, $d, 270, 90)
    $p.AddArc(($x+$w)*$k-$d, ($y+$h)*$k-$d, $d, $d, 0, 90); $p.AddArc($x*$k, ($y+$h)*$k-$d, $d, $d, 90, 90); $p.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml($c))), $p)
  }
  Box 8 1 4 11 1.8 '#FFCB2E'
  Box 5 8 22 23 5 '#FFCB2E'
  Box 9 13 14 2.6 1.2 '#1A1600'
  Box 9 18 14 2.6 1.2 '#1A1600'
  Box 9 23 8 2.6 1.2 '#1A1600'
  $g.Dispose(); $m = New-Object IO.MemoryStream; $b.Save($m, 'Png'); , @($s, $m.ToArray())
}
$f = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $f
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$images.Count); $at = 6 + 16 * $images.Count
foreach ($i in $images) { $w.Write([byte]($i[0] % 256)); $w.Write([byte]($i[0] % 256)); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$i[1].Length); $w.Write([uint32]$at); $at += $i[1].Length }
foreach ($i in $images) { $w.Write([byte[]]$i[1]) }
[IO.File]::WriteAllBytes($out, $f.ToArray())
