using System.IO;

namespace ConvertEverything;

/// <summary>Les familles de fichiers, reconnues à l'extension. Chacune a sa ligne de formats dans la fenêtre.</summary>
public enum Famille { Image, Video, Son, Pdf, Texte, Tableur, Diapo, Archive, SousTitres, Inconnue }

/// <summary>Les rubriques de la fenêtre (2.0) : un menu par type de fichier, chacun avec ses propres réglages.</summary>
public enum Rubrique { Photos, Videos, Sons, Documents, Pdf, Archives }

/// <summary>La qualité d'une photo ou d'un son compressés (JPEG, WebP, AVIF, MP3, M4A, OGG, Opus).</summary>
public enum Qualite { Maximale, Haute, Legere }

/// <summary>Ce qu'on fait des PDF déposés.</summary>
public enum ActionPdf { Convertir, Fusionner, Extraire, Separer, Proteger }

/// <summary>
/// Les réglages d'une conversion, au-delà du format : taille, qualité, extrait, son… Par défaut, rien ne change
/// (même comportement que la 1.0).
/// </summary>
public sealed record Reglages
{
    /// <summary>Photos : le plus grand côté ramené à cette taille en pixels, sans jamais agrandir. 0 = taille d'origine.</summary>
    public int TailleMax { get; init; }
    /// <summary>Photos et sons compressés.</summary>
    public Qualite Qualite { get; init; } = Qualite.Haute;
    /// <summary>Vidéos : le petit côté ramené à cette taille (1080 = « 1080p »), sans jamais agrandir. 0 = d'origine.</summary>
    public int Definition { get; init; }
    /// <summary>Vidéos : sortir sans la piste son.</summary>
    public bool SansSon { get; init; }
    /// <summary>Vidéos et sons : ne garder qu'un extrait.</summary>
    public TimeSpan? Debut { get; init; }
    public TimeSpan? Fin { get; init; }
    /// <summary>Sons : volume égalisé (−16 LUFS, le niveau des plateformes d'écoute).</summary>
    public bool Normaliser { get; init; }
    /// <summary>Où écrire les fichiers obtenus. Null = à côté de l'original.</summary>
    public string? DossierSortie { get; init; }

    public static readonly Reglages ParDefaut = new();

    /// <summary>
    /// Ces réglages changent-ils le fichier même quand il est déjà au bon format ? (une photo JPEG réduite reste un JPEG,
    /// mais il y a bien quelque chose à faire)
    /// </summary>
    public bool Transforme(Famille f) => f switch
    {
        Famille.Image => TailleMax > 0,
        Famille.Video => Definition > 0 || SansSon || Debut is not null || Fin is not null,
        Famille.Son => Normaliser || Debut is not null || Fin is not null,
        _ => false,
    };
}

/// <summary>Un format d'arrivée : son nom sur la touche, son extension, et une bulle d'aide.</summary>
public sealed record Format(string Code, string Extension, string Aide);

/// <summary>
/// La table des conversions : qui sait devenir quoi, et les lignes de commande de ffmpeg et de Ghostscript.
/// Rien ici ne lance quoi que ce soit, tout est testé sans interface (tests\FormatsTests.cs).
/// </summary>
public static class Formats
{
    private static readonly Dictionary<string, Famille> ParExtension = Construire(
        (Famille.Image, ".jpg .jpeg .jpe .jfif .png .webp .bmp .tif .tiff .gif .heic .heif .avif .jxl .tga .ico .svg .ppm .pgm .pcx .psd "
                        + ".cr2 .cr3 .crw .nef .nrw .arw .srf .sr2 .dng .orf .rw2 .raf .pef .srw .x3f .3fr .iiq .rwl .erf .mrw .kdc"),
        (Famille.Video, ".mp4 .mov .mkv .avi .m4v .webm .wmv .mts .m2ts .ts .3gp .mpg .mpeg .flv .vob .ogv .asf .divx .f4v"),
        (Famille.Son, ".wav .flac .aif .aiff .mp3 .m4a .aac .ogg .oga .opus .wma .alac .ape .wv .amr .ac3 .dts .mka"),
        (Famille.Pdf, ".pdf"),
        (Famille.Texte, ".doc .docx .docm .dot .dotx .odt .rtf .txt .htm .html .wpd .wps"),
        (Famille.Tableur, ".xls .xlsx .xlsm .xlsb .ods .csv"),
        (Famille.Diapo, ".ppt .pptx .pptm .pps .ppsx .odp"),
        (Famille.Archive, ".zip .7z .rar .tar .tgz .tbz .tbz2 .txz .gz .bz2 .xz .cab .iso .lzh .arj .z .cpio .wim"),
        (Famille.SousTitres, ".srt .vtt .ass .ssa .ttml .sub"));

