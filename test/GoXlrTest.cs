using System;
using System.Collections.Generic;
using GameAudioFollow.Core;
using GameAudioFollow.GoXlr;

// Banc sans matériel : lecture de l'état GoXLR Utility (potards, profil, routes) et construction des
// commandes envoyées (format serde de GoXLR Utility). Lancer : tests.ps1 -Run GoXlrTest
internal static class GoXlrTest
{
    private static int failures;

    private static void Check(bool condition, string what)
    {
        Console.WriteLine((condition ? "OK    " : "ÉCHEC ") + what);
        if (!condition)
            failures++;
    }

    private const string Status = @"{""Status"":{
        ""mixers"":{""S000000000TEST"":{
            ""profile_name"":""Stream"",
            ""levels"":{""volumes"":{""Mic"":200,""Game"":255,""Music"":128,""Chat"":64,""System"":0}},
            ""fader_status"":{
                ""A"":{""channel"":""Mic"",""mute_type"":""All"",""mute_state"":""Unmuted""},
                ""B"":{""channel"":""Music"",""mute_type"":""ToStream"",""mute_state"":""MutedToX""},
                ""C"":{""channel"":""Game"",""mute_type"":""All"",""mute_state"":""MutedToAll""},
                ""D"":{""channel"":""Chat"",""mute_type"":""All"",""mute_state"":""Unmuted""}},
            ""router"":{""Music"":{""Headphones"":true,""BroadcastMix"":true,""ChatMic"":false,""Sampler"":false,""LineOut"":false,""StreamMix2"":false},
                        ""Game"":{""Headphones"":true,""BroadcastMix"":true,""ChatMic"":false,""Sampler"":false,""LineOut"":true,""StreamMix2"":false}}}},
        ""files"":{""profiles"":[""Stream"",""Jeu"",""Default""]}}}";

    private static int Main()
    {
        GoXlrState s = GoXlrConnection.Parse(Status);
        Check(s.Connected && s.Serial == "S000000000TEST", "connexion et numéro de série");
        Check(s.Profile == "Stream", "profil actuel");
        Check(s.Profiles.Count == 3 && s.Profiles[0] == "Default", "liste des profils triée");
        Check(s.Faders.Count == 4 && s.Faders[0].Name == "A" && s.Faders[2].Channel == "Game", "potards A à D");
        Check(s.Faders[1].IsMuted && s.Faders[1].MuteType == "ToStream", "potard B coupé vers le stream (affiché coupé)");
        Check(!s.IsMuted("Music"), "Music coupé vers le stream : pas coupé pour le pont des volumes");
        Check(s.IsMuted("Game"), "Game coupé partout");
        Check(s.Faders[1].Volume == 128, "volume du potard B");
        Check(s.Route("Music", "LineOut") == false && s.Route("Game", "LineOut") == true, "matrice de routage");
        Check(s.Route("Microphone", "ChatMic") == null, "route inconnue = null");

        string serial = s.Serial;
        Check(GoXlrControl.SetRouterJson(serial, "Music", "LineOut", true) ==
              @"{""Command"":[""S000000000TEST"",{""SetRouter"":[""Music"",""LineOut"",true]}]}", "JSON SetRouter");
        Check(GoXlrControl.LoadProfileJson(serial, "Jeu") ==
              @"{""Command"":[""S000000000TEST"",{""LoadProfile"":[""Jeu"",true]}]}", "JSON LoadProfile");
        Check(GoXlrControl.SetFaderMuteJson(serial, "B", false) ==
              @"{""Command"":[""S000000000TEST"",{""SetFaderMuteState"":[""B"",""Unmuted""]}]}", "JSON SetFaderMuteState");
        Check(GoXlrControl.SetVolumeJson(serial, "Music", 300) ==
              @"{""Command"":[""S000000000TEST"",{""SetVolume"":[""Music"",255]}]}", "JSON SetVolume borné à 255");

        Check(GoXlrControl.ErrorOf("\"Ok\"") == null, "réponse Ok");
        Check(GoXlrControl.ErrorOf("{\"Error\":\"Unknown profile\"}") == "Unknown profile", "réponse Error");

        Check(GoXlrControl.Canonical(GoXlrControl.Outputs, "line out") == "LineOut", "alias « line out »");
        Check(GoXlrControl.Canonical(GoXlrControl.Outputs, "casque") == "Headphones", "alias « casque »");
        Check(GoXlrControl.Canonical(GoXlrControl.Inputs, "music") == "Music", "casse ignorée");

        // Commandes Stream Deck -> requêtes
        KeyValuePair<string, string> r = GoXlrControl.FromCommand(new[] { Commands.GoXlrRoute, "music", "lineout", "toggle" })(s);
        Check(r.Key.Contains("[\"Music\",\"LineOut\",true]"), "bascule route Music → Line Out (coupée → activée)");
        r = GoXlrControl.FromCommand(new[] { Commands.GoXlrRoute, "Game", "LineOut", "toggle" })(s);
        Check(r.Key.Contains("[\"Game\",\"LineOut\",false]"), "bascule route Game → Line Out (activée → coupée)");
        r = GoXlrControl.FromCommand(new[] { Commands.GoXlrMute, "Game", "toggle" })(s);
        Check(r.Key.Contains("[\"C\",\"Unmuted\"]"), "sourdine par canal : Game = potard C, rétabli");
        r = GoXlrControl.FromCommand(new[] { Commands.GoXlrProfile, "jeu" })(s);
        Check(r.Key.Contains("[\"Jeu\",true]"), "profil retrouvé sans tenir compte de la casse");
        r = GoXlrControl.FromCommand(new[] { Commands.GoXlrProfile, "Inconnu" })(s);
        Check(r.Key == null, "profil inconnu refusé");
        r = GoXlrControl.FromCommand(new[] { Commands.GoXlrVolume, "Music", "50" })(s);
        Check(r.Key.Contains("[\"Music\",128]"), "volume 50 % = 128");
        bool threw = false;
        try { GoXlrControl.FromCommand(new[] { Commands.GoXlrRoute, "Music", "Nulle part" }); }
        catch (ArgumentException) { threw = true; }
        Check(threw, "sortie inconnue refusée");

        string[] cmd = Commands.Extract(new[] { "--goxlr-route", "Music", "LineOut" });
        Check(cmd != null && cmd[0] == Commands.GoXlrRoute && cmd[3] == "toggle", "ligne de commande --goxlr-route (toggle par défaut)");
        cmd = Commands.Extract(new[] { "--goxlr-mute", "A", "on" });
        Check(cmd != null && cmd[0] == Commands.GoXlrMute && cmd[2] == "on", "ligne de commande --goxlr-mute");

        Console.WriteLine(failures == 0 ? "GoXlrTest : tout est bon." : "GoXlrTest : " + failures + " échec(s).");
        return failures == 0 ? 0 : 1;
    }
}
