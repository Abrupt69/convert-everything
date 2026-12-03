using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using ConvertEverything;
using Xunit;

/// <summary>
/// La 2.0 : les réglages de chaque rubrique (taille et qualité des photos, définition, son et extrait des vidéos,
/// qualité et volume des sons, dossier de sortie) et les outils PDF. De bout en bout, avec les vrais ffmpeg et Ghostscript.
/// </summary>
public sealed class RubriquesTests : IDisposable
{
    private static readonly string Ffmpeg = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Download Everything", "ffmpeg.exe");
    private static readonly string Gs = Directory.GetFiles(@"C:\Program Files\gs", "gswin64c.exe", SearchOption.AllDirectories).First();
    private const string SeptZip = @"C:\Program Files\7-Zip\7z.exe";

    private readonly DirectoryInfo _dossier = Directory.CreateTempSubdirectory("cv-rubriques-");
    private readonly StringBuilder _journal = new();
    private readonly Travaux _travaux;

    public RubriquesTests() => _travaux = new Travaux(Ffmpeg, Gs, SeptZip, l => { lock (_journal) _journal.AppendLine(l); });

    public void Dispose()
    {
        try { _dossier.Delete(true); } catch (IOException) { }
    }

    private string Chemin(string nom) => Path.Combine(_dossier.FullName, nom);

    private static string Lancer(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var sortie = p.StandardOutput.ReadToEndAsync();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return err + sortie.Result;
    }

    private static string Ff(params string[] args) => Lancer(Ffmpeg, ["-hide_banner", .. args]);

    private static string Infos(string fichier) => Ff("-i", fichier);