    private static readonly string[] Raw =
        [".cr2", ".cr3", ".crw", ".nef", ".nrw", ".arw", ".srf", ".sr2", ".dng", ".orf", ".rw2", ".raf", ".pef", ".srw", ".x3f", ".3fr", ".iiq", ".rwl", ".erf", ".mrw", ".kdc"];

    private static Dictionary<string, Famille> Construire(params (Famille famille, string extensions)[] familles)
    {
        var table = new Dictionary<string, Famille>(StringComparer.OrdinalIgnoreCase);
        foreach (var (famille, extensions) in familles)
            foreach (var e in extensions.Split(' ', StringSplitOptions.RemoveEmptyEntries)) table[e] = famille;
        return table;
    }

    public static Famille Reconnaitre(string chemin) =>
        ParExtension.TryGetValue(Path.GetExtension(chemin), out var f) ? f : Famille.Inconnue;

    public static bool EstRaw(string chemin) => Raw.Contains(Path.GetExtension(chemin).ToLowerInvariant());

    /// <summary>Le menu où range un fichier de cette famille. Les sous-titres vont avec les vidéos.</summary>
    public static Rubrique? RubriqueDe(Famille f) => f switch
    {
        Famille.Image => Rubrique.Photos,
        Famille.Video or Famille.SousTitres => Rubrique.Videos,
        Famille.Son => Rubrique.Sons,
        Famille.Texte or Famille.Tableur or Famille.Diapo => Rubrique.Documents,
        Famille.Pdf => Rubrique.Pdf,
        Famille.Archive => Rubrique.Archives,
        _ => null,
    };

    public static string NomDeRubrique(Rubrique r) => r switch
    {
        Rubrique.Photos => "Photos",
        Rubrique.Videos => "Vidéos",
        Rubrique.Sons => "Sons",
        Rubrique.Documents => "Documents",
        Rubrique.Pdf => "PDF",
        _ => "Archives",
    };

    /// <summary>
    /// « 90 », « 1:30 », « 01:02:03 » ou « 1:30,5 » → un temps. Vide → null (pas de limite). Faux si ce n'est pas un temps.
    /// </summary>
    public static bool LireTemps(string? texte, out TimeSpan? temps)
    {
        temps = null;
        var t = (texte ?? "").Trim().Replace(',', '.');
        if (t.Length == 0) return true;
        var morceaux = t.Split(':');
        if (morceaux.Length > 3) return false;
        double secondes = 0;
        foreach (var m in morceaux)
        {
            if (!double.TryParse(m, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) || v < 0)
                return false;
            secondes = secondes * 60 + v;
        }
        temps = TimeSpan.FromSeconds(secondes);
        return true;
    }

    /// <summary>« 00:01:30.000 », pour ffmpeg.</summary>
    public static string TempsPourFfmpeg(TimeSpan t) => t.ToString(@"hh\:mm\:ss\.fff", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Une liste de pages tapée par quelqu'un : « 1-3, 5, 8- » → « 1-3,5,8- » (la forme qu'attend Ghostscript).
    /// Null si ce n'est pas une liste de pages.
    /// </summary>
    public static string? ListeDePages(string? texte)
    {
        var morceaux = (texte ?? "").Replace(" ", "").Replace(';', ',').Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (morceaux.Length == 0) return null;
        foreach (var m in morceaux)
        {
            var bornes = m.Split('-');
            if (bornes.Length > 2 || !int.TryParse(bornes[0], out var de) || de < 1) return null;
            if (bornes.Length == 2 && bornes[1].Length > 0 && (!int.TryParse(bornes[1], out var a) || a < de)) return null;
        }
        return string.Join(',', morceaux);
    }

