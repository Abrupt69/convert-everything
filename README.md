# Convert Everything

Le troisième de la famille, après Download Everything et Compress Everything : **on glisse n'importe quoi, on choisit le
format d'arrivée, c'est converti.** Images, photos, vidéos, sons, PDF, Word, Excel, PowerPoint, archives, sous-titres.
Un seul `.exe` (Windows 10 et 11), sans installation : .NET, ffmpeg, Ghostscript et 7-Zip voyagent dedans.
© Dorian BOYER. Créé le 02/12/2026 dans l'atelier d'applis.

![La rubrique Photos](captures/photos.png)

## S'en servir

**Télécharger l'exe** : page [Releases](https://github.com/Abrupt69/convert-everything/releases/latest), fichier
`ConvertEverything.exe`. On le lance, c'est tout (rien à installer, rien à compiler).

En haut, un menu par type de fichier : **Photos, Vidéos, Sons, Documents, PDF, Archives**. On glisse tout d'un coup
(fichiers, dossiers et sous-dossiers, ou directement sur l'icône de l'exe) : chaque fichier va de lui-même dans sa rubrique,
et le menu affiche combien chacune en a reçu. Chaque rubrique a ses propres réglages, et sous chaque choix une phrase dit à
quoi il sert. Dans la liste, chaque fichier annonce ce qui va lui arriver (« → JPEG · 1920 px », « → MP4 · 720p · muette »).

