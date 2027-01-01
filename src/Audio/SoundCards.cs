using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using GameAudioFollow.Interop;

namespace GameAudioFollow.Audio
{
    // Famille d'une carte son : décide de la vue affichée dans la page « Cartes son ».
    internal enum CardFamily { GoXlr, Voicemeeter, Sonar, Focusrite, Rode, MAudio, Realtek, Screens, Logitech, Elgato, Generic }

    // Une entrée ou une sortie Windows (« Chat (2- TC-HELICON GoXLR) », « Analogue 1 + 2 (Focusrite USB Audio) »…).
    internal sealed class SoundEndpoint
    {
        public string Id;
        public string Name;       // nom complet affiché par Windows
        public string ShortName;  // « Chat », « Haut-parleurs »…
        public bool Capture;
        public int FormFactor = -1;
        public int Channels;
        public int SampleRate;
        public int Bits;

        public bool IsMicrophone
        {
            get { return Capture && (FormFactor == AudioDeviceInfo.FormFactorMicrophone || FormFactor == AudioDeviceInfo.FormFactorHeadset); }
        }

        public string Format
        {
            get
            {
                if (SampleRate <= 0)
                    return "";
                return (SampleRate % 1000 == 0 ? (SampleRate / 1000).ToString() : (SampleRate / 1000.0).ToString("0.#")) + " kHz · " +
                       (Bits > 0 ? Bits + " bits · " : "") + (Channels == 1 ? "mono" : Channels == 2 ? "stéréo" : Channels + " canaux");
            }
        }
    }

    // Une carte son : les entrées / sorties Windows d'un même appareil (ou d'un même logiciel virtuel).
    internal sealed class SoundCard
    {
        public string Key;
        public string Name;
        public CardFamily Family;
        public readonly List<SoundEndpoint> Endpoints = new List<SoundEndpoint>();

        public string Signature { get { return Key + "|" + string.Join(",", Endpoints.Select(e => e.Id)); } }

        public string FamilyLabel
        {
            get
            {
                switch (Family)
                {
                    case CardFamily.GoXlr: return "TC-Helicon GoXLR";
                    case CardFamily.Voicemeeter: return "Voicemeeter (virtuel)";
                    case CardFamily.Sonar: return "SteelSeries Sonar (virtuel)";
                    case CardFamily.Focusrite: return "Focusrite";
                    case CardFamily.Rode: return "RØDE";
                    case CardFamily.MAudio: return "M-Audio";
                    case CardFamily.Realtek: return "Realtek";
                    case CardFamily.Screens: return "Écrans (HDMI / DisplayPort)";
                    case CardFamily.Logitech: return "Logitech";
                    case CardFamily.Elgato: return "Elgato";
                    default: return "Carte son";
                }
            }
        }
    }

    internal static class SoundCards
    {
        private const uint CLSCTX_ALL = 0x17;
        private static readonly PropertyKey DeviceDescKey = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 2);
        private static readonly PropertyKey FriendlyNameKey = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
        private static readonly PropertyKey InterfaceNameKey = new PropertyKey(new Guid("026e516e-b814-414b-83cd-856d6fef4822"), 2);
        private static readonly PropertyKey FormFactorKey = new PropertyKey(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);
        private static readonly PropertyKey DeviceFormatKey = new PropertyKey(new Guid("f19f064d-082c-4e27-bc73-6882a1bb8e4c"), 0);

        private static readonly Regex RodeName = new Regex(@"R[ØO]DE(Caster)?\b|R[ØO]DECaster", RegexOptions.IgnoreCase);

        public static CardFamily FamilyOf(string cardName, string endpointName)
        {
            string text = (cardName ?? "") + " | " + (endpointName ?? "");
            Func<string, bool> has = s => text.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0;
            if (has("GoXLR") || has("TC-HELICON")) return CardFamily.GoXlr;
            if (has("Voicemeeter")) return CardFamily.Voicemeeter;
            if (has("Sonar") && has("SteelSeries")) return CardFamily.Sonar;
            if (has("Focusrite") || has("Scarlett") || has("Clarett")) return CardFamily.Focusrite;
            if (RodeName.IsMatch(text)) return CardFamily.Rode;
            if (has("M-Audio") || has("M-Track") || has("AIR 192")) return CardFamily.MAudio;
            if (has("Realtek")) return CardFamily.Realtek;
            if (has("High Definition Audio") || has("HDMI") || has("NVIDIA") || has("Display Audio")) return CardFamily.Screens;
            if (has("Logitech") || has("G560") || has("ASTRO")) return CardFamily.Logitech;
            if (has("Elgato") || has("Wave Link")) return CardFamily.Elgato;
            return CardFamily.Generic;
        }