    public static string Libelle(Famille f) => f switch
    {
        Famille.Image => "IMAGE",
        Famille.Video => "VIDÉO",
        Famille.Son => "SON",
        Famille.Pdf => "PDF",
        Famille.Texte => "TEXTE",
        Famille.Tableur => "TABLEUR",
        Famille.Diapo => "DIAPOS",
        Famille.Archive => "ARCHIVE",
        Famille.SousTitres => "SOUS-TITRES",
        _ => "?",
    };

    /// <summary>L'étiquette de la ligne de formats dans la fenêtre.</summary>
    public static string Titre(Famille f) => f switch
    {
        Famille.Image => "IMAGES EN",
        Famille.Video => "VIDÉOS EN",
        Famille.Son => "SONS EN",
        Famille.Pdf => "PDF EN",
        Famille.Texte => "TEXTES EN",
        Famille.Tableur => "TABLEURS EN",
        Famille.Diapo => "DIAPOS EN",
        Famille.Archive => "ARCHIVES EN",
        Famille.SousTitres => "SOUS-TITRES",
        _ => "",
    };

    public static IReadOnlyList<Format> Cibles(Famille f) => f switch
    {
        Famille.Image =>
        [
            new("JPEG", ".jpg", "La photo que tout le monde sait ouvrir. La transparence devient du blanc."),
            new("PNG", ".png", "Sans aucune perte, garde la transparence. Pour les captures, logos, dessins."),
            new("WEBP", ".webp", "Le format des sites web, plus léger que le JPEG."),
            new("AVIF", ".avif", "Le plus léger de tous, pour le web récent."),
            new("TIFF", ".tif", "Sans perte, pour l'impression et les archives."),
            new("BMP", ".bmp", "Image brute, pour les vieux logiciels."),
            new("ICO", ".ico", "Icône Windows ou favicon, en 256 × 256 au plus."),
            new("GIF", ".gif", "256 couleurs, pour les vieux usages."),
            new("PDF", ".pdf", "Toutes les images dans un seul PDF, une par page, dans l'ordre de la liste."),
        ],
        Famille.Video =>
        [
            new("MP4", ".mp4", "Se lit partout : téléphone, télé, réseaux, montage. Image H.264, son AAC."),
            new("MKV", ".mkv", "Recopié sans réencodage quand c'est possible (instantané, aucune perte)."),
            new("MOV", ".mov", "Pour Apple et le montage. Recopié sans réencodage quand c'est possible."),
            new("WEBM", ".webm", "Le format vidéo du web (VP9 et Opus)."),
            new("AVI", ".avi", "Pour les vieux lecteurs et logiciels."),
            new("GIF", ".gif", "Animation sans son, 480 px de large, 12 images par seconde."),
            new("WEBP", ".webp", "Animation sans son, plus légère et plus belle qu'un GIF."),
            new("MP3", ".mp3", "Le son seul."),
            new("WAV", ".wav", "Le son seul, sans perte, pour le montage audio."),
        ],
        Famille.Son =>
        [
            new("MP3", ".mp3", "Se lit partout. Haute qualité (environ 190 kbit/s)."),
            new("WAV", ".wav", "Sans perte et sans compression, pour le montage."),
            new("FLAC", ".flac", "Sans perte, deux fois plus léger qu'un WAV."),
            new("M4A", ".m4a", "AAC, le format d'Apple, 256 kbit/s."),
            new("OGG", ".ogg", "Vorbis, libre."),
            new("OPUS", ".opus", "Le plus efficace aujourd'hui, 160 kbit/s."),
            new("AIFF", ".aiff", "Sans perte, l'équivalent Apple du WAV."),
        ],
        Famille.Pdf =>
        [
            new("WORD", ".docx", "Le texte dans un document Word modifiable. La mise en page reste approchée."),
            new("JPEG", ".jpg", "Une image par page, en 200 dpi, rangées dans un dossier."),
            new("PNG", ".png", "Une image par page, sans perte, rangées dans un dossier."),
            new("TEXTE", ".txt", "Le texte seul, sans la mise en page."),
        ],
        Famille.Texte =>
        [
            new("PDF", ".pdf", "Mis en page à l'identique, pour envoyer ou imprimer."),
            new("DOCX", ".docx", "Word récent."),
            new("ODT", ".odt", "LibreOffice."),
            new("RTF", ".rtf", "Texte mis en forme, lu par tous les traitements de texte."),
            new("TXT", ".txt", "Le texte seul, en UTF-8."),
        ],
        Famille.Tableur =>
        [
            new("PDF", ".pdf", "Toutes les feuilles, mises en page pour l'impression."),
            new("XLSX", ".xlsx", "Excel récent."),
            new("ODS", ".ods", "LibreOffice."),
            new("CSV", ".csv", "La première feuille en texte, en UTF-8."),
        ],
        Famille.Diapo =>
        [
            new("PDF", ".pdf", "Une page par diapositive."),
            new("PPTX", ".pptx", "PowerPoint récent."),
            new("ODP", ".odp", "LibreOffice."),
            new("JPEG", ".jpg", "Une image par diapositive, rangées dans un dossier."),
            new("PNG", ".png", "Une image par diapositive, rangées dans un dossier."),
        ],
        Famille.Archive =>
        [
            new("ZIP", ".zip", "S'ouvre partout, sans rien installer."),
            new("7Z", ".7z", "Plus serré. Windows 11 l'ouvre sans rien installer."),
            new("TAR", ".tar", "Pour Linux et les serveurs."),
            new("DOSSIER", "", "Extraire : le contenu dans un dossier du même nom."),
        ],
        Famille.SousTitres =>
        [
            new("SRT", ".srt", "Le plus répandu."),
            new("VTT", ".vtt", "Pour le web et YouTube."),
            new("ASS", ".ass", "Avec styles, pour les lecteurs avancés."),
        ],
        _ => [],
    };

