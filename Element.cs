using System.ComponentModel;
using System.IO;
using System.Windows.Media;

namespace ConvertEverything;

/// <summary>Les teintes dont le code a besoin, les mêmes que dans la palette de la fenêtre.</summary>
internal static class Teintes
{
    public static readonly Brush Douce = Figee(0xA3, 0xA3, 0xA3);
    public static readonly Brush Signal = Figee(0xFF, 0xB0, 0x00);
    public static readonly Brush Reussite = Figee(0x5F, 0xD3, 0x8D);
    public static readonly Brush Alerte = Figee(0xFF, 0x6B, 0x5E);

    private static Brush Figee(byte rouge, byte vert, byte bleu)
    {
        var pinceau = new SolidColorBrush(Color.FromRgb(rouge, vert, bleu));
        pinceau.Freeze();
        return pinceau;
    }
}

/// <summary>Un fichier de la liste : sa famille, le format vers lequel il part, et où il en est.</summary>
public sealed class Element : INotifyPropertyChanged
{
    private string _vers = "";
    private string _etat = "en attente";
    private Brush _couleur = Teintes.Douce;

    public Element(string chemin)
    {
        Chemin = chemin;
        Nom = Path.GetFileName(chemin);
        Famille = Formats.Reconnaitre(chemin);
        if (Famille == Famille.Inconnue)
        {
            _etat = "non convertible";
            Fait = true;
        }
    }

    public string Chemin { get; set; }
    public string Nom { get; }
    public Famille Famille { get; }
    /// <summary>Le menu où il est rangé. Null pour un fichier que l'appli ne sait pas convertir.</summary>
    public Rubrique? Rubrique => Formats.RubriqueDe(Famille);
    public string Type => Formats.Libelle(Famille);

    /// <summary>Vrai une fois traité (converti ou déjà au bon format), pour ne pas le refaire au lancement suivant.</summary>
    public bool Fait { get; set; }

    /// <summary>Le fichier ou le dossier obtenu.</summary>
    public string? Sortie { get; set; }

    /// <summary>« → PNG », le format choisi pour sa famille.</summary>
    public string Vers
    {
        get => _vers;
        set
        {
            _vers = value;
            Prevenir(nameof(Vers));
        }
    }

    public string Etat => _etat;
    public Brush Couleur => _couleur;

    public void Marquer(string etat, Brush couleur)
    {
        _etat = etat;
        _couleur = couleur;
        Prevenir(nameof(Etat));
        Prevenir(nameof(Couleur));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Prevenir(string propriete) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propriete));
}
