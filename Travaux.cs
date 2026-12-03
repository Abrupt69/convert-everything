using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ConvertEverything;

/// <summary>Le résultat d'un fichier : converti, déjà au bon format (rien à faire), ou en échec.</summary>
public enum Issue { Converti, DejaAuFormat, Echec }

/// <summary><paramref name="Sortie"/> est le fichier, ou le dossier, obtenu.</summary>
public sealed record Resultat(Issue Issue, string? Sortie = null);

/// <summary>
/// Fait le travail, fichier par fichier, sans rien savoir de la fenêtre.
/// L'avancement est rendu entre 0 et 1, ou -1 quand il est inconnu.
/// Tout est écrit sous un nom provisoire (« .partiel ») puis renommé : jamais de fichier à moitié fait.
/// </summary>
public sealed class Travaux(string? ffmpeg, string? ghostscript, string? septZip, Action<string> journal)
{
    private static readonly Regex MotifDeDuree = new(@"Duration:\s*(\d+:\d{2}:\d{2}(?:\.\d+)?)", RegexOptions.Compiled);

    public string? Ffmpeg { get; } = ffmpeg;
    public string? Ghostscript { get; } = ghostscript;
    public string? SeptZip { get; } = septZip;

    /// <summary>Cette conversion est-elle possible avec ce qu'il y a sur le poste ?</summary>
    public bool SaitFaire(Famille f, Format c) => f switch
    {
        Famille.Image or Famille.Video or Famille.Son or Famille.SousTitres => Ffmpeg is not null,
        Famille.Pdf => Ghostscript is not null,
        Famille.Texte => Bureautique.Word,
        Famille.Tableur => Bureautique.Excel,
        Famille.Diapo => Bureautique.PowerPoint,
        Famille.Archive => SeptZip is not null,
        _ => false,
    };

    /// <summary>Pourquoi ce n'est pas possible, en une phrase pour le journal.</summary>
    public static string Pourquoi(Famille f) => f switch
    {
        Famille.Texte => "Il faut Microsoft Word sur ce PC pour convertir les textes.",
        Famille.Tableur => "Il faut Microsoft Excel sur ce PC pour convertir les tableurs.",
        Famille.Diapo => "Il faut Microsoft PowerPoint sur ce PC pour convertir les présentations.",
        Famille.Pdf => "Ghostscript est introuvable.",
        Famille.Archive => "7-Zip est introuvable.",
        _ => "ffmpeg est introuvable.",
    };

    public async Task<Resultat> Convertir(string source, Famille f, Format c, Action<double> avancer, CancellationToken jeton,
                                          Reglages? r = null)
    {
        r ??= Reglages.ParDefaut;
        journal($"=== {Path.GetFileName(source)}  →  {c.Code}");
        if (Formats.DejaAuFormat(source, c) && !r.Transforme(f))
        {
            journal($"Déjà en {c.Code}, rien à faire.");
            return new Resultat(Issue.DejaAuFormat);
        }
        if (!SaitFaire(f, c))
        {
            journal(Pourquoi(f));
            return new Resultat(Issue.Echec);
        }
        if (r.DossierSortie is not null) Directory.CreateDirectory(r.DossierSortie);
        if (Formats.DonneUnDossier(f, c)) return await VersDossier(source, f, c, jeton, r.DossierSortie);

        var cible = Formats.Cible(source, c, r.DossierSortie);
        var provisoire = Path.Combine(Path.GetDirectoryName(cible)!, Path.GetFileNameWithoutExtension(cible) + ".partiel" + c.Extension);
        try
        {
            var reussi = f switch
            {
                Famille.Image => await Image(source, provisoire, c, jeton, r),
                Famille.Video => await Video(source, provisoire, c, avancer, jeton, r),
                Famille.Son => await LancerFfmpeg(Formats.Son(source, provisoire, c, r), avancer, jeton, r),
                Famille.SousTitres => await Lancer(Ffmpeg!, Formats.SousTitres(source, provisoire), null, jeton) == 0,
                Famille.Pdf => c.Code == "WORD"
                    ? await PdfEnWord(source, provisoire, jeton)
                    : await Lancer(Ghostscript!, Formats.PdfEnTexte(source, provisoire), null, jeton) == 0,
                Famille.Texte => await Bureautique.Executer(() => Bureautique.Texte(source, provisoire, c), journal, jeton),
                Famille.Tableur => await Bureautique.Executer(() => Bureautique.Tableur(source, provisoire, c), journal, jeton),
                Famille.Diapo => await Bureautique.Executer(() => Bureautique.Diapo(source, provisoire, c), journal, jeton),
                _ => await Archive(source, provisoire, c, jeton),
            };
            if (!reussi || !File.Exists(provisoire) || new FileInfo(provisoire).Length == 0)
            {
                Supprimer(provisoire);
                return new Resultat(Issue.Echec);
            }
            File.Move(provisoire, cible);
            return new Resultat(Issue.Converti, cible);
        }
        catch (OperationCanceledException)
        {
            Supprimer(provisoire);
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            journal($"Erreur : {e.Message}");
            Supprimer(provisoire);
            return new Resultat(Issue.Echec);
        }
    }

