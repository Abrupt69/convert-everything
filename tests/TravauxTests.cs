using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ConvertEverything;
using Xunit;

/// <summary>
/// De bout en bout, avec les vrais outils du poste : ffmpeg (celui de Download Everything), Ghostscript, 7-Zip, et Office.
/// Chaque test fabrique son fichier source, le convertit, et vérifie le résultat en le relisant.
/// </summary>
public sealed class TravauxTests : IDisposable
{
    private static readonly string Ffmpeg = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Download Everything", "ffmpeg.exe");
    private static readonly string Gs = Directory.GetFiles(@"C:\Program Files\gs", "gswin64c.exe", SearchOption.AllDirectories).First();
    private const string SeptZip = @"C:\Program Files\7-Zip\7z.exe";

    private readonly DirectoryInfo _dossier = Directory.CreateTempSubdirectory("cv-tests-");
    private readonly StringBuilder _journal = new();
    private readonly Travaux _travaux;

    public TravauxTests() => _travaux = new Travaux(Ffmpeg, Gs, SeptZip, l => { lock (_journal) _journal.AppendLine(l); });

    public void Dispose()
    {
        try { _dossier.Delete(true); } catch (IOException) { }
    }

    private string Chemin(string nom) => Path.Combine(_dossier.FullName, nom);

    private async Task<string> Convertir(string source, string code)
    {
        var f = Formats.Reconnaitre(source);
        var r = await _travaux.Convertir(source, f, Formats.Trouver(f, code), _ => { }, CancellationToken.None);
        Assert.True(r.Issue == Issue.Converti, _journal.ToString());
        Assert.False(Directory.EnumerateFileSystemEntries(_dossier.FullName, "*.partiel*").Any(), "Un fichier provisoire est resté.");
        return r.Sortie!;
    }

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