    public static string Defaut(Famille f) => f switch
    {
        Famille.Image => "JPEG",
        Famille.Video => "MP4",
        Famille.Son => "MP3",
        Famille.Pdf => "WORD",
        Famille.Texte or Famille.Tableur or Famille.Diapo => "PDF",
        Famille.Archive => "ZIP",
        Famille.SousTitres => "SRT",
        _ => "",
    };

    public static Format Trouver(Famille f, string code) => Cibles(f).First(c => c.Code == code);

    private static readonly string[][] Equivalents =
        [[".jpg", ".jpeg", ".jpe", ".jfif"], [".tif", ".tiff"], [".aif", ".aiff"], [".htm", ".html"], [".ass", ".ssa"]];

    /// <summary>Le fichier est-il déjà dans ce format ? (« .jpeg » est déjà du JPEG.)</summary>
    public static bool DejaAuFormat(string chemin, Format f)
    {
        var ext = Path.GetExtension(chemin).ToLowerInvariant();
        if (f.Extension.Length == 0) return false;
        if (ext == f.Extension) return true;
        return Equivalents.Any(g => g.Contains(ext) && g.Contains(f.Extension));
    }

    /// <summary>Cette conversion donne-t-elle plusieurs fichiers, rangés dans un dossier ?</summary>
    public static bool DonneUnDossier(Famille f, Format c) =>
        (f is Famille.Pdf or Famille.Diapo && c.Code is "JPEG" or "PNG") || (f == Famille.Archive && c.Code == "DOSSIER");

    /// <summary>Les doubles extensions d'archives, gardées entières (« sauvegarde.tar.gz » s'appelle « sauvegarde »).</summary>
    public static string NomSansExtension(string chemin)
    {
        var nom = Path.GetFileName(chemin);
        foreach (var d in new[] { ".tar.gz", ".tar.bz2", ".tar.xz" })
            if (nom.EndsWith(d, StringComparison.OrdinalIgnoreCase)) return nom[..^d.Length];
        return Path.GetFileNameWithoutExtension(nom);
    }

