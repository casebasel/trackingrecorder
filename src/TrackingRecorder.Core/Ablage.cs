using System.Text.Json;

namespace TrackingRecorder.Core;

/// <summary>
/// Ablage der Studio-Takes im Projekt (Grundbild, Marlon 04.12.2026, stage-system ENTSCHEIDUNGEN 6412e64):
/// &lt;Abo-Pfad aus syncomat status.json&gt;\02_ASSETS\TRACKING\&lt;Drehordner&gt;\. Geschrieben wird nur in die lokale
/// Arbeitskopie, syncomat überträgt. Den Projektordner legt die App nie an; ist das Projekt auf diesem Rechner nicht
/// abonniert, wartet der Auftrag. Drehordner = Drehordner desselben Tages auf der Footage-Ablage (F:, Merkdatei des
/// Ingest), sonst &lt;JJJJ-MM-TT&gt;_STUDIO. Erst lokal aufnehmen, dann über *.tmp kopieren, nie überschreiben (_2, _3 …).
/// Bis 03.12.2026 ging Tracking nach &lt;Footage&gt;\&lt;PROJEKT&gt;\&lt;Drehordner&gt;\08_TRACKING (umgezogen vom Wächter).
/// </summary>
public static class Ablage
{
    public const string Merkdatei = ".stage-ingest-ablage.json";
    /// <summary>Ziel im Projekt, relativ zum Abo (Schreibweise von syncomat, „/“).</summary>
    public const string ImProjekt = "02_ASSETS/TRACKING";
    public const string Studio = "STUDIO";

    /// <summary>Weitere Orte der Footage-Ablage (nur gelesen: Name des Drehordners).</summary>
    public static readonly string[] Unc = { @"\\TRUENAS\Footage", @"\\TRUENAS\Footage\ingest" };

