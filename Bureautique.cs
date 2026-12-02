using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ConvertEverything;

/// <summary>
/// Word, Excel et PowerPoint, pilotés en coulisse (sans fenêtre) quand ils sont installés : ce sont eux qui lisent le mieux
/// leurs propres fichiers. Aucune référence à Office à la compilation : l'appli se lance aussi sur un PC sans Office,
/// ces conversions y sont simplement indisponibles.
/// Les macros des documents ouverts sont désactivées, et un document protégé par mot de passe échoue au lieu d'en demander un.
/// </summary>
public static class Bureautique
{
    public static bool Word { get; } = Type.GetTypeFromProgID("Word.Application") is not null;
    public static bool Excel { get; } = Type.GetTypeFromProgID("Excel.Application") is not null;
    public static bool PowerPoint { get; } = Type.GetTypeFromProgID("PowerPoint.Application") is not null;

    private const int MacrosInterdites = 3;           // msoAutomationSecurityForceDisable
    private const string MotDePasseBidon = "aucun";   // ignoré par un document sans mot de passe

    /// <summary>Office veut un fil « STA », comme une fenêtre. Rend faux (et le note au journal) si Office a refusé.</summary>
    public static Task<bool> Executer(Action travail, Action<string> journal, CancellationToken jeton)
    {
        var fini = new TaskCompletionSource<bool>();
        var fil = new Thread(() =>
        {
            try
            {
                travail();
                fini.SetResult(true);
            }
            catch (Exception e) when (e is COMException or InvalidCastException or IOException
                                           or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or TargetInvocationException)
            {
                var cause = e is TargetInvocationException { InnerException: { } i } ? i : e;
                journal($"Office n'a pas pu convertir ce fichier : {cause.Message.Trim()}");
                fini.SetResult(false);
            }
            finally
            {
                // Office ne se ferme vraiment qu'une fois tous ses objets relâchés.
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        });
        fil.SetApartmentState(ApartmentState.STA);
        fil.IsBackground = true;
        fil.Start();
        return fini.Task.WaitAsync(jeton);
    }

    private static dynamic Ouvrir(string programme) => Activator.CreateInstance(Type.GetTypeFromProgID(programme)!)!;

    // -------------------------------------------------------------- Word

    /// <summary>Codes de format de Word (WdSaveFormat).</summary>
    private static int FormatWord(string code) => code switch
    {
        "PDF" => 17,
        "DOCX" or "WORD" => 16,
        "ODT" => 23,
        "RTF" => 6,
        "TXT" => 2,
        _ => throw new ArgumentException($"Format de texte inconnu : {code}"),
    };

    public static void Texte(string source, string sortie, Format f) => AvecWord(source, doc =>
    {
        if (f.Code == "TXT") doc.SaveAs2(FileName: sortie, FileFormat: 2, Encoding: 65001);   // texte en UTF-8
        else doc.SaveAs2(FileName: sortie, FileFormat: FormatWord(f.Code));
    });

    private static void AvecWord(string source, Action<dynamic> faire)
    {
        var word = Ouvrir("Word.Application");
        dynamic? doc = null;
        try
        {
            word.Visible = false;
            word.DisplayAlerts = 0;                  // wdAlertsNone
            word.AutomationSecurity = MacrosInterdites;
            doc = word.Documents.Open(FileName: source, ConfirmConversions: false, ReadOnly: true, AddToRecentFiles: false,
                                      PasswordDocument: MotDePasseBidon, Visible: false);
            faire(doc);
        }
        finally
        {
            if (doc is not null) doc.Close(SaveChanges: 0);
            // Ne fermer Word que s'il ne sert à rien d'autre (un Word déjà ouvert par l'utilisateur garde ses documents).
            if (word.Documents.Count == 0) word.Quit(SaveChanges: 0);
            Marshal.FinalReleaseComObject(word);
        }
    }

    // ------------------------------------------------------------- Excel

    public static void Tableur(string source, string sortie, Format f)
    {
        var excel = Ouvrir("Excel.Application");
        dynamic? classeur = null;
        try
        {
            excel.Visible = false;
            excel.DisplayAlerts = false;
            excel.ScreenUpdating = false;
            excel.AutomationSecurity = MacrosInterdites;
            // « Local » : le CSV suit les réglages de Windows, en France le point-virgule et la virgule décimale.
            classeur = excel.Workbooks.Open(Filename: source, UpdateLinks: 0, ReadOnly: true, Password: MotDePasseBidon,
                                            AddToMru: false, Local: true);
            switch (f.Code)
            {
                case "PDF": classeur.ExportAsFixedFormat(Type: 0, Filename: sortie); break;
                case "XLSX": classeur.SaveAs(Filename: sortie, FileFormat: 51); break;
                case "ODS": classeur.SaveAs(Filename: sortie, FileFormat: 60); break;
                case "CSV": classeur.SaveAs(Filename: sortie, FileFormat: 62, Local: true); break;   // xlCSVUTF8
                default: throw new ArgumentException($"Format de tableur inconnu : {f.Code}");
            }
        }
        finally
        {
            if (classeur is not null) classeur.Close(SaveChanges: false);
            if (excel.Workbooks.Count == 0) excel.Quit();
            Marshal.FinalReleaseComObject(excel);
        }
    }

    // -------------------------------------------------------- PowerPoint

    public static void Diapo(string source, string sortie, Format f) => AvecPowerPoint(source, presentation =>
    {
        var code = f.Code switch
        {
            "PDF" => 32,
            "PPTX" => 24,
            "ODP" => 35,
            _ => throw new ArgumentException($"Format de présentation inconnu : {f.Code}"),
        };
        presentation.SaveAs(FileName: sortie, FileFormat: code);
    });

    /// <summary>Une image par diapositive, en 1920 px de large : « diapo-001.jpg »…</summary>
    public static void DiaposEnImages(string source, string dossier, Format f) => AvecPowerPoint(source, presentation =>
    {
        double largeur = presentation.PageSetup.SlideWidth, hauteur = presentation.PageSetup.SlideHeight;
        var h = (int)Math.Round(1920 * hauteur / largeur);
        int nombre = presentation.Slides.Count;
        for (var i = 1; i <= nombre; i++)
        {
            var diapo = presentation.Slides.Item(i);
            diapo.Export(Path.Combine(dossier, $"diapo-{i:000}{f.Extension}"), f.Code == "PNG" ? "PNG" : "JPG", 1920, h);
        }
    });

    private static void AvecPowerPoint(string source, Action<dynamic> faire)
    {
        var powerpoint = Ouvrir("PowerPoint.Application");
        dynamic? presentation = null;
        try
        {
            powerpoint.DisplayAlerts = 1;            // ppAlertsNone
            powerpoint.AutomationSecurity = MacrosInterdites;
            // PowerPoint n'a qu'une seule fenêtre pour tout le monde : la présentation s'ouvre sans fenêtre, en lecture seule.
            presentation = powerpoint.Presentations.Open(FileName: source, ReadOnly: -1, Untitled: 0, WithWindow: 0);
            faire(presentation);
        }
        finally
        {
            if (presentation is not null) presentation.Close();
            if (powerpoint.Presentations.Count == 0) powerpoint.Quit();
            Marshal.FinalReleaseComObject(powerpoint);
        }
    }
}