    /// <summary>Le fichier d'arrivée, à côté de l'original, sous le même nom : « photo.png », puis « photo (2).png »…</summary>
    public static string Cible(string chemin, Format f, string? dossierSortie = null)
    {
        var dossier = dossierSortie ?? Path.GetDirectoryName(chemin) ?? "";
        var racine = NomSansExtension(chemin);
        var cible = Path.Combine(dossier, racine + f.Extension);
        for (var n = 2; File.Exists(cible) || Directory.Exists(cible); n++) cible = Path.Combine(dossier, $"{racine} ({n}){f.Extension}");
        return cible;
    }

    /// <summary>
    /// Le PDF qui réunit des images : au nom de l'image s'il n'y en a qu'une, sinon au nom du dossier de la première
    /// (« Vacances.pdf »), rangé dans ce dossier.
    /// </summary>
    public static string CibleDuPdf(IReadOnlyList<string> images, string? dossierSortie = null)
    {
        var pdf = Trouver(Famille.Image, "PDF");
        if (images.Count == 1) return Cible(images[0], pdf, dossierSortie);
        var dossier = Path.GetDirectoryName(images[0]) ?? "";
        var nom = Path.GetFileName(dossier.TrimEnd(Path.DirectorySeparatorChar));
        if (string.IsNullOrEmpty(nom)) nom = "Images";
        return Cible(Path.Combine(dossier, nom + ".x"), pdf, dossierSortie);
    }

    /// <summary>Un PDF obtenu à partir d'un autre : « rapport (pages 1-3).pdf », « rapport (protégé).pdf »…</summary>
    public static string CiblePdf(string source, string precision, string? dossierSortie = null)
    {
        var pdf = new Format("PDF", ".pdf", "");
        var dossier = dossierSortie ?? Path.GetDirectoryName(source) ?? "";
        return Cible(Path.Combine(dossier, $"{NomSansExtension(source)} ({precision}).x"), pdf, dossierSortie);
    }

    /// <summary>Le dossier d'arrivée d'une conversion qui donne plusieurs fichiers : « rapport (pages) », « archive »…</summary>
    public static string DossierCible(string chemin, Famille f, string? dossierSortie = null)
    {
        var parent = dossierSortie ?? Path.GetDirectoryName(chemin) ?? "";
        var racine = NomSansExtension(chemin) + f switch { Famille.Pdf => " (pages)", Famille.Diapo => " (diapos)", _ => "" };
        var cible = Path.Combine(parent, racine);
        for (var n = 2; File.Exists(cible) || Directory.Exists(cible); n++) cible = Path.Combine(parent, $"{racine} ({n})");
        return cible;
    }

    // ------------------------------------------------------------------ images