    private static double Duree(string fichier)
    {
        var m = Regex.Match(Infos(fichier), @"Duration: (\d+:\d{2}:\d{2}\.\d+)");
        return TimeSpan.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture).TotalSeconds;
    }

    private async Task<string> Convertir(string source, string code, Reglages r)
    {
        var f = Formats.Reconnaitre(source);
        var res = await _travaux.Convertir(source, f, Formats.Trouver(f, code), _ => { }, CancellationToken.None, r);
        Assert.True(res.Issue == Issue.Converti, _journal.ToString());
        Assert.False(Directory.EnumerateFileSystemEntries(_dossier.FullName, "*.partiel*", SearchOption.AllDirectories).Any());
        return res.Sortie!;
    }

    // ------------------------------------------------------------------ photos

    [Fact]
    public async Task Photo_reduite_sans_jamais_agrandir()
    {
        var grande = Chemin("grande.jpg");
        Ff("-y", "-f", "lavfi", "-i", "testsrc2=size=1600x1200", "-frames:v", "1", grande);
        // Même format, mais réduite : il y a bien quelque chose à faire, et l'original reste.
        var reduite = await Convertir(grande, "JPEG", new Reglages { TailleMax = 640 });
        Assert.Contains("640x480", Infos(reduite));
        Assert.True(File.Exists(grande));

        var petite = Chemin("petite.png");
        Ff("-y", "-f", "lavfi", "-i", "testsrc2=size=300x200", "-frames:v", "1", petite);
        Assert.Contains("300x200", Infos(await Convertir(petite, "WEBP", new Reglages { TailleMax = 640 })));
    }

    [Fact]
    public async Task Photo_reduite_en_JPEG_sur_fond_blanc_et_en_GIF()
    {
        var src = Chemin("logo.png");
        Ff("-y", "-f", "lavfi", "-i", "testsrc2=size=1000x500,format=rgba", "-frames:v", "1", src);
        Assert.Contains("400x200", Infos(await Convertir(src, "JPEG", new Reglages { TailleMax = 400 })));
        Assert.Contains("400x200", Infos(await Convertir(src, "GIF", new Reglages { TailleMax = 400 })));
    }

    [Fact]
    public async Task Qualite_legere_donne_un_fichier_plus_petit()
    {
        var src = Chemin("photo.png");
        Ff("-y", "-f", "lavfi", "-i", "testsrc2=size=1280x960", "-frames:v", "1", src);
        var max = await Convertir(src, "JPEG", new Reglages { Qualite = Qualite.Maximale });
        var legere = await Convertir(src, "JPEG", new Reglages { Qualite = Qualite.Legere });
        Assert.True(new FileInfo(legere).Length < new FileInfo(max).Length * 0.8,
            $"Légère {new FileInfo(legere).Length} o, maximale {new FileInfo(max).Length} o");
    }

    [Fact]
    public async Task Dans_un_autre_dossier()
    {
        var src = Chemin("photo.png");
        Ff("-y", "-f", "lavfi", "-i", "testsrc2=size=320x240", "-frames:v", "1", src);
        var sortie = Chemin(@"Convertis\Photos");
        var r = await Convertir(src, "JPEG", new Reglages { DossierSortie = sortie });
        Assert.Equal(Path.Combine(sortie, "photo.jpg"), r);
    }

    [Fact]
    public async Task Photos_reduites_dans_un_PDF_vers_un_autre_dossier()
    {
        var a = Chemin("a.jpg");
        Ff("-y", "-f", "lavfi", "-i", "testsrc2=size=1600x1200", "-frames:v", "1", a);
        var sortie = Chemin("Sorties");
        var r = new Reglages { TailleMax = 640, DossierSortie = sortie };
        var res = await _travaux.ImagesEnPdf([a], Formats.CibleDuPdf([a], sortie), _ => { }, CancellationToken.None, r);
        Assert.True(res.Issue == Issue.Converti, _journal.ToString());
        Assert.Equal(sortie, Path.GetDirectoryName(res.Sortie));
    }

    // ------------------------------------------------------------------ vidéos

    private string Film(string nom, string taille)
    {
        var src = Chemin(nom);
        Ff("-y", "-f", "lavfi", "-i", $"testsrc2=size={taille}:rate=25:duration=3", "-f", "lavfi", "-i", "sine=duration=3",
           "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-shortest", src);
        return src;
    }

    [Fact]
    public async Task Video_en_480p_sans_son_et_seulement_un_extrait()
    {
        var src = Film("film.mp4", "1280x720");
        var r = new Reglages { Definition = 480, SansSon = true, Debut = TimeSpan.FromSeconds(0.5), Fin = TimeSpan.FromSeconds(1.5) };
        var sortie = await Convertir(src, "MP4", r);
        var infos = Infos(sortie);
        Assert.Contains("854x480", infos);
        Assert.DoesNotContain("Audio:", infos);
        Assert.InRange(Duree(sortie), 0.9, 1.2);
    }

    [Fact]
    public async Task Video_en_hauteur_garde_son_petit_cote()
    {
        var src = Film("telephone.mp4", "720x1280");
        Assert.Contains("480x854", Infos(await Convertir(src, "MP4", new Reglages { Definition = 480 })));
    }

    [Fact]
    public async Task Video_jamais_agrandie()
    {
        var src = Film("petit.mp4", "320x240");
        Assert.Contains("320x240", Infos(await Convertir(src, "WEBM", new Reglages { Definition = 1080 })));
    }

    [Fact]
    public async Task Recopie_MKV_sans_le_son()
    {
        var sortie = await Convertir(Film("film.mp4", "320x240"), "MKV", new Reglages { SansSon = true });
        var infos = Infos(sortie);
        Assert.Contains("h264", infos);
        Assert.DoesNotContain("Audio:", infos);
    }

    [Fact]
    public async Task Le_son_d_un_extrait_de_video()
    {
        var src = Film("concert.mp4", "320x240");
        var sortie = await Convertir(src, "MP3", new Reglages { Debut = TimeSpan.FromSeconds(1) });
        Assert.InRange(Duree(sortie), 1.8, 2.2);
    }

    // -------------------------------------------------------------------- sons

    [Fact]
    public async Task Son_extrait_au_volume_egalise()
    {
        var src = Chemin("calme.wav");
        Ff("-y", "-f", "lavfi", "-i", "sine=frequency=440:duration=6", "-af", "volume=-30dB", src);
        var r = new Reglages { Debut = TimeSpan.FromSeconds(1), Fin = TimeSpan.FromSeconds(4), Normaliser = true };
        var sortie = await Convertir(src, "MP3", r);
        Assert.InRange(Duree(sortie), 2.9, 3.2);
        Assert.Contains("44100 Hz", Infos(sortie));
        // Bien plus fort que l'original, qui était à −30 dB sous une sinusoïde déjà à −21 dB de moyenne.
        var volume = Lancer(Ffmpeg, "-hide_banner", "-i", sortie, "-af", "volumedetect", "-f", "null", "-");
        var moyen = double.Parse(Regex.Match(volume, @"mean_volume: (-?[\d.]+) dB").Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.True(moyen > -25, $"Volume moyen {moyen} dB");
    }

    [Fact]
    public async Task Son_en_qualite_maximale()
    {
        var src = Chemin("voix.wav");
        Ff("-y", "-f", "lavfi", "-i", "sine=frequency=440:duration=2", src);
        Assert.Contains("320 kb/s", Infos(await Convertir(src, "MP3", new Reglages { Qualite = Qualite.Maximale })));
    }

    // ------------------------------------------------------------- outils PDF

    /// <summary>Un PDF de deux pages avec du texte, écrit par Ghostscript.</summary>
    private string Pdf(string nom)
    {
        var pdf = Chemin(nom);
        Lancer(Gs, "-q", "-dNOPAUSE", "-dBATCH", "-sDEVICE=pdfwrite", "-o", pdf, "-c",
            "/Helvetica findfont 24 scalefont setfont 72 700 moveto (Bonjour page une) show showpage " +
            "72 700 moveto (Bonjour page deux) show showpage");
        Assert.True(File.Exists(pdf));
        return pdf;
    }

    /// <summary>Le nombre de pages d'un PDF, en le faisant dessiner par Ghostscript en tout petit.</summary>
    private int NombreDePages(string pdf)
    {
        var dossier = Directory.CreateDirectory(Chemin("relu-" + Guid.NewGuid().ToString("N"))).FullName;
        Lancer(Gs, "-q", "-dNOPAUSE", "-dBATCH", "-sDEVICE=png16m", "-r10", "-o", Path.Combine(dossier, "p%d.png"), pdf);
        return Directory.GetFiles(dossier).Length;
    }

    private string TexteDe(string pdf, string? motDePasse = null)
    {
        var txt = Chemin(Guid.NewGuid().ToString("N") + ".txt");
        string[] mdp = motDePasse is null ? [] : ["-sPDFPassword=" + motDePasse];
        Lancer(Gs, ["-q", "-dNOPAUSE", "-dBATCH", "-sDEVICE=txtwrite", .. mdp, "-o", txt, pdf]);
        return File.Exists(txt) ? File.ReadAllText(txt) : "";
    }

    [Fact]
    public async Task Deux_PDF_fusionnes_dans_l_ordre()
    {
        var a = Pdf("janvier.pdf");
        var b = Pdf("février.pdf");
        var r = await _travaux.FusionnerPdf([a, b], null, CancellationToken.None);
        Assert.True(r.Issue == Issue.Converti, _journal.ToString());
        Assert.Equal("janvier (fusion).pdf", Path.GetFileName(r.Sortie));
        Assert.Equal(4, NombreDePages(r.Sortie!));
    }

    [Fact]
    public async Task Extraire_une_page()
    {
        var r = await _travaux.ExtrairePages(Pdf("rapport.pdf"), "2", null, CancellationToken.None);
        Assert.True(r.Issue == Issue.Converti, _journal.ToString());
        Assert.Equal("rapport (pages 2).pdf", Path.GetFileName(r.Sortie));
        Assert.Equal(1, NombreDePages(r.Sortie!));
        var texte = TexteDe(r.Sortie!);
        Assert.Contains("page deux", texte);
        Assert.DoesNotContain("page une", texte);
    }

    [Fact]
    public async Task Extraire_jusqu_a_la_fin()
    {
        var r = await _travaux.ExtrairePages(Pdf("rapport.pdf"), "1-", null, CancellationToken.None);
        Assert.True(r.Issue == Issue.Converti, _journal.ToString());
        Assert.Equal(2, NombreDePages(r.Sortie!));
    }

    [Fact]
    public async Task Un_PDF_par_page()
    {
        var r = await _travaux.SeparerPdf(Pdf("rapport.pdf"), null, CancellationToken.None);
        Assert.True(r.Issue == Issue.Converti, _journal.ToString());
        Assert.Equal(["page-001.pdf", "page-002.pdf"], Directory.GetFiles(r.Sortie!).Select(f => Path.GetFileName(f)!).Order().ToArray());
        Assert.Contains("page deux", TexteDe(Path.Combine(r.Sortie!, "page-002.pdf")));
    }

    [Fact]
    public async Task PDF_protege_par_un_mot_de_passe()
    {
        var r = await _travaux.ProtegerPdf(Pdf("secret.pdf"), "Lyon2026!", null, CancellationToken.None);
        Assert.True(r.Issue == Issue.Converti, _journal.ToString());
        Assert.Equal("secret (protégé).pdf", Path.GetFileName(r.Sortie));
        Assert.DoesNotContain("Bonjour", TexteDe(r.Sortie!));                  // sans le mot de passe : rien
        Assert.Contains("Bonjour page une", TexteDe(r.Sortie!, "Lyon2026!"));   // avec : tout
    }

    // -------------------------------------------------------- saisies à la main

    [Theory]
    [InlineData("90", 90)]
    [InlineData("1:30", 90)]
    [InlineData("01:02:03", 3723)]
    [InlineData("0:05,5", 5.5)]
    public void Temps_tapes_a_la_main(string texte, double secondes)
    {
        Assert.True(Formats.LireTemps(texte, out var t));
        Assert.Equal(secondes, t!.Value.TotalSeconds, 3);
    }

    [Fact]
    public void Temps_vide_ou_faux()
    {
        Assert.True(Formats.LireTemps("  ", out var vide));
        Assert.Null(vide);
        Assert.False(Formats.LireTemps("1 min", out _));
        Assert.False(Formats.LireTemps("1:2:3:4", out _));
    }

    [Theory]
    [InlineData("1-3, 5, 8-", "1-3,5,8-")]
    [InlineData("2", "2")]
    [InlineData("1;4", "1,4")]
    [InlineData("3-1", null)]
    [InlineData("0", null)]
    [InlineData("deux", null)]
    [InlineData("", null)]
    public void Listes_de_pages(string texte, string? attendu) => Assert.Equal(attendu, Formats.ListeDePages(texte));

    [Fact]
    public void Chaque_famille_a_sa_rubrique()
    {
        Assert.Equal(Rubrique.Videos, Formats.RubriqueDe(Famille.SousTitres));
        Assert.Equal(Rubrique.Documents, Formats.RubriqueDe(Famille.Tableur));
        Assert.Null(Formats.RubriqueDe(Famille.Inconnue));
    }

    [Fact]
    public void Un_reglage_qui_change_le_fichier_meme_au_bon_format()
    {
        Assert.False(Reglages.ParDefaut.Transforme(Famille.Image));
        Assert.True(new Reglages { TailleMax = 1920 }.Transforme(Famille.Image));
        Assert.True(new Reglages { SansSon = true }.Transforme(Famille.Video));
        Assert.False(new Reglages { SansSon = true }.Transforme(Famille.Son));
    }
}