    private static Color Pixel(string image, int x, int y)
    {
        using var flux = File.OpenRead(image);
        var cadre = BitmapDecoder.Create(flux, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var bgra = new FormatConvertedBitmap(cadre, PixelFormats.Bgra32, null, 0);
        var p = new byte[4];
        bgra.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), p, 4, 0);
        return Color.FromArgb(p[3], p[2], p[1], p[0]);
    }

    // ------------------------------------------------------------------ images

    [Theory]
    [InlineData("PNG", "png")]
    [InlineData("WEBP", "webp")]
    [InlineData("AVIF", "av1")]
    [InlineData("TIFF", "tiff")]
    [InlineData("BMP", "bmp")]
    [InlineData("ICO", "png")]
    [InlineData("GIF", "gif")]
    public async Task Photo_dans_chaque_format(string code, string codec)
    {
        var src = Chemin("photo.jpg");
        Ff("-y", "-f", "lavfi", "-i", "testsrc2=size=640x480", "-frames:v", "1", src);
        var sortie = await Convertir(src, code);
        Assert.Equal(Formats.Trouver(Famille.Image, code).Extension, Path.GetExtension(sortie));
        Assert.Contains($"Video: {codec}", Infos(sortie));
    }

    [Fact]
    public async Task Transparence_sur_fond_blanc_en_JPEG()
    {
        var src = Chemin("logo.png");
        Ff("-y", "-f", "lavfi", "-i", "color=c=red@0.0:s=64x64,format=rgba", "-frames:v", "1", src);
        var sortie = await Convertir(src, "JPEG");
        var coin = Pixel(sortie, 2, 2);
        Assert.True(coin.R > 245 && coin.G > 245 && coin.B > 245, $"Le fond devrait être blanc, il est {coin}.");
    }

    [Fact]
    public async Task Icone_carree_en_256()
    {
        var src = Chemin("banniere.png");
        Ff("-y", "-f", "lavfi", "-i", "testsrc2=size=800x200", "-frames:v", "1", src);
        var sortie = await Convertir(src, "ICO");
        Assert.Contains("256x256", Infos(sortie));
    }

    [Fact]
    public async Task SVG_dessine_en_grand()
    {
        var src = Chemin("dessin.svg");
        File.WriteAllText(src, """<svg xmlns="http://www.w3.org/2000/svg" width="100" height="50"><rect width="100" height="50" fill="#FFB000"/></svg>""");
        var sortie = await Convertir(src, "PNG");
        Assert.Contains("2048x1024", Infos(sortie));
    }

    [Fact]
    public async Task Plusieurs_images_dans_un_seul_PDF()
    {
        var a = Chemin("a.jpg");
        var b = Chemin("b.png");
        Ff("-y", "-f", "lavfi", "-i", "testsrc2=size=640x480", "-frames:v", "1", a);
        Ff("-y", "-f", "lavfi", "-i", "testsrc2=size=300x600", "-frames:v", "1", b);
        var cible = Formats.CibleDuPdf([a, b]);
        var r = await _travaux.ImagesEnPdf([a, b], cible, _ => { }, CancellationToken.None);
        Assert.True(r.Issue == Issue.Converti, _journal.ToString());

        // Ghostscript relit le PDF et en tire bien deux pages.
        var pages = Directory.CreateDirectory(Chemin("relu")).FullName;
        Lancer(Gs, "-q", "-dNOPAUSE", "-dBATCH", "-sDEVICE=png16m", "-r20", "-o", Path.Combine(pages, "p%d.png"), r.Sortie!);
        Assert.Equal(2, Directory.GetFiles(pages).Length);
    }

    // ------------------------------------------------------------------ vidéos

    private string Film()
    {
        var src = Chemin("film.mp4");
        Ff("-y", "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=25:duration=1", "-f", "lavfi", "-i", "sine=duration=1",
           "-c:v", "libx264", "-c:a", "aac", "-shortest", src);
        return src;
    }

    [Theory]
    [InlineData("MKV", "h264")]
    [InlineData("MOV", "h264")]
    [InlineData("WEBM", "vp9")]
    [InlineData("AVI", "mpeg4")]
    [InlineData("GIF", "gif")]
    [InlineData("WEBP", "webp")]
    [InlineData("MP3", "mp3")]
    [InlineData("WAV", "pcm_s16le")]
    public async Task Video_dans_chaque_format(string code, string codec)
    {
        var sortie = await Convertir(Film(), code);
        Assert.Contains(codec, Infos(sortie));
    }

    [Fact]
    public async Task MKV_reencode_en_MP4()
    {
        var mkv = await Convertir(Film(), "MKV");
        File.Delete(Chemin("film.mp4"));
        var mp4 = await Convertir(mkv, "MP4");
        Assert.Contains("h264", Infos(mp4));
        Assert.Contains("aac", Infos(mp4));
    }

    [Fact]
    public async Task Deja_au_format_rien_a_faire()
    {
        var src = Film();
        var r = await _travaux.Convertir(src, Famille.Video, Formats.Trouver(Famille.Video, "MP4"), _ => { }, CancellationToken.None);
        Assert.Equal(Issue.DejaAuFormat, r.Issue);
    }

    // -------------------------------------------------------------------- sons

    [Theory]
    [InlineData("MP3", "mp3")]
    [InlineData("FLAC", "flac")]
    [InlineData("M4A", "aac")]
    [InlineData("OGG", "vorbis")]
    [InlineData("OPUS", "opus")]
    [InlineData("AIFF", "pcm_s16be")]
    public async Task Son_dans_chaque_format(string code, string codec)
    {
        var src = Chemin("voix.wav");
        Ff("-y", "-f", "lavfi", "-i", "sine=frequency=440:duration=2", src);
        Assert.Contains(codec, Infos(await Convertir(src, code)));
    }

    // ------------------------------------------------------------- sous-titres

    [Theory]
    [InlineData("VTT", "WEBVTT")]
    [InlineData("ASS", "[Script Info]")]
    public async Task Sous_titres(string code, string debut)
    {
        var src = Chemin("film.srt");
        File.WriteAllText(src, "1\r\n00:00:01,000 --> 00:00:02,500\r\nBonjour à tous\r\n\r\n");
        var texte = File.ReadAllText(await Convertir(src, code));
        Assert.Contains(debut, texte);
        Assert.Contains("Bonjour à tous", texte);
    }

    // --------------------------------------------------------------------- PDF

    [Theory]
    [InlineData("JPEG")]
    [InlineData("PNG")]
    public async Task PDF_une_image_par_page(string code)
    {
        var dossier = await Convertir(Pdf("rapport.pdf"), code);
        Assert.EndsWith("rapport (pages)", dossier);
        var pages = Directory.GetFiles(dossier).Select(f => Path.GetFileName(f)!).Order().ToArray();
        var ext = Formats.Trouver(Famille.Pdf, code).Extension;
        Assert.Equal(["page-001" + ext, "page-002" + ext], pages);
    }

    [Fact]
    public async Task PDF_en_texte()
    {
        var texte = File.ReadAllText(await Convertir(Pdf("rapport.pdf"), "TEXTE"));
        Assert.Contains("Bonjour page une", texte);
        Assert.Contains("Bonjour page deux", texte);
    }

    [Fact]
    public async Task PDF_en_Word()
    {
        // Par Ghostscript, en quelques secondes. Si un jour quelqu'un repasse par Word, sa boîte de dialogue
        // bloquerait tout : le test échoue alors au bout d'une minute au lieu d'attendre un clic pour toujours.
        var docx = await Convertir(Pdf("rapport.pdf"), "WORD").WaitAsync(TimeSpan.FromMinutes(1));
        using var zip = ZipFile.OpenRead(docx);
        using var lecteur = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
        Assert.Contains("Bonjour", lecteur.ReadToEnd());
    }

    // ------------------------------------------------------------------ Office

    private string Rtf()
    {
        var src = Chemin("lettre.rtf");
        File.WriteAllText(src, @"{\rtf1\ansi\deff0 {\fonttbl {\f0 Calibri;}} \f0\fs24 Bonjour Dorian, \b ceci est un essai\b0 .\par}");
        return src;
    }

    [Theory]
    [InlineData("PDF")]
    [InlineData("DOCX")]
    [InlineData("ODT")]
    public async Task Texte_par_Word(string code)
    {
        if (!Bureautique.Word) return;   // sans Office sur le poste, rien à vérifier
        var sortie = await Convertir(Rtf(), code);
        Assert.True(new FileInfo(sortie).Length > 500);
        if (code == "PDF") Assert.StartsWith("%PDF", File.ReadAllText(sortie)[..4]);
    }

    [Fact]
    public async Task Texte_brut_en_UTF8()
    {
        if (!Bureautique.Word) return;   // sans Office sur le poste, rien à vérifier
        var texte = File.ReadAllText(await Convertir(Rtf(), "TXT"), Encoding.UTF8);
        Assert.Contains("Bonjour Dorian, ceci est un essai", texte);
    }

    private string Csv()
    {
        var src = Chemin("compta.csv");
        File.WriteAllText(src, "Poste;Montant\r\nLocation salle;350\r\nBoissons;120,5\r\n", new UTF8Encoding(true));
        return src;
    }

    [Theory]
    [InlineData("XLSX")]
    [InlineData("ODS")]
    [InlineData("PDF")]
    public async Task Tableur_par_Excel(string code)
    {
        if (!Bureautique.Excel) return;   // sans Office sur le poste, rien à vérifier
        Assert.True(new FileInfo(await Convertir(Csv(), code)).Length > 500);
    }

    [Fact]
    public async Task Tableur_aller_retour_en_CSV()
    {
        if (!Bureautique.Excel) return;   // sans Office sur le poste, rien à vérifier
        var xlsx = await Convertir(Csv(), "XLSX");
        File.Delete(Chemin("compta.csv"));
        var csv = File.ReadAllText(await Convertir(xlsx, "CSV"), Encoding.UTF8);
        Assert.Contains("Location salle;350", csv);
        Assert.Contains("Boissons;120,5", csv);
    }

    /// <summary>Une présentation de deux diapositives, fabriquée par PowerPoint.</summary>
    private string Pptx()
    {
        var src = Chemin("expo.pptx");
        var fil = new Thread(() =>
        {
            dynamic pp = Activator.CreateInstance(Type.GetTypeFromProgID("PowerPoint.Application")!)!;
            var pres = pp.Presentations.Add(0);
            for (var i = 1; i <= 2; i++) pres.Slides.Add(i, 1).Shapes.Item(1).TextFrame.TextRange.Text = $"Diapo {i}";
            pres.SaveAs(src, 24);
            pres.Close();
            if (pp.Presentations.Count == 0) pp.Quit();
            Marshal.FinalReleaseComObject(pp);
        });
        fil.SetApartmentState(ApartmentState.STA);
        fil.Start();
        fil.Join();
        return src;
    }

    [Theory]
    [InlineData("PDF")]
    [InlineData("ODP")]
    public async Task Diapo_par_PowerPoint(string code)
    {
        if (!Bureautique.PowerPoint) return;   // sans Office sur le poste, rien à vérifier
        Assert.True(new FileInfo(await Convertir(Pptx(), code)).Length > 1000);
    }

    [Fact]
    public async Task Diapos_en_images()
    {
        if (!Bureautique.PowerPoint) return;   // sans Office sur le poste, rien à vérifier
        var dossier = await Convertir(Pptx(), "PNG");
        Assert.Equal(["diapo-001.png", "diapo-002.png"], Directory.GetFiles(dossier).Select(f => Path.GetFileName(f)!).Order().ToArray());
        Assert.Contains("1920x1080", Infos(Path.Combine(dossier, "diapo-001.png")));
    }

    // ---------------------------------------------------------------- archives

    private string Zip(bool unSeulDossier = false)
    {
        var contenu = Directory.CreateDirectory(Chemin("contenu")).FullName;
        var dedans = unSeulDossier ? Directory.CreateDirectory(Path.Combine(contenu, "photos")).FullName : contenu;
        File.WriteAllText(Path.Combine(dedans, "été.txt"), "soleil");
        File.WriteAllText(Path.Combine(dedans, "hiver.txt"), "neige");
        var zip = Chemin("photos.zip");
        ZipFile.CreateFromDirectory(contenu, zip);
        Directory.Delete(contenu, true);
        return zip;
    }

    private static string[] Liste(string archive) =>
        Lancer(SeptZip, "l", "-ba", "-slt", archive).Split('\n').Where(l => l.StartsWith("Path = ")).Select(l => l[7..].Trim()).Order().ToArray();

    [Fact]
    public async Task Zip_en_7z()
    {
        var sortie = await Convertir(Zip(), "7Z");
        Assert.Equal(["été.txt", "hiver.txt"], Liste(sortie));
    }

    [Fact]
    public async Task Tar_gz_en_zip()
    {
        var zip = Zip();
        var tar = Chemin("photos.tar");
        var brut = Directory.CreateDirectory(Chemin("brut")).FullName;
        Lancer(SeptZip, "x", zip, "-o" + brut, "-y");
        Lancer(SeptZip, "a", "-ttar", tar, Path.Combine(brut, "*"));
        Lancer(SeptZip, "a", "-tgzip", Chemin("sauvegarde.tar.gz"), tar);
        File.Delete(tar);
        Directory.Delete(brut, true);
        var sortie = await Convertir(Chemin("sauvegarde.tar.gz"), "ZIP");
        Assert.EndsWith("sauvegarde.zip", sortie);
        Assert.Equal(["été.txt", "hiver.txt"], Liste(sortie));
    }

    [Fact]
    public async Task Extraire_sans_dossier_en_double()
    {
        var dossier = await Convertir(Zip(unSeulDossier: true), "DOSSIER");
        Assert.Equal(Chemin("photos"), dossier);
        Assert.Equal("soleil", File.ReadAllText(Path.Combine(dossier, "été.txt")));
    }

    [Fact]
    public async Task Archive_abimee_en_echec_propre()
    {
        var src = Chemin("abimee.zip");
        File.WriteAllBytes(src, [0x50, 0x4B, 0x03, 0x04, 1, 2, 3]);
        var r = await _travaux.Convertir(src, Famille.Archive, Formats.Trouver(Famille.Archive, "7Z"), _ => { }, CancellationToken.None);
        Assert.Equal(Issue.Echec, r.Issue);
        Assert.Single(Directory.GetFileSystemEntries(_dossier.FullName));
    }
}