    /// <summary>
    /// Une image vers une autre. Un JPEG, un BMP ou une page de PDF n'ont pas de transparence : elle est posée sur du blanc
    /// (sinon elle sortirait noire). Un SVG est dessiné à 2048 px de large, assez pour l'imprimer.
    /// </summary>
    public static List<string> Image(string source, string sortie, Format f, Reglages? r = null)
    {
        r ??= Reglages.ParDefaut;
        var args = new List<string> { "-hide_banner", "-nostdin", "-y" };
        if (Path.GetExtension(source).Equals(".svg", StringComparison.OrdinalIgnoreCase)) args.AddRange(["-width", "2048"]);
        args.AddRange(["-i", source, "-map_metadata", "-1"]);

        // Réduite si on l'a demandé : le plus grand côté ramené à TailleMax, proportions gardées, jamais agrandie.
        var n = r.TailleMax;
        var reduire = n > 0 ? $"scale='min(iw,{n})':'min(ih,{n})':force_original_aspect_ratio=decrease:flags=lanczos," : "";
        var surBlanc = $"[0:v]{reduire}format=rgba[i];color=c=white,format=rgba[f];[f][i]scale2ref[f][i];[f][i]overlay=shortest=1";
        string Filtre(string suite) => reduire.Length == 0 ? suite : reduire + suite;
        var vf = reduire.Length == 0 ? new List<string>() : ["-vf", reduire.TrimEnd(',')];
        switch (f.Code)
        {
            case "JPEG":
                var q = r.Qualite switch { Qualite.Maximale => "2", Qualite.Legere => "6", _ => "3" };
                args.AddRange(["-filter_complex", surBlanc + ",format=yuvj444p", "-frames:v", "1", "-c:v", "mjpeg", "-q:v", q, "-huffman", "optimal"]);
                break;
            case "BMP":
                args.AddRange(["-filter_complex", surBlanc + ",format=bgr24", "-frames:v", "1", "-c:v", "bmp"]);
                break;
            case "PNG":
                args.AddRange(["-map", "0:v:0", .. vf, "-frames:v", "1", "-c:v", "png", "-pred", "mixed"]);
                break;
            case "WEBP":
                var qw = r.Qualite switch { Qualite.Maximale => "97", Qualite.Legere => "75", _ => "90" };
                args.AddRange(["-map", "0:v:0", .. vf, "-frames:v", "1", "-c:v", "libwebp", "-quality", qw]);
                break;
            case "AVIF":
                var crf = r.Qualite switch { Qualite.Maximale => "16", Qualite.Legere => "32", _ => "24" };
                args.AddRange(["-map", "0:v:0", .. vf, "-frames:v", "1", "-c:v", "libaom-av1", "-still-picture", "1", "-crf", crf, "-cpu-used", "6", "-pix_fmt", "yuv444p"]);
                break;
            case "TIFF":
                args.AddRange(["-map", "0:v:0", .. vf, "-frames:v", "1", "-c:v", "tiff", "-compression_algo", "deflate"]);
                break;
            case "ICO":
                // Une icône fait 256 × 256 au plus, carrée : l'image y est centrée, sur fond transparent.
                args.AddRange(["-map", "0:v:0", "-frames:v", "1", "-vf",
                    "scale=256:256:force_original_aspect_ratio=decrease,format=rgba,pad=256:256:(ow-iw)/2:(oh-ih)/2:color=0x00000000",
                    "-c:v", "png"]);
                break;
            case "GIF":
                args.AddRange(["-map", "0:v:0", "-frames:v", "1", "-vf", Filtre("split[a][b];[a]palettegen=reserve_transparent=1[p];[b][p]paletteuse")]);
                break;
            default:
                throw new ArgumentException($"Format d'image inconnu : {f.Code}");
        }
        args.AddRange(["-update", "1", sortie]);
        return args;
    }

    // ------------------------------------------------------------------ vidéos

    /// <summary>Recopie sans réencodage (MKV, MOV) : instantané et sans perte, quand les codecs le permettent.</summary>
    /// <summary>L'extrait demandé, en options d'entrée : ffmpeg ne lit que ce morceau (rapide, et précis en réencodage).</summary>
    private static List<string> Extrait(Reglages r)
    {
        var a = new List<string>();
        if (r.Debut is { } d && d > TimeSpan.Zero) a.AddRange(["-ss", TempsPourFfmpeg(d)]);
        if (r.Fin is { } fin) a.AddRange(["-to", TempsPourFfmpeg(fin)]);
        return a;
    }

    /// <summary>Recopie sans réencodage (MKV, MOV) : instantané et sans perte, quand les codecs le permettent.</summary>
    public static List<string> VideoRecopiee(string source, string sortie, Reglages? r = null)
    {
        r ??= Reglages.ParDefaut;
        return ["-hide_banner", "-nostdin", "-y", .. Extrait(r), "-i", source, "-map", "0", .. (r.SansSon ? (string[])["-map", "-0:a"] : []),
                "-c", "copy", "-progress", "pipe:1", "-nostats", sortie];
    }

    /// <summary>La recopie ne sait pas changer la définition : il faut alors réencoder.</summary>
    public static bool PeutRecopier(Format f, Reglages r) => f.Code is "MKV" or "MOV" && r.Definition == 0;

