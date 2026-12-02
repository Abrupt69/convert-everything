using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;

namespace ConvertEverything;

public partial class FenetrePrincipale : Window
{
    private readonly ObservableCollection<Element> _elements = new();
    private readonly Dictionary<Famille, string> _choix = Enum.GetValues<Famille>()
        .Where(f => f != Famille.Inconnue).ToDictionary(f => f, Formats.Defaut);
    private readonly Dictionary<Famille, (List<RadioButton> Touches, TextBlock Aide)> _lignes = new();
    private Travaux? _travaux;
    private bool _pret;
    private CancellationTokenSource? _arret;
    private object? _courant;
    private string? _dernierResultat;
    private bool _fermerApres;

    public FenetrePrincipale()
    {
        InitializeComponent();
        Liste.ItemsSource = _elements;
        _elements.CollectionChanged += (_, _) => Rafraichir();

        var version = typeof(FenetrePrincipale).Assembly.GetName().Version;
        TexteVersion.Text = version is null ? "" : $"v{version.Major}.{version.Minor}";

        // Des fichiers lâchés sur l'icône de l'exe (ou passés par « Ouvrir avec ») arrivent directement dans la liste.
        Ajouter(Environment.GetCommandLineArgs().Skip(1));

        Loaded += async (_, _) => await PreparerLesOutils();
        Rafraichir();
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
        if (ffmpeg is null) manque.Add("ffmpeg (images, vidéos, sons, sous-titres)");
        if (gs is null) manque.Add("Ghostscript (PDF)");
        if (septZip is null) manque.Add("7-Zip (archives)");
        Bandeau.Visibility = manque.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        TexteBandeau.Text = $"Introuvable sur ce poste : {string.Join(" et ", manque)}. Ces fichiers-là seront laissés de côté.";
        TexteEtat.Text = "Prêt";
        _pret = true;
        foreach (var f in _lignes.Keys) MontrerLAide(f);
        Rafraichir();
    }

    // ----------------------------------------------------------------- liste

