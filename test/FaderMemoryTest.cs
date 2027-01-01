using System;
using System.Collections.Generic;
using GameAudioFollow.Core;
using GameAudioFollow.GoXlr;

// Banc sans matériel : mémoire des potards par sortie (FaderMemory). Lancer : tests.ps1 -Run FaderMemoryTest
internal static class FaderMemoryTest
{
    private static int failures;

    private static void Check(bool condition, string what)
    {
        Console.WriteLine((condition ? "OK    " : "ÉCHEC ") + what);
        if (!condition)
            failures++;
    }

    private static GoXlrState State(int game, int chat, int music, int system)
    {
        var s = new GoXlrState { Connected = true, Serial = "TEST" };
        s.Volumes["Game"] = game; s.Volumes["Chat"] = chat; s.Volumes["Music"] = music; s.Volumes["System"] = system;
        s.Volumes["Mic"] = 200; // pas sur un potard : jamais mémorisé ni renvoyé
        s.Faders.Add(new GoXlrFader { Name = "A", Channel = "Game", Volume = game });
        s.Faders.Add(new GoXlrFader { Name = "B", Channel = "Chat", Volume = chat });
        s.Faders.Add(new GoXlrFader { Name = "C", Channel = "Music", Volume = music });
        s.Faders.Add(new GoXlrFader { Name = "D", Channel = "System", Volume = system });
        return s;
    }

    private static int Main()
    {
        var m = new FaderMemory(new FaderMemoryState());
        DateTime t = new DateTime(2026, 12, 6, 12, 0, 0);
        string msg;
        Dictionary<string, int> send;

        // Casque (GoXLR) au démarrage, on règle les potards.
        send = m.Observe("goxlr", "GoXLR (casque)", State(100, 100, 100, 100), t, out msg);
        Check(send == null, "démarrage : rien n'est envoyé");
        t = t.AddSeconds(1);
        m.Observe("goxlr", "GoXLR (casque)", State(120, 130, 60, 90), t, out msg);
        Check(m.Find("goxlr").Levels.Find(l => l.Channel == "Game").Volume == 120, "position du casque retenue");
        Check(m.Find("goxlr").Levels.Find(l => l.Channel == "Mic") == null, "canal hors potard ignoré");

        // Passage aux enceintes : à-coup bref ignoré, puis première fois = position actuelle retenue.
        t = t.AddSeconds(1);
        send = m.Observe("g560", "G560", State(120, 130, 60, 90), t, out msg);
        Check(send == null, "nouvelle sortie pas encore stable : rien");
        t = t.AddMilliseconds(300);
        send = m.Observe("goxlr", "GoXLR (casque)", State(120, 130, 60, 90), t, out msg);
        Check(send == null, "retour immédiat (à-coup) : rien");
        t = t.AddSeconds(1);
        m.Observe("g560", "G560", State(120, 130, 60, 90), t, out msg);
        t = t.AddSeconds(1);
        send = m.Observe("g560", "G560", State(120, 130, 60, 90), t, out msg);
        Check(send == null && m.Find("g560") != null, "enceintes première fois : position actuelle retenue, rien envoyé");

        // Sur les enceintes on baisse Game et Music.
        t = t.AddSeconds(1);
        m.Observe("g560", "G560", State(40, 130, 20, 90), t, out msg);

        // Retour au casque : les potards reviennent à 120 / 60.
        t = t.AddSeconds(1);
        m.Observe("goxlr", "GoXLR (casque)", State(40, 130, 20, 90), t, out msg);
        t = t.AddSeconds(1);
        send = m.Observe("goxlr", "GoXLR (casque)", State(40, 130, 20, 90), t, out msg);
        Check(send != null && send.Count == 2 && send["Game"] == 120 && send["Music"] == 60, "retour casque : Game 120 et Music 60 renvoyés (seulement ce qui diffère)");
        Check(msg != null && msg.Contains("casque"), "ligne de journal");

        // La GoXLR n'a pas encore pris les volumes : l'ancienne position ne doit pas écraser la mémoire du casque.
        t = t.AddMilliseconds(100);
        send = m.Observe("goxlr", "GoXLR (casque)", State(40, 130, 20, 90), t, out msg);
        Check(send == null && m.Find("goxlr").Levels.Find(l => l.Channel == "Game").Volume == 120, "en attente : mémoire du casque intacte");
        Check(m.Find("g560").Levels.Find(l => l.Channel == "Game").Volume == 40, "mémoire des enceintes intacte");
        t = t.AddMilliseconds(100);
        m.Observe("goxlr", "GoXLR (casque)", State(120, 130, 60, 90), t, out msg);
        t = t.AddMilliseconds(100);
        m.Observe("goxlr", "GoXLR (casque)", State(110, 130, 60, 90), t, out msg);
        Check(m.Find("goxlr").Levels.Find(l => l.Channel == "Game").Volume == 110, "volumes pris : on retient de nouveau les mouvements");

        // Retour aux enceintes : 40 / 20.
        t = t.AddSeconds(1);
        m.Observe("g560", "G560", State(110, 130, 60, 90), t, out msg);
        t = t.AddSeconds(1);
        send = m.Observe("g560", "G560", State(110, 130, 60, 90), t, out msg);
        Check(send != null && send["Game"] == 40 && send["Music"] == 20 && !send.ContainsKey("Chat"), "retour enceintes : 40 / 20");

        // Délai dépassé sans que la GoXLR ne suive : on reprend la mémorisation.
        t = t.AddSeconds(4);
        m.Observe("g560", "G560", State(110, 130, 60, 90), t, out msg);
        Check(m.Find("g560").Levels.Find(l => l.Channel == "Game").Volume == 110, "délai dépassé : position réelle retenue");

        // GoXLR déconnectée : rien.
        send = m.Observe("goxlr", "GoXLR (casque)", new GoXlrState { Connected = false, Error = "x" }, t.AddSeconds(5), out msg);
        Check(send == null, "GoXLR déconnectée : rien");

        // Sauvegarde / relecture.
        Storage.Save(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gaf-potards-test.json"), m.State);
        FaderMemoryState back = Storage.Load<FaderMemoryState>(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gaf-potards-test.json"));
        Check(back != null && back.Presets.Count == 2, "potards.json relu");

        Console.WriteLine(failures == 0 ? "FaderMemoryTest : tout est bon." : "FaderMemoryTest : " + failures + " échec(s).");
        return failures == 0 ? 0 : 1;
    }
}