        // Entrées et sorties actives, regroupées par carte. Lecture seule.
        public static List<SoundCard> Detect()
        {
            var cards = new Dictionary<string, SoundCard>(StringComparer.OrdinalIgnoreCase);
            IMMDeviceEnumerator enumerator = AudioDevices.CreateEnumerator();
            try
            {
                foreach (EDataFlow flow in new[] { EDataFlow.Render, EDataFlow.Capture })
                {
                    IMMDeviceCollection collection;
                    if (enumerator.EnumAudioEndpoints(flow, DeviceState.Active, out collection) < 0 || collection == null)
                        continue;
                    try
                    {
                        uint count;
                        collection.GetCount(out count);
                        for (uint i = 0; i < count; i++)
                        {
                            IMMDevice device;
                            if (collection.Item(i, out device) < 0 || device == null)
                                continue;
                            try
                            {
                                AddEndpoint(cards, device, flow == EDataFlow.Capture);
                            }
                            finally
                            {
                                Marshal.ReleaseComObject(device);
                            }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(collection);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
            foreach (SoundCard card in cards.Values)
                card.Endpoints.Sort((a, b) => a.Capture != b.Capture ? (a.Capture ? 1 : -1)
                                                                    : string.Compare(a.ShortName, b.ShortName, StringComparison.CurrentCultureIgnoreCase));
            return cards.Values.OrderBy(c => Order(c.Family)).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static int Order(CardFamily family)
        {
            switch (family)
            {
                case CardFamily.Screens: return 3;
                case CardFamily.Voicemeeter:
                case CardFamily.Sonar: return 1;
                case CardFamily.Generic:
                case CardFamily.Realtek: return 2;
                default: return 0;
            }
        }

        private static void AddEndpoint(Dictionary<string, SoundCard> cards, IMMDevice device, bool capture)
        {
            IPropertyStore store;
            if (device.OpenPropertyStore(0, out store) < 0 || store == null)
                return;
            try
            {
                var endpoint = new SoundEndpoint { Capture = capture };
                device.GetId(out endpoint.Id);
                endpoint.Name = ReadString(store, FriendlyNameKey) ?? endpoint.Id;
                endpoint.ShortName = ReadString(store, DeviceDescKey) ?? endpoint.Name;
                endpoint.FormFactor = ReadUInt(store, FormFactorKey);
                ReadFormat(store, endpoint);
                string cardName = ReadString(store, InterfaceNameKey) ?? endpoint.Name;
                CardFamily family = FamilyOf(cardName, endpoint.Name);

                // Les logiciels virtuels ont un périphérique par bus : une seule carte par logiciel.
                string key = family == CardFamily.Voicemeeter ? "voicemeeter"
                           : family == CardFamily.Sonar ? "sonar"
                           : family == CardFamily.Screens ? "screens"
                           : cardName;
                SoundCard card;
                if (!cards.TryGetValue(key, out card))
                {
                    card = new SoundCard
                    {
                        Key = key,
                        Family = family,
                        Name = family == CardFamily.Voicemeeter ? "Voicemeeter"
                             : family == CardFamily.Sonar ? "SteelSeries Sonar"
                             : family == CardFamily.Screens ? "Écrans et HDMI"
                             : CleanName(cardName)
                    };
                    cards.Add(key, card);
                }
                card.Endpoints.Add(endpoint);
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }

        // « 2- TC-HELICON GoXLR » → « TC-HELICON GoXLR » (préfixe ajouté par Windows aux appareils en double).
        private static string CleanName(string name)
        {
            return Regex.Replace(name ?? "", @"^\d+\s*-\s*", "").Trim();
        }

        private static string ReadString(IPropertyStore store, PropertyKey key)
        {
            PropVariant value;
            if (store.GetValue(ref key, out value) < 0)
                return null;
            try
            {
                return value.VarType == 31 ? Marshal.PtrToStringUni(value.Value) : null;
            }
            finally
            {
                NativeMethods.PropVariantClear(ref value);
            }
        }

        private static int ReadUInt(IPropertyStore store, PropertyKey key)
        {
            PropVariant value;
            if (store.GetValue(ref key, out value) < 0)
                return -1;
            try
            {
                return value.VarType == 19 ? (int)value.Value.ToInt64() : -1;
            }
            finally
            {
                NativeMethods.PropVariantClear(ref value);
            }
        }

        // Format du moteur audio Windows (VT_BLOB contenant un WAVEFORMATEX / WAVEFORMATEXTENSIBLE).
        private static void ReadFormat(IPropertyStore store, SoundEndpoint endpoint)
        {
            PropertyKey key = DeviceFormatKey;
            PropVariant value;
            if (store.GetValue(ref key, out value) < 0)
                return;
            try
            {
                if (value.VarType != 65 /* VT_BLOB */ || value.Value2 == IntPtr.Zero)
                    return;
                int size = (int)(value.Value.ToInt64() & 0xFFFFFFFF);
                if (size < 16)
                    return;
                IntPtr p = value.Value2;
                ushort tag = (ushort)Marshal.ReadInt16(p, 0);
                endpoint.Channels = (ushort)Marshal.ReadInt16(p, 2);
                endpoint.SampleRate = Marshal.ReadInt32(p, 4);
                endpoint.Bits = (ushort)Marshal.ReadInt16(p, 14);
                if (tag == 0xFFFE && size >= 20)
                {
                    int valid = (ushort)Marshal.ReadInt16(p, 18);
                    if (valid > 0)
                        endpoint.Bits = valid;
                }
            }
            finally
            {
                NativeMethods.PropVariantClear(ref value);
            }
        }

        public static object Activate(string endpointId, Guid iid)
        {
            IMMDeviceEnumerator enumerator = AudioDevices.CreateEnumerator();
            IMMDevice device = null;
            try
            {
                if (enumerator.GetDevice(endpointId, out device) < 0 || device == null)
                    return null;
                object instance;
                return device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out instance) < 0 ? null : instance;
            }
            finally
            {
                if (device != null)
                    Marshal.ReleaseComObject(device);
                Marshal.ReleaseComObject(enumerator);
            }
        }
    }

    // Accès en direct à une entrée / sortie : volume, muet, vumètre par canal. Le volume et le muet ne sont
    // modifiés que sur action de l'utilisateur, et jamais sur un micro (lecture seule).
    internal sealed class EndpointHandle : IDisposable
    {
        private static Guid eventContext = Guid.NewGuid();
        public readonly SoundEndpoint Endpoint;
        private IAudioEndpointVolume volume;
        private IAudioMeterInformation meter;
        private IAudioClient capture;

        public EndpointHandle(SoundEndpoint endpoint)
        {
            Endpoint = endpoint;
            try { volume = SoundCards.Activate(endpoint.Id, typeof(IAudioEndpointVolume).GUID) as IAudioEndpointVolume; } catch (Exception) { }
            try { meter = SoundCards.Activate(endpoint.Id, typeof(IAudioMeterInformation).GUID) as IAudioMeterInformation; } catch (Exception) { }
        }

        public bool CanWrite { get { return volume != null && !Endpoint.Capture; } }
        public bool Listening { get { return capture != null; } }

        public bool TryRead(out float level, out bool muted)
        {
            level = 0;
            muted = false;
            if (volume == null)
                return false;
            try
            {
                return volume.GetMasterVolumeLevelScalar(out level) >= 0 & volume.GetMute(out muted) >= 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void SetLevel(float level)
        {
            if (CanWrite)
                volume.SetMasterVolumeLevelScalar(Math.Max(0f, Math.Min(1f, level)), ref eventContext);
        }

        public void SetMute(bool mute)
        {
            if (CanWrite)
                volume.SetMute(mute, ref eventContext);
        }

        // Crêtes par canal (0..1). Une entrée n'en donne que si un flux de capture est ouvert dessus.
        public float[] Peaks()
        {
            if (meter == null)
                return new float[0];
            try
            {
                uint count;
                if (meter.GetMeteringChannelCount(out count) < 0 || count == 0 || count > 32)
                {
                    float peak;
                    return meter.GetPeakValue(out peak) >= 0 ? new[] { peak } : new float[0];
                }
                var peaks = new float[count];
                return meter.GetChannelsPeakValues(count, peaks) >= 0 ? peaks : new float[0];
            }
            catch (Exception)
            {
                return new float[0];
            }
        }

        // Ouvre un flux de capture partagé (rien n'est lu ni enregistré) pour que Windows calcule le vumètre
        // d'une entrée. Windows affiche alors l'icône « micro utilisé ».
        public void Listen(bool on)
        {
            if (!on)
            {
                StopListening();
                return;
            }
            if (capture != null || !Endpoint.Capture)
                return;
            IAudioClient client = null;
            IntPtr format = IntPtr.Zero;
            try
            {
                client = SoundCards.Activate(Endpoint.Id, typeof(IAudioClient).GUID) as IAudioClient;
                if (client == null || client.GetMixFormat(out format) < 0)
                    return;
                if (client.Initialize(0, 0, 1000000, 0, format, IntPtr.Zero) < 0 || client.Start() < 0)
                    return;
                capture = client;
                client = null;
            }
            catch (Exception)
            {
            }
            finally
            {
                if (format != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(format);
                if (client != null)
                    Marshal.ReleaseComObject(client);
            }
        }

        private void StopListening()
        {
            if (capture == null)
                return;
            try { capture.Stop(); } catch (Exception) { }
            Marshal.ReleaseComObject(capture);
            capture = null;
        }

        public void Dispose()
        {
            StopListening();
            if (volume != null) { Marshal.ReleaseComObject(volume); volume = null; }
            if (meter != null) { Marshal.ReleaseComObject(meter); meter = null; }
        }
    }
}