    public static List<string> Video(string source, string sortie, Format f, Reglages? r = null)
    {
        r ??= Reglages.ParDefaut;
        var args = new List<string> { "-hide_banner", "-nostdin", "-y" };
        args.AddRange(Extrait(r));
        args.AddRange(["-i", source]);
        // Le petit côté ramené à la définition choisie (une vidéo de téléphone en hauteur garde ses 1080 de large),
        // jamais agrandi, puis des dimensions paires comme le veut H.264.
        var h = r.Definition;
        var reduire = h > 0
            ? $"scale='if(gte(iw,ih),-2,min(iw,{h}))':'if(gte(iw,ih),min(ih,{h}),-2)':flags=lanczos,"
            : "";
        string[] son = r.SansSon ? ["-an"] : ["-map", "0:a?"];
        switch (f.Code)
        {
            case "MP4" or "MKV" or "MOV":
                args.AddRange(["-map", "0:v:0", .. son, "-c:v", "libx264", "-preset", "medium", "-crf", "20", "-pix_fmt", "yuv420p",
                    "-vf", reduire + "scale=trunc(iw/2)*2:trunc(ih/2)*2", "-c:a", "aac", "-b:a", "192k"]);
                if (f.Code != "MKV") args.AddRange(["-movflags", "+faststart"]);
                break;
            case "WEBM":
                args.AddRange(["-map", "0:v:0", .. son, "-c:v", "libvpx-vp9", "-crf", "32", "-b:v", "0", "-row-mt", "1",
                    "-deadline", "good", "-cpu-used", "4", "-c:a", "libopus", "-b:a", "128k"]);
                if (reduire.Length > 0) args.AddRange(["-vf", reduire + "scale=trunc(iw/2)*2:trunc(ih/2)*2"]);
                break;
            case "AVI":
                args.AddRange(["-map", "0:v:0", .. son, "-c:v", "mpeg4", "-vtag", "xvid", "-q:v", "3", "-c:a", "libmp3lame", "-q:a", "2"]);
                if (reduire.Length > 0) args.AddRange(["-vf", reduire + "scale=trunc(iw/2)*2:trunc(ih/2)*2"]);
                break;
            case "GIF":
                args.AddRange(["-an", "-vf",
                    "fps=12,scale='min(480,iw)':-2:flags=lanczos,split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=5",
                    "-loop", "0"]);
                break;
            case "WEBP":
                args.AddRange(["-an", "-vf", "fps=15,scale='min(640,iw)':-2:flags=lanczos", "-c:v", "libwebp_anim", "-quality", "75", "-loop", "0"]);
                break;
            case "MP3":
                args.AddRange(["-vn", "-map", "0:a:0", "-c:a", "libmp3lame", "-q:a", "2"]);
                break;
            case "WAV":
                args.AddRange(["-vn", "-map", "0:a:0", "-c:a", "pcm_s16le"]);
                break;
            default:
                throw new ArgumentException($"Format vidéo inconnu : {f.Code}");
        }
        args.AddRange(["-map_metadata", "0", "-progress", "pipe:1", "-nostats", sortie]);
        return args;
    }

    // -------------------------------------------------------------------- sons

    public static List<string> Son(string source, string sortie, Format f, Reglages? r = null)
    {
        r ??= Reglages.ParDefaut;
        var args = new List<string> { "-hide_banner", "-nostdin", "-y" };
        args.AddRange(Extrait(r));
        args.AddRange(["-i", source, "-map", "0:a:0", "-vn", "-map_metadata", "0"]);
        var max = r.Qualite == Qualite.Maximale;
        var legere = r.Qualite == Qualite.Legere;
        args.AddRange(f.Code switch
        {
            "MP3" => max ? ["-c:a", "libmp3lame", "-b:a", "320k", "-id3v2_version", "3"]
                         : ["-c:a", "libmp3lame", "-q:a", legere ? "6" : "2", "-id3v2_version", "3"],
            "WAV" => ["-c:a", "pcm_s16le"],
            "FLAC" => ["-c:a", "flac", "-compression_level", "8"],
            "M4A" => ["-c:a", "aac", "-b:a", max ? "320k" : legere ? "128k" : "256k", "-movflags", "+faststart"],
            "OGG" => ["-c:a", "libvorbis", "-q:a", max ? "9" : legere ? "3" : "6"],
            "OPUS" => ["-c:a", "libopus", "-b:a", max ? "256k" : legere ? "96k" : "160k"],
            "AIFF" => ["-c:a", "pcm_s16be"],
            _ => throw new ArgumentException($"Format de son inconnu : {f.Code}"),
        });
        // Le volume égalisé à −16 LUFS. Le filtre travaille en interne à 192 kHz : on revient à une fréquence normale.
        if (r.Normaliser) args.AddRange(["-af", "loudnorm=I=-16:TP=-1.5:LRA=11", "-ar", f.Code == "OPUS" ? "48000" : "44100"]);
        args.AddRange(["-progress", "pipe:1", "-nostats", sortie]);
        return args;
    }

