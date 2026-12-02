# Convert Everything

Le troisième de la famille, après Download Everything et Compress Everything : **on glisse n'importe quoi, on choisit le
format d'arrivée, c'est converti.** Images, photos, vidéos, sons, PDF, Word, Excel, PowerPoint, archives, sous-titres.
Un seul `.exe` (Windows 10 et 11), sans installation : .NET, ffmpeg, Ghostscript et 7-Zip voyagent dedans.
© Dorian BOYER. Créé le 02/12/2026 dans l'atelier d'applis.

## S'en servir

**Télécharger l'exe** : page [Releases](https://github.com/Abrupt69/convert-everything/releases/latest), fichier
`ConvertEverything.exe`. On le lance, c'est tout (rien à installer, rien à compiler).

1. Glisser des fichiers ou des dossiers (sous-dossiers compris) sur la fenêtre, ou directement sur l'icône de l'exe.
2. Une ligne apparaît pour chaque famille déposée (« IMAGES EN », « VIDÉOS EN »…) : y choisir le format d'arrivée.
   Sous les touches, une phrase dit à quoi sert ce format.
3. Choisir quoi faire des **originaux** : **Garder** (le fichier converti arrive à côté, sous le même nom) ou **Remplacer**
   (une fois la conversion réussie, l'original part à la corbeille, d'où on peut le reprendre).
4. **Convertir.** Un fichier déjà dans le bon format est laissé tel quel (« déjà en JPEG »). Changer de format ensuite remet
   les fichiers en attente : on peut sortir la même photo en PNG puis en WebP sans la redéposer.

| Ce qu'on dépose | Ce qui peut en sortir | Par |
|---|---|---|
| Image, photo (jpg, png, webp, heic, avif, jxl, tiff, bmp, gif, svg, ico, psd…) et RAW (cr2, nef, arw, dng…) | JPEG, PNG, WebP, AVIF, TIFF, BMP, ICO (256 px), GIF, **PDF** (toutes les images d'un dossier dans un seul PDF, une par page) | ffmpeg, Windows pour les RAW |
| Vidéo (mp4, mov, mkv, avi, webm, wmv, mts, flv…) | MP4, MKV et MOV (recopiés sans réencodage quand c'est possible), WebM, AVI, GIF ou WebP animé, MP3 ou WAV (le son seul) | ffmpeg |
| Son (wav, flac, mp3, m4a, ogg, opus, wma, aiff…) | MP3, WAV, FLAC, M4A, OGG, Opus, AIFF | ffmpeg |
| PDF | **Word** (le texte, modifiable ; la mise en page reste approchée), une image JPEG ou PNG par page, le texte seul | Ghostscript |
| Texte (doc, docx, odt, rtf, txt, html) | PDF, DOCX, ODT, RTF, TXT | Word |
| Tableur (xls, xlsx, ods, csv) | PDF, XLSX, ODS, CSV (point-virgule, à la française) | Excel |
| Présentation (ppt, pptx, odp) | PDF, PPTX, ODP, une image JPEG ou PNG par diapositive | PowerPoint |
| Archive (zip, 7z, rar, tar, tar.gz, iso, cab…) | ZIP, 7Z, TAR, ou **Dossier** (extraire) | 7-Zip |
| Sous-titres (srt, vtt, ass, ssa) | SRT, VTT, ASS | ffmpeg |

Les textes, tableurs et présentations passent par Word, Excel et PowerPoint, en coulisse et sans fenêtre : ce sont eux qui
lisent le mieux leurs propres fichiers. Sur un PC sans Office, ces lignes l'indiquent en rouge et le reste fonctionne.
Les macros des documents ne sont jamais exécutées, et un document protégé par mot de passe échoue au lieu d'en demander un.

## Pour le développeur

```powershell
dotnet test tests                       # 74 tests, de bout en bout avec les vrais ffmpeg, Ghostscript, 7-Zip et Office du poste
..\..\outils\construire.ps1 . -Nom ConvertEverything -Version 1.0.0   # l'exe dans ..\..\sorties\ConvertEverything\app
pwsh -File creer-icone.ps1 [-Apercu apercu.png]                       # redessine icone.ico (deux flèches qui se croisent)
```

- `Formats.cs` : famille de chaque fichier, formats d'arrivée, noms de sortie, lignes de commande. `Travaux.cs` : exécution,
  fichiers provisoires (`.partiel`), repli sur Windows pour les images que ffmpeg ne lit pas. `Bureautique.cs` : Word, Excel et
  PowerPoint par COM (liaison tardive, aucune dépendance à Office à la compilation). `PdfImages.cs` : le PDF d'images, écrit à la
  main, JPEG posés tels quels. Aucun ne connaît la fenêtre, d'où les tests.
- `Outils.cs` + `Charge\` : ffmpeg (pris chez Download Everything, `%LOCALAPPDATA%\Download Everything`), Ghostscript
  (`C:\Program Files\gs\gs10.08.0`) et 7-Zip (`C:\Program Files\7-Zip`) sont embarqués à la compilation, et déposés au premier
  lancement dans `%LOCALAPPDATA%\Convert Everything` seulement si le poste ne les a pas déjà.
- La fenêtre reprend tels quels les styles du « panneau avant » de Download Everything ; les lignes de formats sont construites
  par le code, une par famille présente.
- PDF → Word passe par Ghostscript, jamais par Word (02/12/2026) : Word piloté par un programme ouvre une boîte « Word va
  maintenant convertir votre PDF… » que ni `DisplayAlerts` ni le réglage `DisableConvertPdfWarning` ne retiennent, puis
  échoue (« La commande a échoué »), même visible et même après OK. Le test `PDF_en_Word` échoue au bout d'une minute
  plutôt que d'attendre un clic, si quelqu'un y revenait.
- PowerPoint n'a qu'une instance pour tout le monde : l'appli ne le ferme que s'il n'a plus aucune présentation ouverte
  (idem pour Word et Excel), pour ne jamais fermer le travail de l'utilisateur.

## Pas encore fait (02/12/2026)

EPUB et livres numériques (il faudrait Calibre), polices, JSON ↔ CSV, et Office sans Office (il faudrait LibreOffice).

## Licence

Le code de Convert Everything est sous **licence MIT** (voir `LICENSE`), libre et open source.

## Licences des outils embarqués

ffmpeg (LGPL/GPL selon la compilation, celle de Download Everything), Ghostscript 10.08 (**AGPL**, Artifex) et 7-Zip 26
(LGPL, avec la restriction unRAR : ne pas s'en servir pour recréer l'algorithme RAR, ce que l'appli ne fait pas).
Leurs textes de licence voyagent dans l'exe. Ils ne sont pas dans ce dépôt : ils sont pris sur le poste au moment de compiler.
Qui diffuse l'exe compilé diffuse aussi Ghostscript, et doit donc indiquer où trouver son code source
(https://github.com/ArtifexSoftware/ghostpdl).
