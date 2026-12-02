using System.Globalization;
using System.IO;
using System.Text;

namespace ConvertEverything;

/// <summary>
/// Écrit un PDF dont chaque page est une photo JPEG, posée telle quelle (le JPEG n'est pas réencodé : aucune perte).
/// La page prend les proportions de la photo, son grand côté fait celui d'une page A4 (842 points, 29,7 cm).
/// </summary>
public static class PdfImages
{
    private const double GrandCoteA4 = 842;

    /// <summary>Largeur, hauteur et nombre de couleurs (1 gris, 3 RVB, 4 CMJN) lus dans l'en-tête du JPEG.</summary>
    public static (int Largeur, int Hauteur, int Composantes) Dimensions(byte[] jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8) throw new InvalidDataException("Ce n'est pas un JPEG.");
        var i = 2;
        while (i + 9 < jpeg.Length)
        {
            if (jpeg[i] != 0xFF) { i++; continue; }
            var marqueur = jpeg[i + 1];
            if (marqueur == 0xFF) { i++; continue; }
            var longueur = (jpeg[i + 2] << 8) | jpeg[i + 3];
            // Les en-têtes « SOF » (C0 à CF, sauf C4 DHT, C8 et CC DAC) portent la taille de l'image.
            if (marqueur is >= 0xC0 and <= 0xCF && marqueur is not (0xC4 or 0xC8 or 0xCC))
                return ((jpeg[i + 7] << 8) | jpeg[i + 8], (jpeg[i + 5] << 8) | jpeg[i + 6], jpeg[i + 9]);
            i += 2 + longueur;
        }
        throw new InvalidDataException("Taille du JPEG introuvable.");
    }

    public static void Ecrire(IReadOnlyList<byte[]> jpegs, string sortie)
    {
        using var flux = new FileStream(sortie, FileMode.Create, FileAccess.Write);
        var positions = new List<long>();
        void Texte(string s) { var o = Encoding.ASCII.GetBytes(s); flux.Write(o); }
        void Objet(string s) { positions.Add(flux.Position); Texte(s); }
        static string N(double x) => x.ToString("0.##", CultureInfo.InvariantCulture);

        Texte("%PDF-1.4\n");
        flux.Write([0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A]);   // commentaire binaire : le fichier n'est pas du texte
        // Objets 1 (catalogue) et 2 (liste des pages), puis trois objets par page : la page, la photo, le dessin.
        var pages = string.Join(" ", jpegs.Select((_, n) => $"{3 + 3 * n} 0 R"));
        Objet("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Objet($"2 0 obj\n<< /Type /Pages /Kids [{pages}] /Count {jpegs.Count} >>\nendobj\n");
        for (var n = 0; n < jpegs.Count; n++)
        {
            var (l, h, comp) = Dimensions(jpegs[n]);
            var k = GrandCoteA4 / Math.Max(l, h);
            double pl = l * k, ph = h * k;
            int page = 3 + 3 * n, image = page + 1, dessin = page + 2;
            Objet($"{page} 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(pl)} {N(ph)}] " +
                  $"/Resources << /XObject << /Im0 {image} 0 R >> >> /Contents {dessin} 0 R >>\nendobj\n");
            var espace = comp switch { 1 => "/DeviceGray", 4 => "/DeviceCMYK /Decode [1 0 1 0 1 0 1 0]", _ => "/DeviceRGB" };
            Objet($"{image} 0 obj\n<< /Type /XObject /Subtype /Image /Width {l} /Height {h} /ColorSpace {espace} " +
                  $"/BitsPerComponent 8 /Filter /DCTDecode /Length {jpegs[n].Length} >>\nstream\n");
            flux.Write(jpegs[n]);
            Texte("\nendstream\nendobj\n");
            var contenu = $"q {N(pl)} 0 0 {N(ph)} 0 0 cm /Im0 Do Q";
            Objet($"{dessin} 0 obj\n<< /Length {contenu.Length} >>\nstream\n{contenu}\nendstream\nendobj\n");
        }
        var xref = flux.Position;
        var table = new StringBuilder($"xref\n0 {positions.Count + 1}\n0000000000 65535 f \n");
        foreach (var p in positions) table.Append(p.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        table.Append($"trailer\n<< /Size {positions.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        Texte(table.ToString());
    }
}
