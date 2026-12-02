using System.IO;
using ConvertEverything;
using Xunit;

/// <summary>La table des conversions, sans rien lancer.</summary>
public sealed class FormatsTests : IDisposable
{
    private readonly DirectoryInfo _dossier = Directory.CreateTempSubdirectory("cv-formats-");

    public void Dispose() => _dossier.Delete(true);

    [Theory]
    [InlineData("photo.JPG", Famille.Image)]
    [InlineData("IMG_0001.HEIC", Famille.Image)]
    [InlineData("logo.svg", Famille.Image)]
    [InlineData("DSC_1.NEF", Famille.Image)]
    [InlineData("film.mkv", Famille.Video)]
    [InlineData("morceau.flac", Famille.Son)]
    [InlineData("contrat.pdf", Famille.Pdf)]
    [InlineData("lettre.doc", Famille.Texte)]
    [InlineData("compta.xlsx", Famille.Tableur)]
    [InlineData("export.csv", Famille.Tableur)]
    [InlineData("expo.pptx", Famille.Diapo)]
    [InlineData("sauvegarde.tar.gz", Famille.Archive)]
    [InlineData("film.srt", Famille.SousTitres)]
    [InlineData("programme.exe", Famille.Inconnue)]
    public void Reconnait_la_famille(string nom, Famille attendue) => Assert.Equal(attendue, Formats.Reconnaitre(nom));

    [Fact]
    public void Chaque_famille_propose_son_format_par_defaut()
    {
        foreach (var f in Enum.GetValues<Famille>().Where(f => f != Famille.Inconnue))
        {
            Assert.Contains(Formats.Cibles(f), c => c.Code == Formats.Defaut(f));
            Assert.NotEmpty(Formats.Titre(f));
        }
    }

    [Theory]
    [InlineData("a.jpeg", "JPEG", true)]
    [InlineData("a.JPG", "JPEG", true)]
    [InlineData("a.tiff", "TIFF", true)]
    [InlineData("a.png", "JPEG", false)]
    [InlineData("a.zip", "DOSSIER", false)]
    public void Sait_si_le_fichier_est_deja_au_format(string nom, string code, bool attendu)
    {
        var f = Formats.Reconnaitre(nom);
        Assert.Equal(attendu, Formats.DejaAuFormat(nom, Formats.Trouver(f, code)));
    }

    [Fact]
    public void Cible_a_cote_sans_ecraser()
    {
        var src = Path.Combine(_dossier.FullName, "photo.heic");
        var png = Formats.Trouver(Famille.Image, "PNG");
        Assert.Equal(Path.Combine(_dossier.FullName, "photo.png"), Formats.Cible(src, png));
        File.WriteAllText(Path.Combine(_dossier.FullName, "photo.png"), "");
        Assert.Equal(Path.Combine(_dossier.FullName, "photo (2).png"), Formats.Cible(src, png));
    }

    [Fact]
    public void Double_extension_d_archive_gardee_entiere()
    {
        var src = Path.Combine(_dossier.FullName, "sauvegarde.tar.gz");
        Assert.Equal(Path.Combine(_dossier.FullName, "sauvegarde.zip"), Formats.Cible(src, Formats.Trouver(Famille.Archive, "ZIP")));
        Assert.Equal(Path.Combine(_dossier.FullName, "sauvegarde"), Formats.DossierCible(src, Famille.Archive));
    }

    [Fact]
    public void Dossier_des_pages_et_des_diapos()
    {
        Assert.EndsWith("rapport (pages)", Formats.DossierCible(Path.Combine(_dossier.FullName, "rapport.pdf"), Famille.Pdf));
        Assert.EndsWith("expo (diapos)", Formats.DossierCible(Path.Combine(_dossier.FullName, "expo.pptx"), Famille.Diapo));
        Assert.True(Formats.DonneUnDossier(Famille.Pdf, Formats.Trouver(Famille.Pdf, "PNG")));
        Assert.False(Formats.DonneUnDossier(Famille.Pdf, Formats.Trouver(Famille.Pdf, "TEXTE")));
    }

    [Fact]
    public void PDF_de_plusieurs_images_au_nom_du_dossier()
    {
        var vacances = Directory.CreateDirectory(Path.Combine(_dossier.FullName, "Vacances")).FullName;
        var une = Path.Combine(vacances, "plage.jpg");
        Assert.Equal(Path.Combine(vacances, "plage.pdf"), Formats.CibleDuPdf([une]));
        Assert.Equal(Path.Combine(vacances, "Vacances.pdf"), Formats.CibleDuPdf([une, Path.Combine(vacances, "mer.png")]));
    }

    [Fact]
    public void Le_pourcent_est_double_pour_Ghostscript()
    {
        var args = Formats.PdfEnImages("a.pdf", @"C:\100% sûr", Formats.Trouver(Famille.Pdf, "PNG"));
        Assert.Contains(args, a => a.Contains(@"100%% sûr\page-%03d.png"));
    }

    [Fact]
    public void Taille_lue_dans_un_JPEG()
    {
        // En-tête minimal : SOI, puis un SOF0 de 640 × 480 en 3 couleurs.
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x01, 0xE0, 0x02, 0x80, 0x03, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        Assert.Equal((640, 480, 3), PdfImages.Dimensions(jpeg));
    }
}
