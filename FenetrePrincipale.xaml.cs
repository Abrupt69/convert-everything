using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Shell;

namespace ConvertEverything;

/// <summary>
/// La fenêtre de la 2.0 : un menu par type de fichier. Chaque fichier déposé va dans sa rubrique ; chaque rubrique a
/// ses réglages (format, taille, qualité, extrait, outils PDF…). « Convertir » traite tout ce qui attend, partout.
/// </summary>
public partial class FenetrePrincipale : Window
{
    private readonly ObservableCollection<Element> _elements = new();
    private readonly ListCollectionView _vue;
    private readonly Dictionary<Rubrique, (RadioButton Onglet, TextBlock Compte)> _onglets = new();
    private Rubrique _active = Rubrique.Photos;

    // ------------------------------------------------ les réglages, par rubrique
    private readonly Dictionary<Famille, string> _formats = Enum.GetValues<Famille>()
        .Where(f => f != Famille.Inconnue).ToDictionary(f => f, Formats.Defaut);
    private int _tailleMax;
    private Qualite _qualitePhoto = Qualite.Haute;
    private int _definition;
    private bool _sansSon;
    private string _debutVideo = "", _finVideo = "";
    private Qualite _qualiteSon = Qualite.Haute;
    private bool _normaliser;
    private string _debutSon = "", _finSon = "";
    private ActionPdf _actionPdf = ActionPdf.Convertir;
    private string _pages = "";
    private string _motDePasse = "";
    private string? _dossierSortie;

    private Travaux? _travaux;
    private bool _pret;
    private CancellationTokenSource? _arret;
    private object? _courant;
    private string? _dernierResultat;
    private bool _fermerApres;

    public FenetrePrincipale()
    {
        InitializeComponent();
        LogoPlaque.Source = Logo.Charger("icone.ico", 24);
        _vue = new ListCollectionView(_elements) { Filter = o => o is Element v && v.Rubrique == _active };
        Liste.ItemsSource = _vue;
        _elements.CollectionChanged += (_, _) => Rafraichir();

        var version = typeof(FenetrePrincipale).Assembly.GetName().Version;
        TexteVersion.Text = version is null ? "" : $"v{version.Major}.{version.Minor}";
        ConstruireLeMenu();

        // Des fichiers lâchés sur l'icône de l'exe (ou passés par « Ouvrir avec ») arrivent directement dans la liste.
        Ajouter(Environment.GetCommandLineArgs().Skip(1));

        Loaded += async (_, _) => await PreparerLesOutils();
        Ouvrir(_active);
    }

    /// <summary>La barre de titre prend la couleur du fond, comme dans Download Everything.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var poignee = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        // Couleurs au format de Windows, 0x00BBVVRR. Sans effet avant Windows 11, où la barre reste sombre standard.
        var fond = 0x00141414;
        var texte = 0x00A3A3A3;
        var sombre = 1;
        _ = DwmSetWindowAttribute(poignee, 35, ref fond, sizeof(int));     // DWMWA_CAPTION_COLOR
        _ = DwmSetWindowAttribute(poignee, 36, ref texte, sizeof(int));    // DWMWA_TEXT_COLOR
        _ = DwmSetWindowAttribute(poignee, 20, ref sombre, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr fenetre, int attribut, ref int valeur, int taille);

    // ---------------------------------------------------------------- outils

    private async Task PreparerLesOutils()
    {
        string? ffmpeg = Outils.TrouverFfmpeg(), gs = Outils.TrouverGhostscript(), septZip = Outils.Trouver7z();
        if (ffmpeg is null || gs is null || septZip is null)
        {
            // Premier lancement sur un poste qui n'a pas tout : ce que l'exécutable transporte est déposé dans le profil.
            TexteEtat.Text = "Préparation au premier lancement…";
            Barre.IsIndeterminate = true;
            await Task.Run(Outils.Deployer);
            Barre.IsIndeterminate = false;
            ffmpeg = Outils.TrouverFfmpeg();
            gs = Outils.TrouverGhostscript();
            septZip = Outils.Trouver7z();
        }
        _travaux = new Travaux(ffmpeg, gs, septZip, ligne => Dispatcher.InvokeAsync(() => Ecrire(ligne)));

        var manque = new List<string>();
        if (ffmpeg is null) manque.Add("ffmpeg (photos, vidéos, sons, sous-titres)");
        if (gs is null) manque.Add("Ghostscript (PDF)");
        if (septZip is null) manque.Add("7-Zip (archives)");
        Bandeau.Visibility = manque.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        TexteBandeau.Text = $"Introuvable sur ce poste : {string.Join(" et ", manque)}. Ces fichiers-là seront laissés de côté.";
        _pret = true;
        ConstruireLesReglages();
        Rafraichir();
    }

    // ------------------------------------------------------------ le menu

    private static readonly (Rubrique R, string Depot, string Formats)[] Rubriques =
    [
        (Rubrique.Photos, "Glissez ici des photos ou des images", "JPEG, PNG, HEIC, WebP, AVIF, TIFF, RAW d'appareil photo, SVG, PSD…"),
        (Rubrique.Videos, "Glissez ici des vidéos, et leurs sous-titres", "MP4, MOV, MKV, AVI, WebM, WMV, MTS… · SRT, VTT, ASS"),
        (Rubrique.Sons, "Glissez ici des musiques ou des enregistrements", "MP3, WAV, FLAC, M4A, OGG, Opus, WMA, AIFF…"),
        (Rubrique.Documents, "Glissez ici des documents Word, Excel ou PowerPoint", "DOCX, DOC, ODT, RTF, TXT · XLSX, XLS, ODS, CSV · PPTX, PPT, ODP"),
        (Rubrique.Pdf, "Glissez ici des PDF", "Pour les convertir, les fusionner, en extraire des pages, les séparer ou les protéger"),
        (Rubrique.Archives, "Glissez ici des archives", "ZIP, 7Z, RAR, TAR, TAR.GZ, ISO, CAB… pour changer de format ou les extraire"),
    ];