    /// <summary>Sucht die Ablage des Ingest: Laufwerke A–Z bis zwei Ebenen tief (wie das Unreal-Plugin der Stage), dann UNC.</summary>
    public static string? Finden()
    {
        static bool Hat(string p) { try { return File.Exists(Path.Combine(p, Merkdatei)); } catch { return false; } }
        static IEnumerable<string> Kinder(string p)
        {
            try
            {
                return Directory.GetDirectories(p).Where(d =>
                {
                    var n = Path.GetFileName(d);
                    return !n.StartsWith('$') && !n.StartsWith('.');
                });
            }
            catch { return Array.Empty<string>(); }
        }

        if (OperatingSystem.IsWindows())
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                string root;
                try { if (!drive.IsReady) continue; root = drive.RootDirectory.FullName; } catch { continue; }
                if (Hat(root)) return root;
                foreach (var e1 in Kinder(root))
                {
                    if (Hat(e1)) return e1;
                    foreach (var e2 in Kinder(e1)) if (Hat(e2)) return e2;
                }
            }
        }
        return Unc.FirstOrDefault(Hat);
    }

    /// <summary>
    /// Name des Drehordners für Projekt und Aufnahmetag: zuerst ein schon vorhandener Tagesordner in
    /// <paramref name="trackingImAbo"/> (damit ein Tag nie zwei Ordner bekommt), dann der Drehordner desselben Tages auf der
    /// Footage-Ablage, sonst &lt;JJJJ-MM-TT&gt;_STUDIO. Legt nichts an.
    /// </summary>
    public static string Drehordner(string? footage, string projektKurz, DateTime tag, string? trackingImAbo = null)
    {
        string prefix = tag.ToString("yyyy-MM-dd") + "_";
        return Tagesordner(trackingImAbo, prefix)
               ?? (footage is null ? null : Tagesordner(Path.Combine(footage, Ordnername(projektKurz)), prefix))
               ?? prefix + Studio;
    }

    /// <summary>Vorhandener Ordner &lt;prefix&gt;*: bei mehreren der _STUDIO, sonst keiner (nicht raten).</summary>
    static string? Tagesordner(string? eltern, string prefix)
    {
        try
        {
            if (eltern is null || !Directory.Exists(eltern)) return null;
            var t = Directory.GetDirectories(eltern).Select(Path.GetFileName).Where(n => n!.StartsWith(prefix)).ToList();
            return t.FirstOrDefault(n => n!.Equals(prefix + Studio, StringComparison.OrdinalIgnoreCase)) ?? (t.Count == 1 ? t[0] : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Zielordner im Abo: &lt;abo&gt;\02_ASSETS\TRACKING\&lt;drehordner&gt;.</summary>
    public static string ZielImAbo(string aboPfad, string drehordner) =>
        Path.Combine(new[] { aboPfad }.Concat(ImProjekt.Split('/')).Append(drehordner).ToArray());

    /// <summary>
    /// Prüft vor dem Take, ob die Ablage fürs Projekt bereit ist (Regeln von syncomat). Geprüft wird der Ordner
    /// 02_ASSETS/TRACKING; ein Teil-Abo nur einzelner Drehordner prüft erst der Auftrag mit dem echten Namen.
    /// <paramref name="zuletztAbgelegtUtc"/>: Zeit der letzten Ablage, für „wartet aufs NAS“.
    /// </summary>
    public static (bool Ok, string Text) Pruefen(string projektKurz, string statusPfad, DateTimeOffset jetzt, DateTime? zuletztAbgelegtUtc = null)
    {
        var st = Syncomat.Lesen(statusPfad);
        var abo = st is null ? null : Syncomat.AboFuer(st.Abos, projektKurz);
        string rel = ImProjekt;
        if (abo is not null && abo.Auswahl.Any(w => w.Replace('\\', '/').Trim('/').StartsWith(ImProjekt + "/", StringComparison.Ordinal)))
            rel = abo.Auswahl.First(w => w.Replace('\\', '/').Trim('/').StartsWith(ImProjekt + "/", StringComparison.Ordinal));
        string? grund = Syncomat.Hindernis(st, abo, projektKurz, rel, jetzt);
        if (grund is not null) return (false, grund + " – Takes bleiben lokal");
        string text = $"bereit · {abo!.Pfad}";
        if (zuletztAbgelegtUtc is { } z && !Syncomat.AufDemNas(abo, z)) text += " · wartet aufs NAS";
        return (true, text);
    }

    /// <summary>
    /// Kopiert die Dateien eines Takes (gleicher Stamm, verschiedene Endungen) unter neuem Stamm nach <paramref name="ziel"/>.
    /// Nie überschreiben: belegt ein Name schon eine Datei, bekommt der ganze Take _2, _3 … Gibt den benutzten Stamm zurück.
    /// </summary>
    public static string Kopieren(IReadOnlyList<string> dateien, string ziel, string stamm)
    {
        Directory.CreateDirectory(ziel);
        string Name(int n) => n == 1 ? stamm : $"{stamm}_{n}";
        int nr = 1;
        while (dateien.Any(d => File.Exists(Path.Combine(ziel, Name(nr) + Endung(d))))) nr++;
        foreach (var d in dateien)
        {
            string dest = Path.Combine(ziel, Name(nr) + Endung(d));
            string tmp = dest + ".tmp";          // *.tmp ignoriert syncomat, bis die Datei vollständig ist
            File.Copy(d, tmp, overwrite: true);   // erst vollständig kopieren, dann umbenennen
            File.Move(tmp, dest, overwrite: false);
        }
        return Name(nr);
    }

    /// <summary>„.raw.txt" bleibt eine Endung.</summary>
    static string Endung(string pfad)
    {
        string n = Path.GetFileName(pfad);
        return n.EndsWith(".raw.txt", StringComparison.OrdinalIgnoreCase) ? ".raw.txt" : Path.GetExtension(n);
    }

    /// <summary>Ordnername wie der Ingest: verbotene Zeichen → „_", keine Punkte/Leerzeichen am Ende.</summary>
    public static string Ordnername(string s)
    {
        var bad = "<>:\"/\\|?*".ToHashSet();
        var t = new string(s.Select(c => bad.Contains(c) || c < 32 ? '_' : c).ToArray());
        return System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ").TrimEnd('.', ' ').Trim();
    }

    /// <summary>
    /// Dateistamm nach Systemkarte: &lt;klappeDatei&gt;_T&lt;NN&gt;_&lt;studio_take.id&gt;. Die Stage liefert
    /// <paramref name="klappeDatei"/> in `sitzung` (c587cea; Set-Motion oder Ersatz nach demselben Muster) — sie wird
    /// UNVERÄNDERT übernommen, damit Kamerabahn und Mocap denselben Stamm haben (MySens cfc945b). Nur wenn das Feld fehlt
    /// (ältere Stage) oder kein Dateiname sein kann (Pfadzeichen), bereinigen wir selbst nach dem Set-Motion-Muster:
    /// erlaubt A–Z a–z 0–9 . _ -, alles andere „-“ (wie die Stage).
    /// </summary>
    public static string Stamm(string? slate, int nummer, string takeId, string? klappeDatei = null)
    {
        string s = KlappeDateiGueltig(klappeDatei) ? klappeDatei!
                 : Sicher(!string.IsNullOrWhiteSpace(klappeDatei) ? klappeDatei! : string.IsNullOrWhiteSpace(slate) ? "Take" : slate);
        return $"{s}_T{nummer:00}_{takeId}";
    }

    static string Sicher(string s) =>
        new string(s.Trim().Select(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-' ? c : '-').ToArray());

    /// <summary>Nur eine Notbremse: unverändert, solange es als Dateiname taugt (kein Pfadzeichen, nicht leer).</summary>
    static bool KlappeDateiGueltig(string? k) =>
        !string.IsNullOrWhiteSpace(k) && k.IndexOfAny("/\\:*?\"<>|".ToCharArray()) < 0 && k.All(c => c >= 32);
}

/// <summary>Takes, die noch ins Projekt-Abo müssen (z. B. weil es hier nicht abonniert ist). Liegt als JSON neben den
/// Einstellungen. Ein Auftrag scheitert nie endgültig: er wartet mit Grund in <c>Fehler</c> und wird jede Minute neu versucht.</summary>
public sealed class AblageAuftraege
{
    public sealed record Auftrag(string Csv, string Projekt, DateTime Tag, string Stamm, string? AbgelegtIn = null, string? Fehler = null);

    readonly string _pfad;
    public List<Auftrag> Offen { get; private set; } = new();

    public AblageAuftraege(string pfad)
    {
        _pfad = pfad;
        try { if (File.Exists(pfad)) Offen = JsonSerializer.Deserialize<List<Auftrag>>(File.ReadAllText(pfad)) ?? new(); }
        catch { Offen = new(); }
    }

    readonly object _lock = new();

    public void Add(Auftrag a) { lock (_lock) { Offen.Add(a); Save(); } }

    /// <summary>Versucht alle offenen Aufträge; gibt die erledigten zurück.</summary>
    public List<Auftrag> Abarbeiten(string? statusPfad = null, string? footage = null, bool footageSuchen = true, DateTimeOffset? jetzt = null)
    {
        var fertig = new List<Auftrag>();
        lock (_lock) { if (Offen.Count == 0) return fertig; }
        var st = Syncomat.Lesen(statusPfad ?? Syncomat.StandardPfad);
        footage ??= footageSuchen ? Ablage.Finden() : null;   // nur für den Namen des Drehordners
        var now = jetzt ?? DateTimeOffset.UtcNow;
        lock (_lock)
        {
            foreach (var a in Offen.ToList())
            {
                try
                {
                    var dateien = new[] { a.Csv, Path.ChangeExtension(a.Csv, ".raw.txt"), Path.ChangeExtension(a.Csv, ".json") }
                        .Where(File.Exists).ToList();
                    if (dateien.Count == 0) { Offen.Remove(a); continue; }
                    var abo = st is null ? null : Syncomat.AboFuer(st.Abos, a.Projekt);
                    string dreh = Ablage.Drehordner(footage, a.Projekt, a.Tag,
                        abo is null ? null : Path.GetDirectoryName(Ablage.ZielImAbo(abo.Pfad, "x")));
                    string? grund = Syncomat.Hindernis(st, abo, a.Projekt, Ablage.ImProjekt + "/" + dreh, now);
                    if (grund is not null) { Ersetzen(a, a with { Fehler = grund + " – wartet" }); continue; }
                    string ziel = Ablage.ZielImAbo(abo!.Pfad, dreh);
                    string stamm = Ablage.Kopieren(dateien, ziel, a.Stamm);
                    Offen.Remove(a);
                    fertig.Add(a with { AbgelegtIn = Path.Combine(ziel, stamm), Fehler = null });
                }
                catch (Exception ex) { Ersetzen(a, a with { Fehler = ex.Message }); }
            }
            Save();
        }
        return fertig;
    }

    void Ersetzen(Auftrag alt, Auftrag neu) { int i = Offen.IndexOf(alt); if (i >= 0) Offen[i] = neu; }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_pfad)!);
            File.WriteAllText(_pfad, JsonSerializer.Serialize(Offen, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
