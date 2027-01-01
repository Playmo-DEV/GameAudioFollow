using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;

namespace GameAudioFollow.GoXlr
{
    // Couleurs d'un bouton lumineux de la GoXLR (lighting.buttons / lighting.sampler).
    internal sealed class GoXlrButtonLight
    {
        public Color On = Color.FromArgb(0, 255, 255);
        public Color Off = Color.FromArgb(255, 255, 255);
        public string OffStyle = "Dimmed"; // Dimmed, Colour2, DimmedColour2

        // Couleur affichée : allumé = couleur 1 ; éteint = selon le style (atténuée, couleur 2…).
        public Color Shown(bool lit)
        {
            if (lit)
                return On;
            switch (OffStyle)
            {
                case "Colour2": return Off;
                case "DimmedColour2": return Dim(Off);
                default: return Dim(On);
            }
        }

        public static Color Dim(Color c)
        {
            return Color.FromArgb((int)(c.R * 0.5), (int)(c.G * 0.5), (int)(c.B * 0.5));
        }
    }

    internal sealed class GoXlrDeviceFader
    {
        public string Name;          // A à D
        public string Channel;       // Game, Chat...
        public int Volume;           // 0-255
        public string MuteState = "Unmuted";
        public string MuteType = "All";
        public string ScribbleFile;
        public string ScribbleText;
        public string ScribbleNumber;
        public bool ScribbleInverted;
        public Color ScribbleColour = Color.White;
        public string Style = "TwoColour";
        public Color ColourOne = Color.FromArgb(0, 255, 255), ColourTwo = Color.FromArgb(0, 64, 64);
        public GoXlrButtonLight MuteLight = new GoXlrButtonLight();
        public bool MutePressed;

        public bool Muted { get { return MuteState != "Unmuted"; } }
    }

    internal sealed class GoXlrPad
    {
        public List<string> Samples = new List<string>();
        public string Function = "PlayNext";
        public string Order = "Sequential";
        public bool HasSamples;
        public bool Playing;
        public bool Recording;
        public bool Pressed;
    }

    // État complet de la console (vue « Console GoXLR ») : potards, boutons et leurs couleurs, effets,
    // sampler, sourdine du micro. Lu dans le GetStatus de GoXLR Utility (lecture seule).
    internal sealed class GoXlrDevice
    {
        public static readonly string[] PadNames = { "TopLeft", "TopRight", "BottomLeft", "BottomRight" };
        public static readonly string[] Banks = { "A", "B", "C" };
        public static readonly string[] Encoders = { "Reverb", "Pitch", "Echo", "Gender" };

        public bool Connected;
        public string Error;
        public string Serial;
        public string Profile;
        public string IconsDirectory;
        public string SamplesDirectory;
        public List<string> Library = new List<string>(); // sons du dossier samples de GoXLR Utility
        public string SamplerError;
        public bool SamplerBusy;
        public List<GoXlrDeviceFader> Faders = new List<GoXlrDeviceFader>();
        public Dictionary<string, int> Volumes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public bool FxEnabled, MegaphoneEnabled, RobotEnabled, HardTuneEnabled;
        public string ActivePreset;
        public Dictionary<string, string> PresetNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> EncoderValues = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> EncoderStyles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Color[]> EncoderColours = new Dictionary<string, Color[]>(StringComparer.OrdinalIgnoreCase);

        public string ActiveBank = "A";
        public bool ClearActive;
        public Dictionary<string, GoXlrPad> Pads = new Dictionary<string, GoXlrPad>(StringComparer.OrdinalIgnoreCase); // "A:TopLeft"

        public string CoughState = "Unmuted";
        public string CoughMuteType = "All";

        public Dictionary<string, GoXlrButtonLight> Lights = new Dictionary<string, GoXlrButtonLight>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, bool> Down = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        public Color Accent = Color.FromArgb(0, 255, 255);

        public bool MicMuted { get { return CoughState != "Unmuted"; } }

        public bool IsDown(string button)
        {
            bool down;
            return Down.TryGetValue(button, out down) && down;
        }

        public GoXlrButtonLight Light(string button)
        {
            GoXlrButtonLight light;
            return Lights.TryGetValue(button, out light) ? light : new GoXlrButtonLight { On = Accent, Off = Accent };
        }

        public GoXlrPad Pad(string bank, string pad)
        {
            GoXlrPad p;
            return Pads.TryGetValue(bank + ":" + pad, out p) ? p : new GoXlrPad();
        }

