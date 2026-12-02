# Dessine l'icône de Convert Everything et l'écrit dans icone.ico, en plusieurs tailles.
# Même famille que Download Everything et Compress Everything : carré graphite, filet d'un pixel, signe blanc à angles vifs,
# un seul ambre. Le signe : deux flèches qui se croisent, comme un échange. La blanche part vers la droite (le fichier
# d'origine), l'ambre revient vers la gauche (le fichier converti, celui que l'appli fabrique).
# À relancer seulement si on veut changer le dessin.  pwsh -File creer-icone.ps1 [-Apercu fichier.png]
param([string]$Apercu)
Add-Type -AssemblyName System.Drawing

$graphite = [System.Drawing.Color]::FromArgb(255, 20, 20, 20)
$ambre = [System.Drawing.Color]::FromArgb(255, 255, 176, 0)

# Le dessin en 16 pixels, posé pixel par pixel (sans lissage, un trait réduit bave à cette taille).
function New-ImagePng16 {
    $image = [System.Drawing.Bitmap]::new(16, 16)
    $g = [System.Drawing.Graphics]::FromImage($image)
    $g.SmoothingMode = 'None'
    $g.Clear($graphite)
    $blanc = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::White)
    $or = [System.Drawing.SolidBrush]::new($ambre)
    # Flèche du haut, vers la droite : hampe puis pointe en escalier
    foreach ($r in (2,4,9,2), (11,2,1,6), (12,3,1,4), (13,4,1,2)) { $g.FillRectangle($blanc, $r[0], $r[1], $r[2], $r[3]) }
    # Flèche du bas, vers la gauche
    foreach ($r in (5,10,9,2), (4,8,1,6), (3,9,1,4), (2,10,1,2)) { $g.FillRectangle($or, $r[0], $r[1], $r[2], $r[3]) }
    $g.Dispose()
    $flux = [System.IO.MemoryStream]::new()
    $image.Save($flux, [System.Drawing.Imaging.ImageFormat]::Png)
    $image.Dispose()
    return , $flux.ToArray()
}

function New-ImagePng([int]$taille) {
    if ($taille -eq 16) { return , (New-ImagePng16) }
    $image = [System.Drawing.Bitmap]::new($taille, $taille)
    $g = [System.Drawing.Graphics]::FromImage($image)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $u = $taille / 64.0   # grille de 64

    $rayon = 3 * $u
    $bord = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $c = $taille - 2 * $rayon
    $bord.AddArc(0, 0, 2 * $rayon, 2 * $rayon, 180, 90)
    $bord.AddArc($c, 0, 2 * $rayon, 2 * $rayon, 270, 90)
    $bord.AddArc($c, $c, 2 * $rayon, 2 * $rayon, 0, 90)
    $bord.AddArc(0, $c, 2 * $rayon, 2 * $rayon, 90, 90)
    $bord.CloseFigure()
    $g.FillPath([System.Drawing.SolidBrush]::new($graphite), $bord)
    $g.DrawPath([System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(255, 58, 58, 58), 1), $bord)

    function Fleche($pinceau, [double[]]$points) {
        $p = for ($i = 0; $i -lt $points.Count; $i += 2) { [System.Drawing.PointF]::new($points[$i] * $u, $points[$i + 1] * $u) }
        $g.FillPolygon($pinceau, [System.Drawing.PointF[]]$p)
    }
    # Flèche du haut, blanche, vers la droite : hampe de 8 d'épaisseur, pointe pleine
    Fleche ([System.Drawing.SolidBrush]::new([System.Drawing.Color]::White)) @(8,16, 42,16, 42,8, 56,20, 42,32, 42,24, 8,24)
    # Flèche du bas, ambre, vers la gauche
    Fleche ([System.Drawing.SolidBrush]::new($ambre)) @(56,40, 22,40, 22,32, 8,44, 22,56, 22,48, 56,48)

    $g.Dispose()
    $flux = [System.IO.MemoryStream]::new()
    $image.Save($flux, [System.Drawing.Imaging.ImageFormat]::Png)
    $image.Dispose()
    return , $flux.ToArray()
}

if ($Apercu) {
    $planche = [System.Drawing.Bitmap]::new(520, 280)
    $g = [System.Drawing.Graphics]::FromImage($planche)
    $g.Clear([System.Drawing.Color]::FromArgb(255, 60, 60, 60))
    $x = 12
    foreach ($t in 256, 64, 48, 32, 24, 16) {
        $img = [System.Drawing.Image]::FromStream([System.IO.MemoryStream]::new((New-ImagePng $t)))
        $g.DrawImage($img, $x, 12, $t, $t); $x += $t + 12; $img.Dispose()
    }
    $g.Dispose(); $planche.Save($Apercu, [System.Drawing.Imaging.ImageFormat]::Png); $planche.Dispose()
    "Aperçu écrit : $Apercu"
    return
}

$tailles = 16, 24, 32, 48, 64, 256
$images = foreach ($t in $tailles) { , (New-ImagePng $t) }
$sortie = [System.IO.MemoryStream]::new()
$w = [System.IO.BinaryWriter]::new($sortie)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$tailles.Count)
$position = 6 + 16 * $tailles.Count
for ($i = 0; $i -lt $tailles.Count; $i++) {
    $octet = if ($tailles[$i] -ge 256) { 0 } else { $tailles[$i] }
    $w.Write([byte]$octet); $w.Write([byte]$octet); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$position)
    $position += $images[$i].Length
}
foreach ($image in $images) { $w.Write($image) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'icone.ico'), $sortie.ToArray())
"icone.ico écrit, $($sortie.Length) octets"
