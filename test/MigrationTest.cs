using System; using System.IO; using System.Linq; using System.Text; using System.Runtime.Serialization.Json; using GameAudioFollow.Core;
class MigrationTest {
  static void Main() {
    // Config telle qu'écrite par la 0.5 : pas de Follow ni d'AutoRules ; Music en Manuel (bascule Stream Deck utilisée).
    string json = "{\"Enabled\":true,\"Sources\":[{\"Name\":\"Jeux\",\"Kind\":\"games\",\"Match\":[]}," +
      "{\"Name\":\"Elgato 4K\",\"Kind\":\"apps\",\"Match\":[\"*4K Capture Utility*.exe\"],\"CaptureMatch\":[\"*4K S*\"]}," +
      "{\"Name\":\"Music\",\"Kind\":\"apps\",\"Match\":[\"Spotify.exe\"],\"Manual\":true,\"DeviceName\":\"Haut-parleurs (G560 Gaming Speaker)\",\"ToggleA\":\"Music (*TC-HELICON*)\",\"ToggleB\":\"*G560*\"}," +
      "{\"Name\":\"Discord\",\"Kind\":\"apps\",\"Match\":[\"Discord.exe\"]}," +
      "{\"Name\":\"Navigateur\",\"Kind\":\"apps\",\"Match\":[\"chrome.exe\"]}]}";
    var cfg = (AppConfig)new DataContractJsonSerializer(typeof(AppConfig)).ReadObject(new MemoryStream(Encoding.UTF8.GetBytes(json)));
    foreach (var s in cfg.Sources)
      Console.WriteLine(s.Name.PadRight(11) + " mode=" + (s.Manual ? "Manuel (" + s.DeviceName + ")" : s.Follow ? "Automatique" : "Non géré") +
                        "   règles=[" + string.Join("; ", s.AutoRules) + "]");
    Console.WriteLine("Règles des jeux : " + string.Join("; ", cfg.DestinationRules));
  }
}