        // Plages des encodeurs selon le style (goxlr-utility : pitch Narrow ±12 / Wide ±24, gender ±12/25/50).
        public void EncoderRange(string encoder, out int min, out int max)
        {
            string style;
            EncoderStyles.TryGetValue(encoder, out style);
            switch (encoder)
            {
                case "Pitch":
                    max = style == "Narrow" ? 12 : 24;
                    min = -max;
                    return;
                case "Gender":
                    max = style == "Narrow" ? 12 : style == "Wide" ? 50 : 25;
                    min = -max;
                    return;
                default:
                    min = 0;
                    max = 100;
                    return;
            }
        }

        public static GoXlrDevice Parse(string json)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 512 };
            var root = serializer.DeserializeObject(json) as Dictionary<string, object>;
            Dictionary<string, object> status = Child(root, "Status") ?? root;
            Dictionary<string, object> mixers = Child(status, "mixers");
            if (mixers == null || mixers.Count == 0)
                return new GoXlrDevice { Error = "GoXLR Utility ne voit aucune GoXLR branchée" };
            KeyValuePair<string, object> mixer = mixers.First();
            var d = mixer.Value as Dictionary<string, object>;
            var device = new GoXlrDevice { Connected = true, Serial = mixer.Key, Profile = Str(d, "profile_name") };
            device.IconsDirectory = Str(Child(status, "paths"), "icons_directory");
            device.SamplesDirectory = Str(Child(status, "paths"), "samples_directory");
            Dictionary<string, object> library = Child(Child(status, "files"), "samples");
            if (library != null)
                device.Library = library.Keys.OrderBy(k => k, StringComparer.CurrentCultureIgnoreCase).ToList();
            Dictionary<string, object> processing = Child(Child(d, "sampler"), "processing_state");
            device.SamplerError = Str(processing, "last_error");
            object progress;
            device.SamplerBusy = processing != null && processing.TryGetValue("progress", out progress) && progress != null;

            Dictionary<string, object> volumes = Child(Child(d, "levels"), "volumes");
            if (volumes != null)
                foreach (KeyValuePair<string, object> v in volumes)
                    device.Volumes[v.Key] = Int(v.Value);

            Dictionary<string, object> lighting = Child(d, "lighting");
            Dictionary<string, object> simple = Child(lighting, "simple");
            device.Accent = Colour(Str(Child(simple, "Accent"), "colour_one"), device.Accent);
            foreach (string group in new[] { "buttons", "sampler" })
            {
                Dictionary<string, object> buttons = Child(lighting, group);
                if (buttons == null)
                    continue;
                foreach (KeyValuePair<string, object> b in buttons)
                {
                    var entry = b.Value as Dictionary<string, object>;
                    Dictionary<string, object> colours = Child(entry, "colours");
                    device.Lights[b.Key] = new GoXlrButtonLight
                    {
                        On = Colour(Str(colours, "colour_one"), device.Accent),
                        Off = Colour(Str(colours, "colour_two"), Color.White),
                        OffStyle = Str(entry, "off_style") ?? "Dimmed"
                    };
                }
            }
            Dictionary<string, object> encoders = Child(lighting, "encoders");
            if (encoders != null)
                foreach (KeyValuePair<string, object> e in encoders)
                {
                    var c = e.Value as Dictionary<string, object>;
                    device.EncoderColours[e.Key] = new[]
                    {
                        Colour(Str(c, "colour_one"), device.Accent), Colour(Str(c, "colour_two"), device.Accent), Colour(Str(c, "colour_three"), device.Accent)
                    };
                }

            Dictionary<string, object> faders = Child(d, "fader_status");
            Dictionary<string, object> faderLights = Child(lighting, "faders");
            string[] names = { "A", "B", "C", "D" };
            for (int i = 0; i < names.Length; i++)
            {
                Dictionary<string, object> f = Child(faders, names[i]);
                var fader = new GoXlrDeviceFader { Name = names[i] };
                if (f != null)
                {
                    fader.Channel = Str(f, "channel");
                    fader.MuteState = Str(f, "mute_state") ?? "Unmuted";
                    fader.MuteType = Str(f, "mute_type") ?? "All";
                    Dictionary<string, object> scribble = Child(f, "scribble");
                    fader.ScribbleFile = Str(scribble, "file_name");
                    fader.ScribbleText = Str(scribble, "bottom_text");
                    fader.ScribbleNumber = Str(scribble, "left_text");
                    object inverted;
                    fader.ScribbleInverted = scribble != null && scribble.TryGetValue("inverted", out inverted) && inverted is bool && (bool)inverted;
                }
                int volume;
                if (fader.Channel != null && device.Volumes.TryGetValue(fader.Channel, out volume))
                    fader.Volume = volume;
                Dictionary<string, object> fl = Child(faderLights, names[i]);
                fader.Style = Str(fl, "style") ?? "TwoColour";
                Dictionary<string, object> fc = Child(fl, "colours");
                fader.ColourOne = Colour(Str(fc, "colour_one"), device.Accent);
                fader.ColourTwo = Colour(Str(fc, "colour_two"), device.Accent);
                fader.ScribbleColour = Colour(Str(Child(simple, "Scribble" + (i + 1)), "colour_one"), Color.White);
                fader.MuteLight = device.Light("Fader" + (i + 1) + "Mute");
                device.Faders.Add(fader);
            }