    private void ConstruireLeMenu()
    {
        for (var i = 0; i < Rubriques.Length; i++)
        {
            var r = Rubriques[i].R;
            bool premier = i == 0, dernier = i == Rubriques.Length - 1;
            var nom = new TextBlock
            {
                Text = Formats.NomDeRubrique(r).ToUpperInvariant(),
                FontFamily = new System.Windows.Media.FontFamily("Bahnschrift"),
                FontStretch = FontStretches.SemiCondensed,
                FontWeight = FontWeights.SemiBold,
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var compte = new TextBlock
            {
                FontFamily = new System.Windows.Media.FontFamily("Bahnschrift"),
                FontSize = 13,
                Margin = new Thickness(7, 0, 0, 0),
                Opacity = 0.75,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var contenu = new StackPanel { Orientation = Orientation.Horizontal };
            contenu.Children.Add(nom);
            contenu.Children.Add(compte);
            var onglet = new RadioButton
            {
                Style = (Style)FindResource("Onglet"),
                GroupName = "Rubrique",
                Content = contenu,
                Margin = new Thickness(premier ? 0 : -1, 0, 0, 0),
                Tag = new CornerRadius(premier ? 2 : 0, dernier ? 2 : 0, dernier ? 2 : 0, premier ? 2 : 0),
                IsChecked = r == _active,
            };
            onglet.Checked += (_, _) => Ouvrir(r);
            Menu.Children.Add(onglet);
            _onglets[r] = (onglet, compte);
        }
    }

    /// <summary>Montre une rubrique : ses fichiers et ses réglages.</summary>
    private void Ouvrir(Rubrique r)
    {
        _active = r;
        if (_onglets[r].Onglet.IsChecked != true) _onglets[r].Onglet.IsChecked = true;
        var (_, depot, formats) = Rubriques.First(x => x.R == r);
        TexteDepot.Text = depot;
        TexteDepotFormats.Text = formats;
        _vue.Refresh();
        ConstruireLesReglages();
        Rafraichir();
    }

    // ----------------------------------------------------------------- liste

    /// <summary>Ajoute des fichiers ou des dossiers entiers ; montre la rubrique qui a reçu les premiers.</summary>
    private void Ajouter(IEnumerable<string> chemins)
    {
        var nouveaux = new List<Element>();
        foreach (var chemin in chemins)
        {
            if (Directory.Exists(chemin))
            {
                try
                {
                    // Tout le dossier, sous-dossiers compris, sauf les fichiers provisoires d'une conversion en cours.
                    var contenu = Directory.EnumerateFiles(chemin, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                        .Where(f => !f.Contains(".partiel", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    foreach (var fichier in contenu) AjouterUnFichier(fichier, nouveaux);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Dossier illisible, il n'apporte rien.
                }
            }
            else if (File.Exists(chemin))
            {
                AjouterUnFichier(chemin, nouveaux);
            }
        }
        var rangees = nouveaux.Where(v => v.Rubrique is not null).ToList();
        var inconnus = nouveaux.Count - rangees.Count;
        if (rangees.Count > 0 && !rangees.Any(v => v.Rubrique == _active)) Ouvrir(rangees[0].Rubrique!.Value);
        else
        {
            _vue.Refresh();
            Rafraichir();
        }
        if (inconnus > 0)
            TexteEtat.Text = inconnus == 1 ? "1 fichier laissé de côté : son format n'est pas pris en charge"
                                           : $"{inconnus} fichiers laissés de côté : leur format n'est pas pris en charge";
    }

    private void AjouterUnFichier(string chemin, List<Element> nouveaux)
    {
        if (_elements.Any(v => string.Equals(v.Chemin, chemin, StringComparison.OrdinalIgnoreCase))) return;
        var element = new Element(chemin);
        nouveaux.Add(element);
        if (element.Rubrique is null) return;   // ni rangé, ni montré : il est compté à part
        element.Vers = Destination(element);
        _elements.Add(element);
    }

    private void ChoisirDesFichiers(object sender, RoutedEventArgs e)
    {
        var dialogue = new Microsoft.Win32.OpenFileDialog { Title = "Choisir des fichiers à convertir", Multiselect = true, Filter = "Tous les fichiers|*.*" };
        if (dialogue.ShowDialog(this) == true) Ajouter(dialogue.FileNames);
    }

    private void ViderLaRubrique(object sender, RoutedEventArgs e)
    {
        foreach (var v in _elements.Where(v => v.Rubrique == _active).ToList()) _elements.Remove(v);
        Resultat.Visibility = Visibility.Collapsed;
        if (_pret) TexteEtat.Text = "Prêt";
    }

    private void SurvolerAvecUnDepot(object sender, DragEventArgs e)
    {
        e.Effects = _arret is null && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void RecevoirUnDepot(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_arret is not null) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] chemins) Ajouter(chemins);
    }

    /// <summary>Met chaque commande dans l'état qui convient, selon qu'un travail est en cours ou non.</summary>
    private void Rafraichir()
    {
        if (_vue is null || TexteTotal is null) return;   // pendant la construction de la fenêtre
        var libre = _arret is null;
        var ici = _elements.Count(v => v.Rubrique == _active);
        ZoneVide.Visibility = ici == 0 ? Visibility.Visible : Visibility.Collapsed;
        ZoneListe.Visibility = ici == 0 ? Visibility.Collapsed : Visibility.Visible;
        BoutonAjouter.IsEnabled = libre;
        BoutonVider.IsEnabled = libre && ici > 0;

        foreach (var (r, (onglet, compte)) in _onglets)
        {
            var n = _elements.Count(v => v.Rubrique == r);
            compte.Text = n == 0 ? "" : n.ToString();
        }

        foreach (var commande in PanneauReglages.Children.OfType<FrameworkElement>().Concat([ChoixGarder, ChoixRemplacer, ChoixACote, ChoixDossier]))
        {
            commande.IsEnabled = libre;
            commande.Opacity = libre ? 1 : 0.5;
        }

        var attente = _elements.Where(v => !v.Fait).ToList();
        var rubriques = attente.Select(v => v.Rubrique).Distinct().Count();
        TexteTotal.Text = attente.Count == 0 ? "Photos · vidéos · sons · documents · PDF · archives"
            : $"{Fichiers(attente.Count)} à traiter" + (rubriques > 1 ? $", dans {rubriques} rubriques" : "");
        BoutonLancer.Content = libre ? "_Convertir" : "A_rrêter";
        BoutonLancer.IsEnabled = !libre || (_pret && attente.Count > 0);
    }

    private static string Fichiers(int n) => n == 1 ? "1 fichier" : $"{n} fichiers";

    // ------------------------------------------------------------ réglages

    /// <summary>Les lignes de réglages de la rubrique ouverte. Reconstruites quand un choix en fait apparaître d'autres.</summary>
    private void ConstruireLesReglages()
    {
        PanneauReglages.Children.Clear();
        switch (_active)
        {
            case Rubrique.Photos:
                Ajouter(Rangee("FORMAT", Selecteur(Formats.Cibles(Famille.Image).Select(c => (c.Code, c.Code, c.Aide)), _formats[Famille.Image],
                    code => { _formats[Famille.Image] = code; Change(Rubrique.Photos, reconstruire: true); }, 64, Possible(Famille.Image))));
                if (_formats[Famille.Image] != "ICO")
                    Ajouter(Rangee("TAILLE", Selecteur([
                            (0, "Originale", "La taille d'origine, pixel pour pixel."),
                            (3840, "3840 px", "4K : le plus grand côté ramené à 3840 pixels, jamais agrandi."),
                            (1920, "1920 px", "Full HD : le plus grand côté ramené à 1920 pixels. Parfait pour un écran ou un envoi."),
                            (1280, "1280 px", "Le plus grand côté ramené à 1280 pixels. Léger, pour le web ou une messagerie."),
                            (640, "640 px", "Le plus grand côté ramené à 640 pixels. Très léger, pour une vignette.")],
                        _tailleMax, t => { _tailleMax = t; Change(Rubrique.Photos); }, 92)));
                if (_formats[Famille.Image] is "JPEG" or "WEBP" or "AVIF" or "PDF")
                    Ajouter(Rangee("QUALITÉ", SelecteurQualite(_qualitePhoto, q => { _qualitePhoto = q; Change(Rubrique.Photos); },
                        "La meilleure image possible, fichier plus lourd.", "Aucune différence visible, fichier raisonnable.",
                        "Un fichier bien plus léger, la photo reste belle à l'écran.")));
                break;

            case Rubrique.Videos:
                var video = _formats[Famille.Video];
                Ajouter(Rangee("FORMAT", Selecteur(Formats.Cibles(Famille.Video).Select(c => (c.Code, c.Code, c.Aide)), video,
                    code => { _formats[Famille.Video] = code; Change(Rubrique.Videos, reconstruire: true); }, 64, Possible(Famille.Video))));
                if (video is "MP4" or "MKV" or "MOV" or "WEBM" or "AVI")
                {
                    Ajouter(Rangee("DÉFINITION", Selecteur([
                            (0, "Originale", "La définition d'origine."),
                            (2160, "4K", "2160p, jamais agrandie."),
                            (1080, "1080p", "Full HD. Le petit côté ramené à 1080 pixels (une vidéo en hauteur garde 1080 de large)."),
                            (720, "720p", "HD, bien plus léger. Parfait pour partager."),
                            (480, "480p", "Très léger, pour un vieux téléphone ou un envoi lent.")],
                        _definition, d => { _definition = d; Change(Rubrique.Videos); }, 92)));
                    Ajouter(Rangee("SON", Selecteur([
                            (false, "Garder", "Le son reste."),
                            (true, "Enlever", "La vidéo sort muette.")],
                        _sansSon, s => { _sansSon = s; Change(Rubrique.Videos); }, 92)));
                }
                Ajouter(Rangee("EXTRAIT", Extrait(_debutVideo, _finVideo, t => { _debutVideo = t; Change(Rubrique.Videos); },
                    t => { _finVideo = t; Change(Rubrique.Videos); }, "Toute la vidéo si les deux restent vides.")));
                if (_elements.Any(v => v.Famille == Famille.SousTitres))
                    Ajouter(Rangee("SOUS-TITRES", Selecteur(Formats.Cibles(Famille.SousTitres).Select(c => (c.Code, c.Code, c.Aide)),
                        _formats[Famille.SousTitres], code => { _formats[Famille.SousTitres] = code; Change(Rubrique.Videos); }, 64,
                        Possible(Famille.SousTitres))));
                break;

            case Rubrique.Sons:
                var son = _formats[Famille.Son];
                Ajouter(Rangee("FORMAT", Selecteur(Formats.Cibles(Famille.Son).Select(c => (c.Code, c.Code, c.Aide)), son,
                    code => { _formats[Famille.Son] = code; Change(Rubrique.Sons, reconstruire: true); }, 64, Possible(Famille.Son))));
                if (son is not ("WAV" or "FLAC" or "AIFF"))
                    Ajouter(Rangee("QUALITÉ", SelecteurQualite(_qualiteSon, q => { _qualiteSon = q; Change(Rubrique.Sons); },
                        "Le débit le plus haut du format (320 kbit/s en MP3).", "Indiscernable de l'original à l'oreille (environ 190 kbit/s en MP3).",
                        "Pour la voix, les podcasts, les mémos (environ 115 kbit/s en MP3).")));
                Ajouter(Rangee("VOLUME", Selecteur([
                        (false, "Tel quel", "Le volume ne change pas."),
                        (true, "Égalisé", "Tous les fichiers au même niveau (−16 LUFS, celui des plateformes d'écoute) : plus de morceau trop faible ou trop fort.")],
                    _normaliser, n => { _normaliser = n; Change(Rubrique.Sons); }, 92)));
                Ajouter(Rangee("EXTRAIT", Extrait(_debutSon, _finSon, t => { _debutSon = t; Change(Rubrique.Sons); },
                    t => { _finSon = t; Change(Rubrique.Sons); }, "Tout le son si les deux restent vides.")));
                break;

            case Rubrique.Documents:
                foreach (var (f, titre) in new[] { (Famille.Texte, "TEXTES EN"), (Famille.Tableur, "TABLEURS EN"), (Famille.Diapo, "DIAPOS EN") })
                    Ajouter(Rangee(titre, Selecteur(Formats.Cibles(f).Select(c => (c.Code, c.Code, c.Aide)), _formats[f],
                        code => { _formats[f] = code; Change(Rubrique.Documents); }, 64, Possible(f))));
                break;

            case Rubrique.Pdf:
                Ajouter(Rangee("ACTION", Selecteur([
                        (ActionPdf.Convertir, "Convertir", "En Word, en images ou en texte."),
                        (ActionPdf.Fusionner, "Fusionner", "Tous les PDF de la liste en un seul, dans l'ordre de la liste."),
                        (ActionPdf.Extraire, "Extraire", "Seulement certaines pages, dans un nouveau PDF."),
                        (ActionPdf.Separer, "Séparer", "Un PDF par page, rangés dans un dossier."),
                        (ActionPdf.Proteger, "Protéger", "Un mot de passe sera demandé pour l'ouvrir.")],
                    _actionPdf, a => { _actionPdf = a; Change(Rubrique.Pdf, reconstruire: true); }, 100)));
                switch (_actionPdf)
                {
                    case ActionPdf.Convertir:
                        Ajouter(Rangee("EN", Selecteur(Formats.Cibles(Famille.Pdf).Select(c => (c.Code, c.Code, c.Aide)), _formats[Famille.Pdf],
                            code => { _formats[Famille.Pdf] = code; Change(Rubrique.Pdf); }, 76, Possible(Famille.Pdf))));
                        break;
                    case ActionPdf.Extraire:
                        Ajouter(Rangee("PAGES", Saisie(_pages, t => { _pages = t; Change(Rubrique.Pdf); }, 220,
                            "Par exemple « 1-3, 5, 8- » : les pages 1 à 3, la 5, et de la 8 à la fin.")));
                        break;
                    case ActionPdf.Proteger:
                        Ajouter(Rangee("MOT DE PASSE", Saisie(_motDePasse, t => { _motDePasse = t; Change(Rubrique.Pdf); }, 220,
                            "Notez-le bien : sans lui, le PDF protégé ne s'ouvre plus. L'original, lui, reste tel quel.")));
                        break;
                }
                break;

            case Rubrique.Archives:
                Ajouter(Rangee("EN", Selecteur(Formats.Cibles(Famille.Archive).Select(c => (c.Code, c.Code, c.Aide)), _formats[Famille.Archive],
                    code => { _formats[Famille.Archive] = code; Change(Rubrique.Archives); }, 88, Possible(Famille.Archive))));
                break;
        }
        ChangerOriginaux(this, new RoutedEventArgs());
        Rafraichir();
        void Ajouter(UIElement e) => PanneauReglages.Children.Add(e);
    }

    /// <summary>Ce format-là est-il faisable sur ce poste ? Sinon, pourquoi (Office absent…).</summary>
    private Func<string, string?> Possible(Famille f) => code =>
        _travaux is null || _travaux.SaitFaire(f, Formats.Trouver(f, code)) ? null : Travaux.Pourquoi(f);

    /// <summary>
    /// Un réglage a changé : les fichiers de la rubrique disent leur nouvelle destination, et ceux déjà faits repassent
    /// « en attente » (on peut sortir la même photo en PNG, puis en WebP réduite, sans la redéposer).
    /// </summary>
    private void Change(Rubrique r, bool reconstruire = false)
    {
        foreach (var v in _elements.Where(v => v.Rubrique == r))
        {
            v.Vers = Destination(v);
            if (v.Fait && File.Exists(v.Chemin))
            {
                v.Fait = false;
                v.Marquer("en attente", Teintes.Douce);
            }
        }
        if (reconstruire) ConstruireLesReglages();
        else Rafraichir();
    }

    /// <summary>Ce qui va arriver au fichier, en quelques mots : « → JPEG · 1920 px », « → MP4 · 720p · muet »…</summary>
    private string Destination(Element v)
    {
        var morceaux = new List<string>();
        switch (v.Famille)
        {
            case Famille.Image:
                morceaux.Add(_formats[Famille.Image] == "PDF" ? "un PDF" : _formats[Famille.Image]);
                if (_tailleMax > 0 && _formats[Famille.Image] != "ICO") morceaux.Add($"{_tailleMax} px");
                break;
            case Famille.Video:
                morceaux.Add(_formats[Famille.Video]);
                if (_definition > 0 && _formats[Famille.Video] is "MP4" or "MKV" or "MOV" or "WEBM" or "AVI") morceaux.Add(_definition == 2160 ? "4K" : $"{_definition}p");
                if (_sansSon && _formats[Famille.Video] is "MP4" or "MKV" or "MOV" or "WEBM" or "AVI") morceaux.Add("muette");
                if (_debutVideo.Trim().Length + _finVideo.Trim().Length > 0) morceaux.Add("extrait");
                break;
            case Famille.Son:
                morceaux.Add(_formats[Famille.Son]);
                if (_normaliser) morceaux.Add("égalisé");
                if (_debutSon.Trim().Length + _finSon.Trim().Length > 0) morceaux.Add("extrait");
                break;
            case Famille.Pdf:
                morceaux.Add(_actionPdf switch
                {
                    ActionPdf.Fusionner => "fusion",
                    ActionPdf.Extraire => Formats.ListeDePages(_pages) is { } p ? "pages " + p : "pages ?",
                    ActionPdf.Separer => "une par page",
                    ActionPdf.Proteger => "protégé",
                    _ => _formats[Famille.Pdf],
                });
                break;
            default:
                morceaux.Add(_formats[v.Famille]);
                break;
        }
        return "→ " + string.Join(" · ", morceaux);
    }

    // ----------------------------------------- petites briques de réglages

    /// <summary>Une ligne du panneau : l'étiquette à gauche, la commande à droite.</summary>
    private Border Rangee(string etiquette, UIElement contenu)
    {
        var grille = new Grid();
        grille.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        grille.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grille.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grille.Children.Add(new TextBlock { Text = etiquette, Style = (Style)FindResource("Etiquette"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 0, 0) });
        Grid.SetColumn(contenu, 2);
        grille.Children.Add(contenu);
        return new Border { Style = (Style)FindResource("Ligne"), Padding = new Thickness(0, 8, 0, 8), Child = grille };
    }

    /// <summary>
    /// Une rangée de touches (une seule choisie), et sous elle, une phrase qui dit à quoi sert le choix.
    /// <paramref name="impossible"/> dit pourquoi un choix ne peut pas se faire sur ce poste (la phrase passe alors en rouge).
    /// </summary>
    private StackPanel Selecteur<T>(IEnumerable<(T Valeur, string Texte, string Aide)> choix, T actuel, Action<T> choisir, double largeur,
                                    Func<T, string?>? impossible = null)
    {
        var liste = choix.ToList();
        var pile = new StackPanel();
        var rangee = new StackPanel { Orientation = Orientation.Horizontal };
        var aide = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        void Dire(T valeur)
        {
            var c = liste.First(x => EqualityComparer<T>.Default.Equals(x.Valeur, valeur));
            var pourquoi = impossible?.Invoke(valeur);
            aide.Text = pourquoi ?? c.Aide;
            aide.Foreground = pourquoi is null ? Teintes.Douce : Teintes.Alerte;
        }
        var groupe = Guid.NewGuid().ToString("N");
        for (var i = 0; i < liste.Count; i++)
        {
            var (valeur, texte, info) = liste[i];
            bool premier = i == 0, dernier = i == liste.Count - 1;
            var touche = new RadioButton
            {
                Style = (Style)FindResource("Touche"),
                GroupName = groupe,
                Content = texte,
                Width = largeur,
                ToolTip = info,
                // Marge négative d'un pixel pour que les contours se recouvrent au lieu de doubler.
                Margin = new Thickness(premier ? 0 : -1, 0, 0, 0),
                Tag = new CornerRadius(premier ? 2 : 0, dernier ? 2 : 0, dernier ? 2 : 0, premier ? 2 : 0),
                IsChecked = EqualityComparer<T>.Default.Equals(valeur, actuel),
            };
            touche.Checked += (_, _) =>
            {
                Dire(valeur);
                choisir(valeur);
            };
            rangee.Children.Add(touche);
        }
        pile.Children.Add(rangee);
        pile.Children.Add(aide);
        Dire(actuel);
        return pile;
    }

    private StackPanel SelecteurQualite(Qualite actuelle, Action<Qualite> choisir, string maximale, string haute, string legere) =>
        Selecteur([(Qualite.Maximale, "Maximale", maximale), (Qualite.Haute, "Haute", haute), (Qualite.Legere, "Légère", legere)],
                  actuelle, choisir, 92);

    /// <summary>Un champ à remplir, et une phrase d'aide à côté.</summary>
    private StackPanel Saisie(string valeur, Action<string> changer, double largeur, string aide)
    {
        var pile = new StackPanel { Orientation = Orientation.Horizontal };
        var champ = new TextBox { Style = (Style)FindResource("ChampSaisie"), Width = largeur, Text = valeur };
        champ.TextChanged += (_, _) => changer(champ.Text);
        pile.Children.Add(champ);
        pile.Children.Add(new TextBlock
        {
            Text = aide, FontSize = 12.5, Foreground = Teintes.Douce, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), MaxWidth = 380,
        });
        return pile;
    }

    /// <summary>Début et fin d'un extrait, en minutes et secondes.</summary>
    private StackPanel Extrait(string debut, string fin, Action<string> changerDebut, Action<string> changerFin, string aide)
    {
        var pile = new StackPanel { Orientation = Orientation.Horizontal };
        TextBlock Mot(string t) => new() { Text = t, Foreground = Teintes.Douce, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        TextBox Champ(string v, Action<string> changer)
        {
            var c = new TextBox { Style = (Style)FindResource("ChampSaisie"), Width = 92, Text = v, ToolTip = "Par exemple 1:30, ou 90 (en secondes)" };
            c.TextChanged += (_, _) => changer(c.Text);
            return c;
        }
        pile.Children.Add(Mot("de"));
        pile.Children.Add(Champ(debut, changerDebut));
        pile.Children.Add(Mot("  à"));
        pile.Children.Add(Champ(fin, changerFin));
        pile.Children.Add(new TextBlock
        {
            Text = aide + " Temps en minutes:secondes (1:30) ou en secondes (90).", FontSize = 12.5, Foreground = Teintes.Douce,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), MaxWidth = 330,
        });
        return pile;
    }

    // ------------------------------------------------------------ conversion

    /// <summary>Un travail : un ou plusieurs fichiers de la liste, et ce qu'il faut en faire.</summary>
    private sealed record Lot(List<Element> Elements, string Nom, bool PeutRemplacer, string Format,
                              Func<Action<double>, CancellationToken, Task<Resultat>> Faire);

    private async void LancerOuArreter(object sender, RoutedEventArgs e)
    {
        if (_arret is not null)
        {
            _arret.Cancel();
            TexteEtat.Text = "Arrêt en cours…";
            return;
        }
        if (_travaux is null) return;

        var aFaire = _elements.Where(v => !v.Fait).ToList();
        if (aFaire.Count == 0) return;
        if (!Preparer(aFaire, out var lots, out var probleme))
        {
            TexteEtat.Text = probleme;
            TexteEtat.Foreground = Teintes.Alerte;
            return;
        }
        TexteEtat.ClearValue(TextBlock.ForegroundProperty);

        var remplacer = ChoixRemplacer.IsChecked == true;
        var arret = new CancellationTokenSource();
        _arret = arret;
        Journal.Clear();
        Resultat.Visibility = Visibility.Collapsed;
        Rafraichir();

        int convertis = 0, deja = 0, rates = 0;
        var arrete = false;
        try
        {
            for (var rang = 0; rang < lots.Count; rang++)
            {
                var lot = lots[rang];
                _courant = lot;
                Avancer(lot, rang, lots.Count, 0);

                Resultat resultat;
                var r = rang;
                Action<double> avancer = part => Dispatcher.InvokeAsync(() => { if (ReferenceEquals(_courant, lot)) Avancer(lot, r, lots.Count, part); });
                try
                {
                    resultat = await lot.Faire(avancer, arret.Token);
                }
                catch (OperationCanceledException)
                {
                    foreach (var v in lot.Elements) v.Marquer("en attente", Teintes.Douce);
                    arrete = true;
                    break;
                }
                finally
                {
                    _courant = null;
                }

                foreach (var v in lot.Elements)
                {
                    switch (resultat.Issue)
                    {
                        case Issue.Converti:
                            v.Fait = true;
                            v.Sortie = resultat.Sortie;
                            v.Marquer("fait", Teintes.Reussite);
                            convertis++;
                            if (remplacer && lot.PeutRemplacer) Remplacer(v, resultat.Sortie);
                            break;
                        case Issue.DejaAuFormat:
                            v.Fait = true;
                            v.Marquer("déjà en " + lot.Format, Teintes.Douce);
                            deja++;
                            break;
                        default:
                            v.Marquer("échec", Teintes.Alerte);
                            rates++;
                            break;
                    }
                }
                if (resultat.Issue == Issue.Converti) _dernierResultat = lot.Elements[0].Sortie ?? resultat.Sortie;
            }
        }
        finally
        {
            _courant = null;
            _arret = null;
            arret.Dispose();
            Barre.IsIndeterminate = false;
            Barre.Value = 0;
            BarreDesTaches.ProgressState = TaskbarItemProgressState.None;
            Rafraichir();
        }
        if (_fermerApres)
        {
            Close();
            return;
        }

        TexteEtat.Text = arrete ? "Arrêté" : rates == 0 ? "Terminé" : $"Terminé, {rates} en échec";
        if (convertis > 0 || deja > 0)
        {
            var phrase = convertis switch
            {
                0 => "Aucun fichier traité",
                1 => "1 fichier traité",
                _ => $"{convertis} fichiers traités",
            };
            if (deja > 0) phrase += deja == 1 ? " · 1 déjà au bon format" : $" · {deja} déjà au bon format";
            if (remplacer && convertis > 0 && lots.Any(l => l.PeutRemplacer)) phrase += " · originaux à la corbeille";
            TexteResultat.Text = phrase;
            BoutonMontrer.Visibility = _dernierResultat is null ? Visibility.Collapsed : Visibility.Visible;
            Resultat.Visibility = Visibility.Visible;
        }
        // Un échec s'explique dans le journal, il s'ouvre donc de lui-même.
        if (rates > 0) Journal.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// L'original part à la corbeille. Si le fichier obtenu a la même extension, à côté (« photo (2).jpg » réduite),
    /// il prend le nom de l'original : remplacer, c'est retrouver son fichier là où il était.
    /// </summary>
    private void Remplacer(Element v, string? sortie)
    {
        try
        {
            Travaux.Corbeille(v.Chemin);
            if (sortie is not null && File.Exists(sortie)
                && string.Equals(Path.GetDirectoryName(sortie), Path.GetDirectoryName(v.Chemin), StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetExtension(sortie), Path.GetExtension(v.Chemin), StringComparison.OrdinalIgnoreCase)
                && !File.Exists(v.Chemin))
            {
                File.Move(sortie, v.Chemin);
                v.Sortie = v.Chemin;
            }
        }
        catch (Exception erreur) when (erreur is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            Ecrire($"L'original n'a pas pu partir à la corbeille, il reste en place : {erreur.Message}");
        }
    }

    /// <summary>
    /// Transforme la liste en travaux, avec les réglages de chaque rubrique. Faux, avec la raison, si un réglage tapé
    /// à la main ne va pas (un temps, une liste de pages, un mot de passe vide).
    /// </summary>
    private bool Preparer(List<Element> aFaire, out List<Lot> lots, out string probleme)
    {
        lots = [];
        probleme = "";
        var dossier = _dossierSortie;

        Reglages Base() => new() { DossierSortie = dossier };
        bool Temps(string debut, string fin, string quoi, out TimeSpan? d, out TimeSpan? f, out string pb)
        {
            pb = "";
            f = null;
            if (!Formats.LireTemps(debut, out d) || !Formats.LireTemps(fin, out f))
            {
                pb = $"Extrait des {quoi} : temps illisible. Écrivez par exemple 1:30, ou 90 (en secondes).";
                return false;
            }
            if (d is not null && f is not null && f <= d)
            {
                pb = $"Extrait des {quoi} : la fin doit venir après le début.";
                return false;
            }
            return true;
        }

        TimeSpan? dv = null, fv = null, ds = null, fs = null;
        if (aFaire.Any(v => v.Famille == Famille.Video) && !Temps(_debutVideo, _finVideo, "vidéos", out dv, out fv, out probleme)) return false;
        if (aFaire.Any(v => v.Famille == Famille.Son) && !Temps(_debutSon, _finSon, "sons", out ds, out fs, out probleme)) return false;
        var pdfs = aFaire.Where(v => v.Famille == Famille.Pdf).ToList();
        string? pages = null;
        if (pdfs.Count > 0 && _actionPdf == ActionPdf.Extraire && (pages = Formats.ListeDePages(_pages)) is null)
        {
            probleme = "PDF : quelles pages extraire ? Écrivez par exemple 1-3, 5, 8-";
            return false;
        }
        if (pdfs.Count > 0 && _actionPdf == ActionPdf.Proteger && _motDePasse.Length == 0)
        {
            probleme = "PDF : choisissez le mot de passe qui protégera les fichiers.";
            return false;
        }
        if (pdfs.Count == 1 && _actionPdf == ActionPdf.Fusionner)
        {
            probleme = "PDF : il en faut au moins deux pour les fusionner.";
            return false;
        }

        var photo = new Reglages { DossierSortie = dossier, TailleMax = _formats[Famille.Image] == "ICO" ? 0 : _tailleMax, Qualite = _qualitePhoto };
        var videoBrute = _formats[Famille.Video] is "MP4" or "MKV" or "MOV" or "WEBM" or "AVI";
        var video = new Reglages
        {
            DossierSortie = dossier, Debut = dv, Fin = fv,
            Definition = videoBrute ? _definition : 0, SansSon = videoBrute && _sansSon,
        };
        var son = new Reglages { DossierSortie = dossier, Debut = ds, Fin = fs, Qualite = _qualiteSon, Normaliser = _normaliser };
        var travaux = _travaux!;

        Lot UnFichier(Element v, Reglages r)
        {
            var format = Formats.Trouver(v.Famille, _formats[v.Famille]);
            return new Lot([v], v.Nom, true, format.Code, (avancer, jeton) => travaux.Convertir(v.Chemin, v.Famille, format, avancer, jeton, r));
        }

        // Les images à mettre en PDF : celles d'un même dossier forment un seul PDF.
        var enPdf = new Dictionary<string, List<Element>>(StringComparer.OrdinalIgnoreCase);
        Lot? fusion = null;
        foreach (var v in aFaire)
        {
            switch (v.Famille)
            {
                case Famille.Image when _formats[Famille.Image] == "PDF":
                    var d = Path.GetDirectoryName(v.Chemin) ?? "";
                    if (!enPdf.TryGetValue(d, out var groupe))
                    {
                        groupe = [];
                        enPdf[d] = groupe;
                        var images = groupe;
                        lots.Add(new Lot(groupe, "", true, "PDF", (avancer, jeton) =>
                        {
                            var chemins = images.Select(i => i.Chemin).ToList();
                            return travaux.ImagesEnPdf(chemins, Formats.CibleDuPdf(chemins, dossier), avancer, jeton, photo);
                        }));
                    }
                    groupe.Add(v);
                    break;
                case Famille.Image:
                    lots.Add(UnFichier(v, photo));
                    break;
                case Famille.Video:
                    lots.Add(UnFichier(v, video));
                    break;
                case Famille.Son:
                    lots.Add(UnFichier(v, son));
                    break;
                case Famille.Pdf:
                    switch (_actionPdf)
                    {
                        case ActionPdf.Fusionner:
                            if (fusion is null)
                            {
                                var liste = new List<Element>();
                                fusion = new Lot(liste, "", false, "PDF",
                                    (_, jeton) => travaux.FusionnerPdf(liste.Select(p => p.Chemin).ToList(), dossier, jeton));
                                lots.Add(fusion);
                            }
                            fusion.Elements.Add(v);
                            break;
                        case ActionPdf.Extraire:
                            lots.Add(new Lot([v], v.Nom, false, "PDF", (_, jeton) => travaux.ExtrairePages(v.Chemin, pages!, dossier, jeton)));
                            break;
                        case ActionPdf.Separer:
                            lots.Add(new Lot([v], v.Nom, false, "PDF", (_, jeton) => travaux.SeparerPdf(v.Chemin, dossier, jeton)));
                            break;
                        case ActionPdf.Proteger:
                            var mdp = _motDePasse;
                            lots.Add(new Lot([v], v.Nom, false, "PDF", (_, jeton) => travaux.ProtegerPdf(v.Chemin, mdp, dossier, jeton)));
                            break;
                        default:
                            lots.Add(UnFichier(v, Base()));
                            break;
                    }
                    break;
                default:
                    lots.Add(UnFichier(v, Base()));
                    break;
            }
        }
        foreach (var l in lots.Where(l => l.Nom.Length == 0).ToList())
            lots[lots.IndexOf(l)] = l with { Nom = l.Format == "PDF" && l.Elements[0].Famille == Famille.Pdf
                ? $"{l.Elements.Count} PDF en un seul" : l.Elements.Count == 1 ? l.Elements[0].Nom : $"{l.Elements.Count} images en un PDF" };
        return true;
    }

    /// <summary>Avance la barre. <paramref name="part"/> vaut -1 quand l'outil ne dit pas où il en est (Office, PDF).</summary>
    private void Avancer(Lot lot, int rang, int total, double part)
    {
        var inconnu = part < 0;
        foreach (var v in lot.Elements) v.Marquer(inconnu || part == 0 ? "en cours" : $"{part * 100:0} %", Teintes.Signal);
        var ensemble = (rang + Math.Max(0, part)) / total;
        Barre.IsIndeterminate = inconnu && total == 1;
        Barre.Value = ensemble * 100;
        TexteEtat.Text = total > 1 ? $"{rang + 1} / {total} · {lot.Nom}" : lot.Nom;
        BarreDesTaches.ProgressState = TaskbarItemProgressState.Normal;
        BarreDesTaches.ProgressValue = ensemble;
    }

    private void ChangerOriginaux(object sender, RoutedEventArgs e)
    {
        if (TexteOriginaux is null) return;   // pendant la construction de la fenêtre
        var outilPdf = _active == Rubrique.Pdf && _actionPdf != ActionPdf.Convertir;
        TexteOriginaux.Text = outilPdf ? "Les outils PDF gardent toujours l'original"
            : ChoixRemplacer.IsChecked == true ? "L'original part à la corbeille une fois converti"
            : "L'original reste où il est";
    }

    // --------------------------------------------------------- destination

    private void MettreACote(object sender, RoutedEventArgs e)
    {
        _dossierSortie = null;
        if (TexteDestination is not null) TexteDestination.Text = "Dans le dossier de chaque original";
        foreach (var r in Enum.GetValues<Rubrique>()) Change(r);
    }

    private void ChoisirLeDossier(object sender, RoutedEventArgs e)
    {
        var dialogue = new Microsoft.Win32.OpenFolderDialog { Title = "Où mettre les fichiers convertis ?", InitialDirectory = _dossierSortie ?? "" };
        if (dialogue.ShowDialog(this) == true)
        {
            _dossierSortie = dialogue.FolderName;
            TexteDestination.Text = _dossierSortie;
            TexteDestination.ToolTip = _dossierSortie;
            foreach (var r in Enum.GetValues<Rubrique>()) Change(r);
        }
        else if (_dossierSortie is null)
        {
            ChoixACote.IsChecked = true;
        }
    }

    // --------------------------------------------------------- pied et sortie

    private void Ecrire(string ligne)
    {
        Journal.AppendText(ligne + Environment.NewLine);
        Journal.ScrollToEnd();
    }

    private void BasculerLeJournal(object sender, RoutedEventArgs e) =>
        Journal.Visibility = Journal.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void MontrerLeResultat(object sender, RoutedEventArgs e)
    {
        if (_dernierResultat is not { } chemin || !(File.Exists(chemin) || Directory.Exists(chemin))) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{chemin}\"") { UseShellExecute = false })?.Dispose();
        }
        catch (Win32Exception)
        {
            // L'explorateur n'a pas voulu s'ouvrir, le fichier reste là où il est.
        }
    }

    /// <summary>
    /// Fenêtre fermée en plein travail : la fermeture attend que l'outil en cours soit arrêté et le fichier à moitié fait
    /// retiré, puis la fenêtre se ferme d'elle-même.
    /// </summary>
    private void FermerProprement(object? sender, CancelEventArgs e)
    {
        if (_arret is null) return;
        e.Cancel = true;
        _fermerApres = true;
        TexteEtat.Text = "Arrêt avant fermeture…";
        _arret.Cancel();
    }
}
