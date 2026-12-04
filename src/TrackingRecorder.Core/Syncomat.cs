using System.Globalization;
using System.Text.Json;

namespace TrackingRecorder.Core;

/// <summary>Ein Abo (lokale Arbeitskopie eines Projekts) laut syncomat <c>status.json</c>.</summary>
public sealed record SyncomatAbo(string FolderId, string? Kurzname, string Pfad, IReadOnlyList<string> Auswahl,
                                 string Zustand = "unknown", bool NasVerbunden = false, DateTimeOffset? StandVom = null);

/// <summary>Inhalt der Statusdatei; <see cref="Geschrieben"/> = letzter Herzschlag von syncomat (UTC).</summary>
public sealed record SyncomatStatus(DateTimeOffset? Geschrieben, IReadOnlyList<SyncomatAbo> Abos)
{
    /// <summary>syncomat schreibt mindestens alle 10 s; älter als 60 s = läuft nicht → nicht schreiben.</summary>
    public bool Frisch(DateTimeOffset jetzt) => Geschrieben is { } g && jetzt - g < TimeSpan.FromSeconds(60);
}

/// <summary>
/// Liest die Statusdatei von syncomat (schema 1, syncomat docs/STATUS-JSON.md, Commit 46df1d0):
/// <c>%LOCALAPPDATA%\ch.ca-se.syncomat\status.json</c>, nur lesen. Schreiben ins Projekt nur, wenn (1) „geschrieben“
/// jünger als 60 s, (2) Abo des Projekts vorhanden, (3) Zielordner in der Auswahl ([] = ganzes Projekt; Eintrag a:
/// Ziel == a oder beginnt mit a + "/", NFC, Gross/Klein genau), (4) Zustand weder error noch paused.
/// Der lokale Ort ist immer <c>abos[].path</c>, nie zusammengesetzt.
/// </summary>
public static class Syncomat
{
    public static string StandardPfad => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ch.ca-se.syncomat", "status.json");

    /// <summary>null, wenn die Datei fehlt oder nicht lesbar ist (syncomat nicht installiert).</summary>
    public static SyncomatStatus? Lesen(string pfad)
    {
        try
        {
            if (!File.Exists(pfad)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(pfad));
            var root = doc.RootElement;
            var liste = new List<SyncomatAbo>();
            if (root.TryGetProperty("abos", out var abos) && abos.ValueKind == JsonValueKind.Array)
                foreach (var a in abos.EnumerateArray())
                {
                    string? path = Str(a, "path");
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    var auswahl = a.TryGetProperty("auswahl", out var w) && w.ValueKind == JsonValueKind.Array
                        ? w.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                        : new List<string>();
                    liste.Add(new SyncomatAbo(Str(a, "folder_id") ?? "", Str(a, "kurzname"), path, auswahl,
                        Str(a, "zustand") ?? "unknown",
                        a.TryGetProperty("nas_verbunden", out var nv) && nv.ValueKind == JsonValueKind.True,
                        Zeit(Str(a, "stand_vom"))));
                }
            return new SyncomatStatus(Zeit(Str(root, "geschrieben")), liste);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Das Abo des Projekts. Die Stage liefert nur den Kurznamen; der ist im Abo als „kurzname“ (gross wie in
    /// der folder_id) und steckt klein in der folder_id („dz-projekt-&lt;kn&gt;-&lt;zahl&gt;“, Zähler kann nach Löschen wechseln).
    /// Ersatz über die folder_id nur exakt (Kurznamen dürfen „-“ enthalten; syncomat 04.12.). Der Ordner muss existieren.</summary>
    public static SyncomatAbo? AboFuer(IEnumerable<SyncomatAbo> abos, string projektKurz)
    {
        var liste = abos.Where(a => Directory.Exists(a.Pfad)).ToList();
        return liste.FirstOrDefault(a => string.Equals(a.Kurzname, projektKurz, StringComparison.OrdinalIgnoreCase))
               ?? liste.FirstOrDefault(a => a.Kurzname is null && System.Text.RegularExpressions.Regex.IsMatch(a.FolderId,
                      "^dz-projekt-" + System.Text.RegularExpressions.Regex.Escape(projektKurz.ToLowerInvariant()) + "-[0-9]+$"));
    }

    /// <summary>Gleicht syncomat <paramref name="relPfad"/> („02_ASSETS/TRACKING/…“) ab?</summary>
    public static bool Abgedeckt(IReadOnlyList<string> auswahl, string relPfad)
    {
        if (auswahl.Count == 0) return true;
        string r = Norm(relPfad);
        return auswahl.Select(Norm).Any(w => w.Length > 0 && (r == w || r.StartsWith(w + "/", StringComparison.Ordinal)));
    }

    /// <summary>Darf geschrieben werden? null = ja, sonst der Grund (für die Anzeige).</summary>
    public static string? Hindernis(SyncomatStatus? st, SyncomatAbo? abo, string projektKurz, string relPfad, DateTimeOffset jetzt)
    {
        if (st is null) return "syncomat-Status fehlt (syncomat installiert?)";
        if (!st.Frisch(jetzt)) return "syncomat läuft nicht";
        if (abo is null) return $"Projekt {projektKurz} nicht abonniert";
        if (abo.Zustand is "error" or "paused") return $"Abo {projektKurz} {(abo.Zustand == "paused" ? "pausiert" : "mit Fehler")}";
        if (!Abgedeckt(abo.Auswahl, relPfad)) return $"{relPfad} nicht in der Auswahl von {projektKurz}";
        return null;
    }

    /// <summary>Angekommen auf dem NAS: Hub verbunden und stand_vom jünger als die Datei.</summary>
    public static bool AufDemNas(SyncomatAbo abo, DateTime dateiUtc) =>
        abo.NasVerbunden && abo.StandVom is { } s && s.UtcDateTime > dateiUtc;

    static string Norm(string p) => p.Replace('\\', '/').Trim('/').Normalize(System.Text.NormalizationForm.FormC);

    static DateTimeOffset? Zeit(string? s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