            Dictionary<string, object> effects = Child(d, "effects");
            device.FxEnabled = Bool(effects, "is_enabled");
            device.ActivePreset = Str(effects, "active_preset");
            Dictionary<string, object> presetNames = Child(effects, "preset_names");
            if (presetNames != null)
                foreach (KeyValuePair<string, object> p in presetNames)
                    device.PresetNames[p.Key] = Convert.ToString(p.Value);
            Dictionary<string, object> current = Child(effects, "current");
            foreach (string encoder in Encoders)
            {
                Dictionary<string, object> e = Child(current, encoder.ToLowerInvariant());
                if (e == null)
                    continue;
                object amount;
                if (e.TryGetValue("amount", out amount))
                    device.EncoderValues[encoder] = Int(amount);
                device.EncoderStyles[encoder] = Str(e, "style");
            }
            device.MegaphoneEnabled = Bool(Child(current, "megaphone"), "is_enabled");
            device.RobotEnabled = Bool(Child(current, "robot"), "is_enabled");
            device.HardTuneEnabled = Bool(Child(current, "hard_tune"), "is_enabled");

            Dictionary<string, object> sampler = Child(d, "sampler");
            device.ActiveBank = Str(sampler, "active_bank") ?? "A";
            device.ClearActive = Bool(sampler, "clear_active");
            Dictionary<string, object> banks = Child(sampler, "banks");
            foreach (string bank in Banks)
                foreach (string pad in PadNames)
                {
                    Dictionary<string, object> p = Child(Child(banks, bank), pad);
                    if (p == null)
                        continue;
                    object samples;
                    var list = p.TryGetValue("samples", out samples) ? samples as System.Collections.IEnumerable : null;
                    var entry = new GoXlrPad
                    {
                        Function = Str(p, "function") ?? "PlayNext",
                        Order = Str(p, "order") ?? "Sequential",
                        Playing = Bool(p, "is_playing"),
                        Recording = Bool(p, "is_recording")
                    };
                    if (list != null && !(list is string))
                        foreach (object item in list)
                        {
                            var sample = item as Dictionary<string, object>;
                            string name = sample != null ? Str(sample, "name") : Convert.ToString(item);
                            if (!string.IsNullOrEmpty(name))
                                entry.Samples.Add(name);
                        }
                    entry.HasSamples = entry.Samples.Count > 0;
                    device.Pads[bank + ":" + pad] = entry;
                }

            Dictionary<string, object> cough = Child(d, "cough_button");
            device.CoughState = Str(cough, "state") ?? "Unmuted";
            device.CoughMuteType = Str(cough, "mute_type") ?? "All";

            Dictionary<string, object> down = Child(d, "button_down");
            if (down != null)
                foreach (KeyValuePair<string, object> b in down)
                    device.Down[b.Key] = b.Value is bool && (bool)b.Value;
            for (int i = 0; i < device.Faders.Count; i++)
                device.Faders[i].MutePressed = device.IsDown("Fader" + (i + 1) + "Mute");
            string[] padButtons = { "SamplerTopLeft", "SamplerTopRight", "SamplerBottomLeft", "SamplerBottomRight" };
            for (int i = 0; i < PadNames.Length; i++)
                device.Pad(device.ActiveBank, PadNames[i]).Pressed = device.IsDown(padButtons[i]);
            return device;
        }

        private static Dictionary<string, object> Child(Dictionary<string, object> parent, string key)
        {
            object value;
            return parent != null && parent.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
        }

        private static string Str(Dictionary<string, object> parent, string key)
        {
            object value;
            return parent != null && parent.TryGetValue(key, out value) && value != null ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;
        }

        private static bool Bool(Dictionary<string, object> parent, string key)
        {
            object value;
            return parent != null && parent.TryGetValue(key, out value) && value is bool && (bool)value;
        }

        private static int Int(object value)
        {
            try { return Convert.ToInt32(value, CultureInfo.InvariantCulture); }
            catch (Exception) { return 0; }
        }

        private static Color Colour(string hex, Color fallback)
        {
            int rgb;
            if (hex != null && hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb))
                return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
            return fallback;
        }
    }
}