    private void Ajouter(IEnumerable<string> chemins)
    {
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
                    foreach (var fichier in contenu) AjouterUnFichier(fichier);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Dossier illisible, il n'apporte rien.
                }
            }
            else if (File.Exists(chemin))
            {
                AjouterUnFichier(chemin);
            }
        }
    }

    private void AjouterUnFichier(string chemin)
    {
        if (_elements.Any(v => string.Equals(v.Chemin, chemin, StringComparison.OrdinalIgnoreCase))) return;
        var element = new Element(chemin);
        if (element.Famille != Famille.Inconnue) element.Vers = "→ " + _choix[element.Famille];
        _elements.Add(element);
    }

    private void ChoisirDesFichiers(object sender, RoutedEventArgs e)
    {
        var dialogue = new Microsoft.Win32.OpenFileDialog { Title = "Choisir des fichiers à convertir", Multiselect = true, Filter = "Tous les fichiers|*.*" };
        if (dialogue.ShowDialog(this) == true) Ajouter(dialogue.FileNames);
    }

    private void ViderLaListe(object sender, RoutedEventArgs e)
    {
        _elements.Clear();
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
        var vide = _elements.Count == 0;
        var libre = _arret is null;

        ZoneVide.Visibility = vide ? Visibility.Visible : Visibility.Collapsed;
        ZoneListe.Visibility = vide ? Visibility.Collapsed : Visibility.Visible;
        BoutonAjouter.IsEnabled = libre;
        BoutonVider.IsEnabled = libre && !vide;
        ConstruireLesLignes();

        var touches = _lignes.Values.SelectMany(l => l.Touches).Concat([ChoixGarder, ChoixRemplacer]);
        foreach (var touche in touches)
        {
            touche.IsEnabled = libre;
            touche.Opacity = libre ? 1 : 0.5;
        }

        BoutonLancer.Content = libre ? "_Convertir" : "A_rrêter";
        BoutonLancer.IsEnabled = !libre || (_pret && _elements.Any(v => !v.Fait));
    }

    // --------------------------------------------------- lignes de formats

    /// <summary>Une ligne « IMAGES EN », « VIDÉOS EN »… par famille présente dans la liste, dans un ordre fixe.</summary>
    private void ConstruireLesLignes()
    {
        var presentes = _elements.Select(v => v.Famille).Where(f => f != Famille.Inconnue).Distinct().Order().ToList();
        if (presentes.SequenceEqual(_lignes.Keys.Order())) return;
        LignesDeFormats.Children.Clear();
        _lignes.Clear();
        foreach (var f in presentes) LignesDeFormats.Children.Add(Ligne(f));
    }

    private Border Ligne(Famille f)
    {
        var grille = new Grid();
        grille.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        grille.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grille.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var etiquette = new TextBlock { Text = Formats.Titre(f), Style = (Style)FindResource("Etiquette"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 0, 0) };
        grille.Children.Add(etiquette);

        var pile = new StackPanel();
        Grid.SetColumn(pile, 2);
        var rangee = new StackPanel { Orientation = Orientation.Horizontal };
        var cibles = Formats.Cibles(f);
        var touches = new List<RadioButton>();
        for (var i = 0; i < cibles.Count; i++)
        {
            var c = cibles[i];
            bool premier = i == 0, dernier = i == cibles.Count - 1;
            var touche = new RadioButton
            {
                Style = (Style)FindResource("Touche"),
                GroupName = "Format" + f,
                Content = c.Code,
                Width = 70,
                ToolTip = c.Aide,
                // Marge négative d'un pixel pour que les contours se recouvrent au lieu de doubler.
                Margin = new Thickness(premier ? 0 : -1, 0, 0, 0),
                Tag = new CornerRadius(premier ? 2 : 0, dernier ? 2 : 0, dernier ? 2 : 0, premier ? 2 : 0),
                IsChecked = c.Code == _choix[f],
            };
            touche.Checked += (_, _) => Choisir(f, c.Code);
            rangee.Children.Add(touche);
            touches.Add(touche);
        }
        pile.Children.Add(rangee);
        var aide = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        pile.Children.Add(aide);
        grille.Children.Add(pile);

        _lignes[f] = (touches, aide);
        MontrerLAide(f);
        return new Border { Style = (Style)FindResource("Ligne"), Child = grille };
    }

    private void MontrerLAide(Famille f)
    {
        if (!_lignes.TryGetValue(f, out var ligne)) return;
        var c = Formats.Trouver(f, _choix[f]);
        var possible = _travaux?.SaitFaire(f, c) ?? true;
        ligne.Aide.Text = possible ? c.Aide : Travaux.Pourquoi(f);
        ligne.Aide.Foreground = possible ? Teintes.Douce : Teintes.Alerte;
    }

    /// <summary>
    /// Un autre format choisi pour une famille. Les fichiers déjà convertis de cette famille repassent « en attente » :
    /// on peut ainsi sortir la même photo en PNG, puis en WebP, sans la redéposer.
    /// </summary>
    private void Choisir(Famille f, string code)
    {
        _choix[f] = code;
        MontrerLAide(f);
        foreach (var v in _elements.Where(v => v.Famille == f))
        {
            v.Vers = "→ " + code;
            if (v.Fait && File.Exists(v.Chemin))
            {
                v.Fait = false;
                v.Marquer("en attente", Teintes.Douce);
            }
        }
        Rafraichir();
    }

    // ------------------------------------------------------------ conversion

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

        var lots = Regrouper(aFaire);
        var choix = new Dictionary<Famille, string>(_choix);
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
                    if (lot.Count > 1 || EnPdf(lot[0], choix))
                    {
                        var images = lot.Select(v => v.Chemin).ToList();
                        resultat = await _travaux.ImagesEnPdf(images, Formats.CibleDuPdf(images), avancer, arret.Token);
                    }
                    else
                    {
                        var v = lot[0];
                        resultat = await _travaux.Convertir(v.Chemin, v.Famille, Formats.Trouver(v.Famille, choix[v.Famille]), avancer, arret.Token);
                    }
                }
                catch (OperationCanceledException)
                {
                    foreach (var v in lot) v.Marquer("en attente", Teintes.Douce);
                    arrete = true;
                    break;
                }
                finally
                {
                    _courant = null;
                }

                foreach (var v in lot)
                {
                    switch (resultat.Issue)
                    {
                        case Issue.Converti:
                            v.Fait = true;
                            v.Sortie = resultat.Sortie;
                            v.Marquer("converti", Teintes.Reussite);
                            convertis++;
                            if (remplacer)
                            {
                                try
                                {
                                    Travaux.Corbeille(v.Chemin);
                                }
                                catch (Exception erreur) when (erreur is IOException or UnauthorizedAccessException or OperationCanceledException)
                                {
                                    Ecrire($"L'original n'a pas pu partir à la corbeille, il reste en place : {erreur.Message}");
                                }
                            }
                            break;
                        case Issue.DejaAuFormat:
                            v.Fait = true;
                            v.Marquer("déjà en " + choix[v.Famille], Teintes.Douce);
                            deja++;
                            break;
                        default:
                            v.Marquer("échec", Teintes.Alerte);
                            rates++;
                            break;
                    }
                }
                if (resultat.Issue == Issue.Converti) _dernierResultat = resultat.Sortie;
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
                0 => "Aucun fichier converti",
                1 => "1 fichier converti",
                _ => $"{convertis} fichiers convertis",
            };
            if (deja > 0) phrase += deja == 1 ? " · 1 déjà au bon format" : $" · {deja} déjà au bon format";
            if (remplacer && convertis > 0) phrase += " · originaux à la corbeille";
            TexteResultat.Text = phrase;
            BoutonMontrer.Visibility = _dernierResultat is null ? Visibility.Collapsed : Visibility.Visible;
            Resultat.Visibility = Visibility.Visible;
        }
        // Un échec s'explique dans le journal, il s'ouvre donc de lui-même.
        if (rates > 0) Journal.Visibility = Visibility.Visible;
    }

    private static bool EnPdf(Element v, Dictionary<Famille, string> choix) => v.Famille == Famille.Image && choix[Famille.Image] == "PDF";

    /// <summary>
    /// Un lot par fichier, sauf les images à mettre en PDF : celles d'un même dossier forment un seul lot, donc un seul PDF.
    /// </summary>
    private List<List<Element>> Regrouper(List<Element> aFaire)
    {
        var lots = new List<List<Element>>();
        var parDossier = new Dictionary<string, List<Element>>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in aFaire)
        {
            if (!EnPdf(v, _choix))
            {
                lots.Add([v]);
                continue;
            }
            var dossier = Path.GetDirectoryName(v.Chemin) ?? "";
            if (!parDossier.TryGetValue(dossier, out var lot))
            {
                lot = [];
                parDossier[dossier] = lot;
                lots.Add(lot);
            }
            lot.Add(v);
        }
        return lots;
    }

    /// <summary>Avance la barre. <paramref name="part"/> vaut -1 quand l'outil ne dit pas où il en est (Office, PDF).</summary>
    private void Avancer(List<Element> lot, int rang, int total, double part)
    {
        var inconnu = part < 0;
        foreach (var v in lot) v.Marquer(inconnu || part == 0 ? "en cours" : $"{part * 100:0} %", Teintes.Signal);
        var ensemble = (rang + Math.Max(0, part)) / total;
        Barre.IsIndeterminate = inconnu && total == 1;
        Barre.Value = ensemble * 100;
        var nom = lot.Count == 1 ? lot[0].Nom : $"{lot.Count} images en un PDF";
        TexteEtat.Text = total > 1 ? $"{rang + 1} / {total} · {nom}" : nom;
        BarreDesTaches.ProgressState = TaskbarItemProgressState.Normal;
        BarreDesTaches.ProgressValue = ensemble;
    }

    private void ChangerOriginaux(object sender, RoutedEventArgs e)
    {
        if (TexteOriginaux is null) return;   // pendant la construction de la fenêtre
        TexteOriginaux.Text = ChoixRemplacer.IsChecked == true
            ? "L'original part à la corbeille une fois converti"
            : "L'original reste où il est";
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