    /// <summary>
    /// Toutes les images dans un seul PDF, une par page, dans l'ordre donné. Chaque image est d'abord passée en JPEG
    /// (la transparence sur du blanc), puis posée sur une page à ses proportions.
    /// </summary>
    public async Task<Resultat> ImagesEnPdf(IReadOnlyList<string> sources, string cible, Action<double> avancer, CancellationToken jeton,
                                             Reglages? r = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(cible)!);
        journal($"=== {sources.Count} image(s)  →  {Path.GetFileName(cible)}");
        if (Ffmpeg is null)
        {
            journal(Pourquoi(Famille.Image));
            return new Resultat(Issue.Echec);
        }
        var atelier = Directory.CreateTempSubdirectory("convert-everything-");
        var provisoire = Path.Combine(Path.GetDirectoryName(cible)!, Path.GetFileNameWithoutExtension(cible) + ".partiel.pdf");
        try
        {
            var jpeg = Formats.Trouver(Famille.Image, "JPEG");
            var pages = new List<byte[]>();
            for (var i = 0; i < sources.Count; i++)
            {
                var page = Path.Combine(atelier.FullName, $"{i:0000}.jpg");
                if (await Image(sources[i], page, jpeg, jeton, r) && File.Exists(page)) pages.Add(await File.ReadAllBytesAsync(page, jeton));
                else journal($"Image illisible, laissée de côté : {Path.GetFileName(sources[i])}");
                avancer((i + 1) / (double)sources.Count);
            }
            if (pages.Count == 0) return new Resultat(Issue.Echec);
            PdfImages.Ecrire(pages, provisoire);
            File.Move(provisoire, cible);
            return new Resultat(Issue.Converti, cible);
        }
        catch (OperationCanceledException)
        {
            Supprimer(provisoire);
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception)
        {
            journal($"Erreur : {e.Message}");
            Supprimer(provisoire);
            return new Resultat(Issue.Echec);
        }
        finally
        {
            try { atelier.Delete(true); } catch (IOException) { }
        }
    }

    // ------------------------------------------------------ outils PDF (2.0)

    /// <summary>Plusieurs PDF en un seul, dans l'ordre donné : « premier (fusion).pdf ».</summary>
    public Task<Resultat> FusionnerPdf(IReadOnlyList<string> sources, string? dossierSortie, CancellationToken jeton)
    {
        journal($"=== {sources.Count} PDF  →  un seul");
        var cible = Formats.CiblePdf(sources[0], "fusion", dossierSortie);
        return PdfVersPdf(cible, p => Formats.Fusion(sources, p), jeton);
    }

    /// <summary>Seulement ces pages : « rapport (pages 1-3,5).pdf ».</summary>
    public Task<Resultat> ExtrairePages(string source, string liste, string? dossierSortie, CancellationToken jeton)
    {
        journal($"=== {Path.GetFileName(source)}  →  pages {liste}");
        var cible = Formats.CiblePdf(source, "pages " + liste, dossierSortie);
        return PdfVersPdf(cible, p => Formats.Pages(source, p, liste), jeton);
    }

    /// <summary>Protégé par un mot de passe : « rapport (protégé).pdf ».</summary>
    public Task<Resultat> ProtegerPdf(string source, string motDePasse, string? dossierSortie, CancellationToken jeton)
    {
        journal($"=== {Path.GetFileName(source)}  →  protégé par un mot de passe");
        var cible = Formats.CiblePdf(source, "protégé", dossierSortie);
        return PdfVersPdf(cible, p => Formats.Proteger(source, p, motDePasse), jeton);
    }

    /// <summary>Un PDF par page, dans un dossier « rapport (pages) ».</summary>
    public async Task<Resultat> SeparerPdf(string source, string? dossierSortie, CancellationToken jeton)
    {
        journal($"=== {Path.GetFileName(source)}  →  un PDF par page");
        if (Ghostscript is null)
        {
            journal(Pourquoi(Famille.Pdf));
            return new Resultat(Issue.Echec);
        }
        if (dossierSortie is not null) Directory.CreateDirectory(dossierSortie);
        var dossier = Formats.DossierCible(source, Famille.Pdf, dossierSortie);
        var provisoire = dossier + ".partiel";
        try
        {
            Directory.CreateDirectory(provisoire);
            if (await Lancer(Ghostscript, Formats.Separer(source, provisoire), null, jeton) != 0 || !Directory.EnumerateFiles(provisoire).Any())
            {
                SupprimerDossier(provisoire);
                return new Resultat(Issue.Echec);
            }
            Directory.Move(provisoire, dossier);
            return new Resultat(Issue.Converti, dossier);
        }
        catch (OperationCanceledException)
        {
            SupprimerDossier(provisoire);
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            journal($"Erreur : {e.Message}");
            SupprimerDossier(provisoire);
            return new Resultat(Issue.Echec);
        }
    }

    /// <summary>Un nouveau PDF écrit par Ghostscript, sous un nom provisoire puis renommé.</summary>
    private async Task<Resultat> PdfVersPdf(string cible, Func<string, List<string>> arguments, CancellationToken jeton)
    {
        if (Ghostscript is null)
        {
            journal(Pourquoi(Famille.Pdf));
            return new Resultat(Issue.Echec);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(cible)!);
        var provisoire = Path.Combine(Path.GetDirectoryName(cible)!, Path.GetFileNameWithoutExtension(cible) + ".partiel.pdf");
        try
        {
            if (await Lancer(Ghostscript, arguments(provisoire), null, jeton) != 0 || !File.Exists(provisoire) || new FileInfo(provisoire).Length == 0)
            {
                Supprimer(provisoire);
                return new Resultat(Issue.Echec);
            }
            File.Move(provisoire, cible);
            return new Resultat(Issue.Converti, cible);
        }
        catch (OperationCanceledException)
        {
            Supprimer(provisoire);
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            journal($"Erreur : {e.Message}");
            Supprimer(provisoire);
            return new Resultat(Issue.Echec);
        }
    }

    /// <summary>L'original part à la corbeille de Windows (on peut l'y reprendre).</summary>
    public static void Corbeille(string chemin) =>
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(chemin,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);

    // ------------------------------------------------------- par famille

    /// <summary>
    /// ffmpeg d'abord. S'il ne sait pas lire l'image (RAW d'appareil photo, certains HEIC ou TIFF), Windows la décode
    /// en PNG et ffmpeg repart de là. Les RAW vont directement chez Windows : ffmpeg n'en lirait que la vignette.
    /// </summary>
    private async Task<bool> Image(string source, string sortie, Format c, CancellationToken jeton, Reglages? r = null)
    {
        if (!Formats.EstRaw(source))
        {
            if (await Lancer(Ffmpeg!, Formats.Image(source, sortie, c, r), null, jeton) == 0 && File.Exists(sortie)) return true;
            Supprimer(sortie);
            journal("ffmpeg ne lit pas cette image, Windows la décode d'abord.");
        }
        var png = Path.Combine(Path.GetTempPath(), $"convert-everything-{Guid.NewGuid():N}.png");
        try
        {
            if (!await DecoderParWindows(source, png, jeton)) return false;
            return await Lancer(Ffmpeg!, Formats.Image(png, sortie, c, r), null, jeton) == 0;
        }
        finally
        {
            Supprimer(png);
        }
    }

    /// <summary>Une image décodée par Windows (WIC), redressée d'après l'EXIF, écrite en PNG.</summary>
    private Task<bool> DecoderParWindows(string source, string png, CancellationToken jeton)
    {
        var fini = new TaskCompletionSource<bool>();
        // Les objets image de Windows veulent un fil « STA », comme une fenêtre.
        var fil = new Thread(() =>
        {
            try
            {
                using var flux = File.OpenRead(source);
                var image = BitmapDecoder.Create(flux, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                BitmapSource resultat = image;
                var orientation = image.Metadata is BitmapMetadata m && m.GetQuery("System.Photo.Orientation") is ushort o ? o : 1;
                var angle = orientation switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
                if (angle != 0) resultat = new TransformedBitmap(resultat, new RotateTransform(angle));
                resultat = new FormatConvertedBitmap(resultat, PixelFormats.Bgra32, null, 0);
                var encodeur = new PngBitmapEncoder();
                encodeur.Frames.Add(BitmapFrame.Create(resultat));
                using (var sortie = File.Create(png)) encodeur.Save(sortie);
                fini.SetResult(true);
            }
            catch (Exception e) when (e is NotSupportedException or FileFormatException or IOException or ArgumentException
                                           or InvalidOperationException or COMException or UnauthorizedAccessException or OverflowException)
            {
                journal(Formats.EstRaw(source)
                    ? $"Windows ne sait pas lire ce RAW ({Path.GetExtension(source).ToLowerInvariant()}). Installer l'extension gratuite « Raw Image Extension » du Microsoft Store, puis relancer."
                    : $"Windows ne sait pas lire cette image non plus : {e.Message}");
                fini.SetResult(false);
            }
        });
        fil.SetApartmentState(ApartmentState.STA);
        fil.IsBackground = true;
        fil.Start();
        return fini.Task.WaitAsync(jeton);
    }

    /// <summary>MKV et MOV : d'abord une simple recopie (instantanée, sans perte). Si les codecs ne s'y prêtent pas, on réencode.</summary>
    private async Task<bool> Video(string source, string sortie, Format c, Action<double> avancer, CancellationToken jeton, Reglages r)
    {
        if (Formats.PeutRecopier(c, r))
        {
            if (await LancerFfmpeg(Formats.VideoRecopiee(source, sortie, r), avancer, jeton, r)) return true;
            Supprimer(sortie);
            journal("Recopie impossible avec ces codecs, la vidéo est réencodée.");
        }
        return await LancerFfmpeg(Formats.Video(source, sortie, c, r), avancer, jeton, r);
    }

    /// <summary>
    /// Toujours par Ghostscript, jamais par Word (décision du 02/12/2026) : Word piloté par un programme ouvre une boîte
    /// « Word va maintenant convertir votre PDF… » que rien ne retient (ni DisplayAlerts, ni le réglage
    /// DisableConvertPdfWarning), puis échoue (« La commande a échoué »), même visible et même après OK.
    /// </summary>
    private async Task<bool> PdfEnWord(string source, string sortie, CancellationToken jeton) =>
        await Lancer(Ghostscript!, Formats.PdfEnWord(source, sortie), null, jeton) == 0;

    /// <summary>Une archive refaite dans un autre format : déballée dans un dossier provisoire, puis remballée.</summary>
    private async Task<bool> Archive(string source, string sortie, Format c, CancellationToken jeton)
    {
        var atelier = Directory.CreateTempSubdirectory("convert-everything-");
        try
        {
            var contenu = await Extraire(source, atelier.FullName, jeton);
            if (contenu is null) return false;
            var tout = Path.Combine(contenu, "*");
            List<string> args = c.Code switch
            {
                "ZIP" => ["a", "-tzip", "-mx=7", "-mcu=on"],
                "7Z" => ["a", "-t7z", "-mx=7", "-m0=lzma2", "-mmt=on"],
                _ => ["a", "-ttar"],
            };
            args.AddRange(["-bso0", "-bsp0", sortie, tout]);
            return await Lancer(SeptZip!, args, null, jeton) == 0;
        }
        finally
        {
            try { atelier.Delete(true); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Déballe une archive dans <paramref name="atelier"/> et rend le dossier qui contient ses fichiers.
    /// Un .tar.gz se déballe en deux fois : d'abord le .gz, puis le .tar qu'il contenait.
    /// </summary>
    private async Task<string?> Extraire(string source, string atelier, CancellationToken jeton)
    {
        var brut = Path.Combine(atelier, "brut");
        // « -p » donné d'avance : une archive protégée par mot de passe échoue au lieu d'attendre qu'on le tape.
        if (await Lancer(SeptZip!, ["x", source, "-o" + brut, "-y", "-bso0", "-bsp0", "-paucun"], null, jeton) != 0)
        {
            journal("Archive illisible, abîmée ou protégée par un mot de passe.");
            return null;
        }
        var seul = Directory.GetFileSystemEntries(brut);
        if (seul.Length == 1 && seul[0].EndsWith(".tar", StringComparison.OrdinalIgnoreCase) && File.Exists(seul[0]))
        {
            var dedans = Path.Combine(atelier, "tar");
            if (await Lancer(SeptZip!, ["x", seul[0], "-o" + dedans, "-y", "-bso0", "-bsp0"], null, jeton) != 0) return null;
            return dedans;
        }
        return brut;
    }

    /// <summary>
    /// Les conversions qui donnent plusieurs fichiers (pages d'un PDF, diapositives, contenu d'une archive) :
    /// tout est fait dans « nom.partiel », à côté, puis renommé d'un coup.
    /// </summary>
    private async Task<Resultat> VersDossier(string source, Famille f, Format c, CancellationToken jeton, string? dossierSortie = null)
    {
        var dossier = Formats.DossierCible(source, f, dossierSortie);
        var provisoire = dossier + ".partiel";
        try
        {
            Directory.CreateDirectory(provisoire);
            string? fait;
            if (f == Famille.Archive)
            {
                var contenu = await Extraire(source, provisoire, jeton);
                if (contenu is null) fait = null;
                else
                {
                    // Une archive qui ne contient qu'un dossier : on prend ce dossier, pour éviter « photos\photos\… ».
                    var entrees = Directory.GetFileSystemEntries(contenu);
                    fait = entrees.Length == 1 && Directory.Exists(entrees[0]) ? entrees[0] : contenu;
                }
            }
            else
            {
                var reussi = f == Famille.Pdf
                    ? await Lancer(Ghostscript!, Formats.PdfEnImages(source, provisoire, c), null, jeton) == 0
                    : await Bureautique.Executer(() => Bureautique.DiaposEnImages(source, provisoire, c), journal, jeton);
                fait = reussi ? provisoire : null;
            }

            if (fait is null || !Directory.EnumerateFileSystemEntries(fait).Any())
            {
                SupprimerDossier(provisoire);
                return new Resultat(Issue.Echec);
            }
            Directory.Move(fait, dossier);
            SupprimerDossier(provisoire);
            return new Resultat(Issue.Converti, dossier);
        }
        catch (OperationCanceledException)
        {
            SupprimerDossier(provisoire);
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            journal($"Erreur : {e.Message}");
            SupprimerDossier(provisoire);
            return new Resultat(Issue.Echec);
        }
    }

    // --------------------------------------------------------- les processus

    private async Task<bool> LancerFfmpeg(List<string> args, Action<double> avancer, CancellationToken jeton, Reglages? r = null)
    {
        var duree = TimeSpan.Zero;
        // Un extrait : la barre avance sur sa durée à lui, pas sur celle du fichier entier.
        TimeSpan Utile(TimeSpan totale)
        {
            var fin = r?.Fin is { } f && f < totale ? f : totale;
            var utile = fin - (r?.Debut ?? TimeSpan.Zero);
            return utile > TimeSpan.Zero ? utile : totale;
        }
        void Lire(string ligne, bool erreur)
        {
            if (erreur)
            {
                if (duree == TimeSpan.Zero)
                {
                    var t = MotifDeDuree.Match(ligne);
                    if (t.Success && TimeSpan.TryParse(t.Groups[1].Value, CultureInfo.InvariantCulture, out var lue)) duree = Utile(lue);
                }
                journal(ligne);
                return;
            }
            // ffmpeg écrit « out_time_us=12345678 », le temps déjà encodé, en microsecondes.
            if (duree > TimeSpan.Zero && ligne.StartsWith("out_time_us=", StringComparison.Ordinal)
                && long.TryParse(ligne.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var micro))
                avancer(Math.Clamp(micro / 1000.0 / duree.TotalMilliseconds, 0, 1));
        }
        return await Lancer(Ffmpeg!, args, Lire, jeton) == 0;
    }

    /// <summary>Lance un outil, sans fenêtre, et rend son code de sortie. Arrêté (avec ses enfants) si on annule.</summary>
    private async Task<int> Lancer(string exe, List<string> args, Action<string, bool>? lire, CancellationToken jeton)
    {
        var demarrage = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) demarrage.ArgumentList.Add(a);
        using var p = new Process { StartInfo = demarrage };
        lire ??= (ligne, _) => journal(ligne);
        p.OutputDataReceived += (_, d) => { if (d.Data is not null) lire(d.Data, false); };
        p.ErrorDataReceived += (_, d) => { if (d.Data is not null) lire(d.Data, true); };
        p.Start();
        // Aucun outil ne doit attendre qu'on lui tape quelque chose : son entrée est fermée d'emblée.
        p.StandardInput.Close();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            await p.WaitForExitAsync(jeton);
        }
        catch (OperationCanceledException)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await p.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        if (p.ExitCode != 0) journal($"{Path.GetFileNameWithoutExtension(exe)} s'est arrêté avec le code {p.ExitCode}.");
        return p.ExitCode;
    }

    private static void Supprimer(string fichier)
    {
        try { File.Delete(fichier); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void SupprimerDossier(string dossier)
    {
        try { if (Directory.Exists(dossier)) Directory.Delete(dossier, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