    // ------------------------------------------------------------- sous-titres

    public static List<string> SousTitres(string source, string sortie) => ["-hide_banner", "-nostdin", "-y", "-i", source, sortie];

    // ---------------------------------------------------------------------- PDF

    private static List<string> Ghostscript(string appareil, string sortie, string source, params string[] reglages)
    {
        var args = new List<string> { "-dSAFER", "-dBATCH", "-dNOPAUSE", "-dQUIET", "-sDEVICE=" + appareil };
        args.AddRange(reglages);
        args.Add("-sOutputFile=" + sortie);
        args.Add(source);
        return args;
    }

    /// <summary>
    /// Une image par page, à 200 dpi, rangées dans <paramref name="dossier"/> : « page-001.jpg »…
    /// Ghostscript lit « % » comme le modèle de numérotation : un « % » du chemin doit être doublé.
    /// </summary>
    public static List<string> PdfEnImages(string source, string dossier, Format f)
    {
        var modele = Path.Combine(dossier.Replace("%", "%%"), "page-%03d" + f.Extension);
        return f.Code == "PNG"
            ? Ghostscript("png16m", modele, source, "-r200", "-dTextAlphaBits=4", "-dGraphicsAlphaBits=4")
            : Ghostscript("jpeg", modele, source, "-r200", "-dJPEGQ=90", "-dTextAlphaBits=4", "-dGraphicsAlphaBits=4");
    }

    public static List<string> PdfEnTexte(string source, string sortie) => Ghostscript("txtwrite", sortie.Replace("%", "%%"), source);

    /// <summary>PDF vers Word par Ghostscript, quand Word n'est pas installé (moins fidèle que Word).</summary>
    public static List<string> PdfEnWord(string source, string sortie) => Ghostscript("docxwrite", sortie.Replace("%", "%%"), source);

    // ------------------------------------------------- outils PDF (2.0)

    private static readonly string[] PdfFidele = ["-dPDFSETTINGS=/default", "-dAutoRotatePages=/None", "-dCompatibilityLevel=1.7"];

    /// <summary>Plusieurs PDF bout à bout, dans l'ordre donné.</summary>
    public static List<string> Fusion(IReadOnlyList<string> sources, string sortie)
    {
        var args = Ghostscript("pdfwrite", sortie.Replace("%", "%%"), sources[0], PdfFidele);
        args.AddRange(sources.Skip(1));
        return args;
    }

    /// <summary>Seulement ces pages (« 1-3,5,8- »), dans un nouveau PDF.</summary>
    public static List<string> Pages(string source, string sortie, string liste) =>
        Ghostscript("pdfwrite", sortie.Replace("%", "%%"), source, [.. PdfFidele, "-sPageList=" + liste]);

    /// <summary>Un PDF par page, rangés dans <paramref name="dossier"/> : « page-001.pdf »…</summary>
    public static List<string> Separer(string source, string dossier) =>
        Ghostscript("pdfwrite", Path.Combine(dossier.Replace("%", "%%"), "page-%03d.pdf"), source, PdfFidele);

    /// <summary>
    /// Protégé par un mot de passe (chiffrement 128 bits, révision 3 : la plus récente que Ghostscript sait écrire, lue par
    /// tous les lecteurs de PDF) : il faut le mot de passe pour l'ouvrir.
    /// Le même sert de mot de passe propriétaire, pour qu'on puisse ensuite tout faire du document une fois ouvert.
    /// </summary>
    public static List<string> Proteger(string source, string sortie, string motDePasse) =>
        Ghostscript("pdfwrite", sortie.Replace("%", "%%"), source,
            ["-dPDFSETTINGS=/default", "-dAutoRotatePages=/None", "-dCompatibilityLevel=1.4",
             "-sOwnerPassword=" + motDePasse, "-sUserPassword=" + motDePasse, "-dEncryptionR=3", "-dKeyLength=128", "-dPermissions=-4"]);
}
