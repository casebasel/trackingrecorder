using TrackingRecorder.Core;

namespace TrackingRecorder.Tests;

public class AblageTests
{
    static string Tmp() { var d = Path.Combine(Path.GetTempPath(), "tr-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }

    [Fact]
    public void StammNachSystemkarte() =>
        Assert.Equal("STUDIO-06_T03_01M5ADCN", Ablage.Stamm("STUDIO-06", 3, "01M5ADCN"));

    [Fact]
    public void StammOhneSonderzeichen() =>
        Assert.Equal("Sz-12-a_T01_X", Ablage.Stamm("Sz 12/a", 1, "X"));   // nur ohne klappeDatei: Set-Motion-Muster

    [Fact]
    public void StammNimmtKlappeDateiUnveraendert()
    {
        Assert.Equal("12-2_T03_X", Ablage.Stamm("12/2", 3, "X", "12-2"));
        Assert.Equal("1A-B_T01_X", Ablage.Stamm("1A-B", 1, "X", "1A-B"));
        Assert.Equal("Sz 12.a_T01_X", Ablage.Stamm("x", 1, "X", "Sz 12.a"));  // unverändert, auch mit Leerzeichen
        Assert.Equal("12-2_T03_X", Ablage.Stamm("12/2", 3, "X"));            // Feld fehlt: nie „/“, wie die Stage „-“
        Assert.Equal("12-2_T03_X", Ablage.Stamm("STUDIO", 3, "X", "12/2"));  // Pfadzeichen: Notbremse
        Assert.Equal("12-2_T03_X", Ablage.Stamm("12/2", 3, "X", " "));
    }

    static readonly DateTimeOffset Jetzt = new(2026, 12, 4, 20, 15, 10, TimeSpan.Zero);

    static string Status(string dir, string geschrieben, params string[] abos)
    {
        var p = Path.Combine(dir, "status.json");
        File.WriteAllText(p, $$"""{"schema":1,"geschrieben":"{{geschrieben}}","abos":[{{string.Join(",", abos)}}]}""");
        return p;
    }

    static string Abo(string pfad, string kurz, string auswahl = "", string zustand = "idle", string? standVom = null) =>
        $$"""{"folder_id":"dz-projekt-{{kurz.ToLowerInvariant()}}-1","kurzname":"{{kurz}}","path":{{System.Text.Json.JsonSerializer.Serialize(pfad)}},"zustand":"{{zustand}}","auswahl":[{{auswahl}}],"nas_verbunden":true,"stand_vom":{{(standVom is null ? "null" : $"\"{standVom}\"")}}}""";

    [Fact]
    public void DrehordnerVonFootageSonstStudio()
    {
        var footage = Tmp();
        Directory.CreateDirectory(Path.Combine(footage, "VKH", "2026-11-10_SCHWOERSTADT"));
        Directory.CreateDirectory(Path.Combine(footage, "VKH", "2026-11-09_STUDIO"));
        Assert.Equal("2026-11-10_SCHWOERSTADT", Ablage.Drehordner(footage, "VKH", new DateTime(2026, 11, 10)));
        Assert.Equal("2026-11-11_STUDIO", Ablage.Drehordner(footage, "VKH", new DateTime(2026, 11, 11)));
        Assert.Equal("2026-11-11_STUDIO", Ablage.Drehordner(null, "VKH", new DateTime(2026, 11, 11)));
    }

    [Fact]
    public void DrehordnerImAboGehtVor()
    {
        var footage = Tmp(); var tracking = Tmp();
        Directory.CreateDirectory(Path.Combine(footage, "VKH", "2026-11-10_SCHWOERSTADT"));
        Directory.CreateDirectory(Path.Combine(tracking, "2026-11-10_STUDIO"));
        Assert.Equal("2026-11-10_STUDIO", Ablage.Drehordner(footage, "VKH", new DateTime(2026, 11, 10), tracking));
    }

    [Fact]
    public void AuswahlNachSyncomatRegel()
    {
        Assert.True(Syncomat.Abgedeckt(Array.Empty<string>(), "02_ASSETS/TRACKING/2026-12-04_STUDIO"));
        Assert.True(Syncomat.Abgedeckt(new[] { "02_ASSETS/TRACKING" }, "02_ASSETS/TRACKING/2026-12-04_STUDIO"));
        Assert.True(Syncomat.Abgedeckt(new[] { "02_ASSETS" }, "02_ASSETS/TRACKING"));
        Assert.False(Syncomat.Abgedeckt(new[] { "02_ASSETS/TRACK" }, "02_ASSETS/TRACKING"));
        Assert.False(Syncomat.Abgedeckt(new[] { "03_UNREAL" }, "02_ASSETS/TRACKING"));
        Assert.False(Syncomat.Abgedeckt(new[] { "02_assets" }, "02_ASSETS/TRACKING"));   // Gross/Klein genau
    }

    [Fact]
    public void PruefenMeldetFehlendesAboUndAlterStatus()
    {
        var dir = Tmp(); var abo = Tmp();
        var st = Status(dir, "2026-12-04T20:15:03Z", Abo(abo, "VKH"));
        Assert.Equal((true, $"bereit · {abo}"), Ablage.Pruefen("VKH", st, Jetzt));
        Assert.Equal((true, $"bereit · {abo}"), Ablage.Pruefen("vkh", st, Jetzt));
        Assert.Equal((false, "Projekt ABC nicht abonniert – Takes bleiben lokal"), Ablage.Pruefen("ABC", st, Jetzt));
        Assert.False(Ablage.Pruefen("VKH", st, Jetzt.AddSeconds(70)).Ok);                     // syncomat läuft nicht
        Assert.False(Ablage.Pruefen("VKH", Path.Combine(dir, "fehlt.json"), Jetzt).Ok);
        Assert.False(Ablage.Pruefen("VKH", Status(dir, "2026-12-04T20:15:03Z", Abo(abo, "VKH", "\"03_UNREAL\"")), Jetzt).Ok);
        Assert.False(Ablage.Pruefen("VKH", Status(dir, "2026-12-04T20:15:03Z", Abo(abo, "VKH", zustand: "paused")), Jetzt).Ok);
        Assert.True(Ablage.Pruefen("VKH", Status(dir, "2026-12-04T20:15:03Z", Abo(abo, "VKH", "\"02_ASSETS/TRACKING\"")), Jetzt).Ok);
    }

    [Fact]
    public void AboUeberFolderIdNurExakt()
    {
        var a = Tmp(); var b = Tmp();
        var abos = new[] { new SyncomatAbo("dz-projekt-a-b-1", null, a, Array.Empty<string>()),
                           new SyncomatAbo("dz-projekt-a-2", null, b, Array.Empty<string>()) };
        Assert.Equal(b, Syncomat.AboFuer(abos, "A")!.Pfad);
        Assert.Equal(a, Syncomat.AboFuer(abos, "A-B")!.Pfad);
        Assert.Null(Syncomat.AboFuer(abos, "B"));
    }

    [Fact]
    public void WartetAufsNasBisStandVom()
    {
        var dir = Tmp(); var abo = Tmp();
        var st = Status(dir, "2026-12-04T20:15:03Z", Abo(abo, "VKH", standVom: "2026-12-04T20:10:00Z"));
        Assert.EndsWith("wartet aufs NAS", Ablage.Pruefen("VKH", st, Jetzt, new DateTime(2026, 12, 4, 20, 12, 0, DateTimeKind.Utc)).Text);
        Assert.Equal($"bereit · {abo}", Ablage.Pruefen("VKH", st, Jetzt, new DateTime(2026, 12, 4, 20, 5, 0, DateTimeKind.Utc)).Text);
    }

    [Fact]
    public void AuftragWartetOhneAboUndLegtDannInsProjekt()
    {
        var dir = Tmp(); var lokal = Tmp(); var abo = Tmp(); var footage = Tmp();
        Directory.CreateDirectory(Path.Combine(footage, "VKH", "2026-12-04_SCHWOERSTADT"));
        var csv = Path.Combine(lokal, "Take_2026.csv"); File.WriteAllText(csv, "a");
        File.WriteAllText(Path.ChangeExtension(csv, ".json"), "{}");
        var auftraege = new AblageAuftraege(Path.Combine(dir, "offen.json"));
        auftraege.Add(new AblageAuftraege.Auftrag(csv, "VKH", new DateTime(2026, 12, 4, 14, 0, 0), "STUDIO-02_T01_X"));

        var st = Status(dir, "2026-12-04T20:15:03Z", Abo(Tmp(), "ANDERES"));
        Assert.Empty(auftraege.Abarbeiten(st, footage, jetzt: Jetzt));
        Assert.Contains("nicht abonniert", auftraege.Offen.Single().Fehler);
        Assert.False(Directory.Exists(Path.Combine(abo, "02_ASSETS")));

        st = Status(dir, "2026-12-04T20:15:03Z", Abo(abo, "VKH"));
        var fertig = auftraege.Abarbeiten(st, footage, jetzt: Jetzt);
        var ziel = Path.Combine(abo, "02_ASSETS", "TRACKING", "2026-12-04_SCHWOERSTADT");
        Assert.Equal(Path.Combine(ziel, "STUDIO-02_T01_X"), fertig.Single().AbgelegtIn);
        Assert.True(File.Exists(Path.Combine(ziel, "STUDIO-02_T01_X.csv")));
        Assert.True(File.Exists(Path.Combine(ziel, "STUDIO-02_T01_X.json")));
        Assert.Empty(auftraege.Offen);
        Assert.Empty(Directory.GetFiles(ziel, "*.tmp"));
    }

    [Fact]
    public void ProjektordnerWirdNieAngelegt()
    {
        var dir = Tmp(); var lokal = Tmp();
        var fehlt = Path.Combine(Tmp(), "VKH");   // Abo in status.json, aber Ordner fehlt
        var csv = Path.Combine(lokal, "t.csv"); File.WriteAllText(csv, "a");
        var auftraege = new AblageAuftraege(Path.Combine(dir, "offen.json"));
        auftraege.Add(new AblageAuftraege.Auftrag(csv, "VKH", new DateTime(2026, 12, 4), "T"));
        Assert.Empty(auftraege.Abarbeiten(Status(dir, "2026-12-04T20:15:03Z", Abo(fehlt, "VKH")), footageSuchen: false, jetzt: Jetzt));
        Assert.False(Directory.Exists(fehlt));
    }

    [Fact]
    public void KopierenUeberschreibtNie()
    {
        var quelle = Tmp(); var ziel = Tmp();
        var csv = Path.Combine(quelle, "a.csv"); File.WriteAllText(csv, "1");
        var raw = Path.Combine(quelle, "a.raw.txt"); File.WriteAllText(raw, "r");
        Assert.Equal("T", Ablage.Kopieren(new[] { csv, raw }, ziel, "T"));
        File.WriteAllText(csv, "2");
        Assert.Equal("T_2", Ablage.Kopieren(new[] { csv, raw }, ziel, "T"));
        Assert.Equal("1", File.ReadAllText(Path.Combine(ziel, "T.csv")));
        Assert.Equal("2", File.ReadAllText(Path.Combine(ziel, "T_2.csv")));
        Assert.True(File.Exists(Path.Combine(ziel, "T_2.raw.txt")));
        Assert.Empty(Directory.GetFiles(ziel, "*.tmp"));
    }
}