| Rubrique | Ce qu'on y règle |
|---|---|
| **Photos** (jpg, png, heic, webp, avif, tiff, gif, svg, psd, RAW…) | Le format (JPEG, PNG, WebP, AVIF, TIFF, BMP, ICO, GIF, ou **un PDF** avec toutes les photos d'un dossier), la **taille** (originale, 3840, 1920, 1280 ou 640 px sur le grand côté, jamais agrandie) et la **qualité** (maximale, haute, légère) |
| **Vidéos** (mp4, mov, mkv, avi, webm, mts… et leurs sous-titres srt, vtt, ass) | Le format (MP4, MKV, MOV, WebM, AVI, GIF ou WebP animé, ou le son seul en MP3 ou WAV), la **définition** (4K, 1080p, 720p, 480p, jamais agrandie, une vidéo en hauteur reste en hauteur), le **son** gardé ou enlevé, un **extrait** (de 1:30 à 2:45) |
| **Sons** (mp3, wav, flac, m4a, ogg, opus, wma, aiff…) | Le format, la **qualité** (jusqu'à 320 kbit/s en MP3), le **volume égalisé** (−16 LUFS, comme les plateformes d'écoute), un **extrait** |
| **Documents** (Word, Excel, PowerPoint, OpenDocument, RTF, CSV) | Un format pour les textes, un pour les tableurs, un pour les diapos (PDF, DOCX, XLSX, CSV, une image par diapo…) |
| **PDF** | **Convertir** (en Word, en images, en texte), **fusionner** tous les PDF de la liste en un seul, **extraire** des pages (« 1-3, 5, 8- »), **séparer** en un PDF par page, **protéger** par un mot de passe |
| **Archives** (zip, 7z, rar, tar, iso, cab…) | ZIP, 7Z, TAR, ou **Dossier** (extraire) |

Pour finir :

1. **Originaux** : **Garder** (le fichier converti arrive à côté) ou **Remplacer** (l'original part à la corbeille une fois la
   conversion réussie, et une photo réduite reprend son nom et sa place). Les outils PDF gardent toujours l'original.
2. **Destination** : **À côté** de chaque original, ou **Un dossier…** au choix.
3. **Convertir** traite tout ce qui attend, dans toutes les rubriques, chacune avec ses réglages. Un fichier déjà au bon format,
   sans rien à changer, est laissé tel quel. Changer un réglage remet les fichiers en attente : on peut sortir la même photo en
   PNG, puis en WebP réduite, sans la redéposer.

Les documents passent par Word, Excel et PowerPoint, en coulisse et sans fenêtre : ce sont eux qui lisent le mieux leurs
propres fichiers. Sur un PC sans Office, la rubrique l'indique en rouge et le reste fonctionne. Les macros ne sont jamais
exécutées, et un document protégé par mot de passe échoue au lieu d'en demander un.

## Pour le développeur

```powershell
dotnet test tests                       # 105 tests, de bout en bout avec les vrais ffmpeg, Ghostscript, 7-Zip et Office du poste
..\..\outils\construire.ps1 . -Nom ConvertEverything -Version 2.0.0   # l'exe dans ..\..\sorties\ConvertEverything\app
pwsh -File creer-icone.ps1 [-Apercu apercu.png]                       # redessine icone.ico (deux flèches qui se croisent)
```

- `Formats.cs` : famille de chaque fichier, formats d'arrivée, noms de sortie, lignes de commande. `Travaux.cs` : exécution,
  fichiers provisoires (`.partiel`), repli sur Windows pour les images que ffmpeg ne lit pas. `Bureautique.cs` : Word, Excel et
  PowerPoint par COM (liaison tardive, aucune dépendance à Office à la compilation). `PdfImages.cs` : le PDF d'images, écrit à la
  main, JPEG posés tels quels. Aucun ne connaît la fenêtre, d'où les tests.
- `Outils.cs` + `Charge\` : ffmpeg (pris chez Download Everything, `%LOCALAPPDATA%\Download Everything`), Ghostscript
  (`C:\Program Files\gs\gs10.08.0`) et 7-Zip (`C:\Program Files\7-Zip`) sont embarqués à la compilation, et déposés au premier
  lancement dans `%LOCALAPPDATA%\Convert Everything` seulement si le poste ne les a pas déjà.
- La fenêtre reprend tels quels les styles du « panneau avant » de Download Everything. Le menu des rubriques et les lignes
  de réglages de chacune sont construits par le code (`ConstruireLesReglages`), et reconstruits seulement quand un choix en
  fait apparaître d'autres, jamais pendant une saisie.
- Version 2.0 : un menu par type de fichier (03/12/2026, demande de Dorian : « le truc phare, mets le paquet »). Avant,
  une seule liste et une ligne de format par famille ; on ne pouvait ni réduire, ni couper, ni toucher aux PDF. Les réglages
  vivent dans `Reglages` (Formats.cs), passés à `Travaux.Convertir` : une conversion « déjà au format » n'est sautée que si
  aucun réglage ne transforme le fichier (`Reglages.Transforme`), sinon une photo JPEG ne pourrait pas être réduite en JPEG.
- Réduire ne fait jamais grossir : `scale='min(iw,N)':'min(ih,N)':force_original_aspect_ratio=decrease` pour les photos, et
  pour les vidéos le petit côté ramené à N, pour qu'une vidéo de téléphone en hauteur garde sa forme.
- Outils PDF par Ghostscript (`pdfwrite`) : fusion en lui donnant plusieurs entrées, extraction par `-sPageList`, séparation
  par un nom de sortie en `%03d`. Le mot de passe est en chiffrement RC4 128 bits (révision 3), le seul que Ghostscript sache
  écrire ; il suffit à empêcher l'ouverture, pas à résister à un attaquant outillé, d'où le mot « protéger » et pas
  « chiffrer ».
- Volume égalisé à −16 LUFS (`loudnorm`), la norme des plateformes d'écoute et des podcasts, et pas les −9 LUFS de Download
  Everything, réservés aux sets de DJ.
- Les tests de la fenêtre n'existent pas en xUnit : elle a été vérifiée le 03/12/2026 en la dessinant hors écran
  (`RenderTargetBitmap`) rubrique par rubrique, puis en lançant une vraie conversion de dix fichiers par ses propres méthodes.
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
