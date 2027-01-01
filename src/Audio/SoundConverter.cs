using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace GameAudioFollow.Audio
{
    // Convertisseur de sons pour le sampler de la GoXLR : n'importe quel fichier que Windows sait lire
    // (MP3, M4A/AAC, WMA, FLAC, WAV, ALAC, son d'une vidéo MP4…) devient un WAV 48 kHz, 16 bits, stéréo —
    // le format natif de la GoXLR. Décodage par Media Foundation (Windows) ; mélange en stéréo,
    // rééchantillonnage (interpolation cubique) et normalisation faits ici. Le fichier source n'est
    // jamais modifié ; la sortie ne remplace jamais un fichier existant.
    internal static class SoundConverter
    {
        public const int Rate = 48000;
        public const int MaxSeconds = 600;
        public static readonly string[] Extensions =
        {
            ".mp3", ".wav", ".m4a", ".aac", ".wma", ".flac", ".ogg", ".opus", ".mp4", ".m4v", ".mov", ".wmv", ".aif", ".aiff", ".amr", ".3gp", ".webm", ".mkv"
        };

        public static string FileFilter
        {
            get
            {
                var patterns = new StringBuilder();
                foreach (string e in Extensions)
                    patterns.Append(patterns.Length == 0 ? "*" : ";*").Append(e);
                return "Sons et vidéos (" + patterns.ToString().Replace(";", ", ") + ")|" + patterns + "|Tous les fichiers (*.*)|*.*";
            }
        }

        // Convertit source vers un WAV dans targetDirectory. Renvoie le nom du fichier créé.
        // normalize : crête ramenée à -1 dBFS. Lève une exception avec un message français en cas d'échec.
        public static string Convert(string source, string targetDirectory, bool normalize)
        {
            int channels, rate;
            float[] samples = Decode(source, out channels, out rate);
            if (samples.Length == 0)
                throw new InvalidDataException("aucun son dans ce fichier");
            float[] stereo = ToStereo(samples, channels);
            float[] resampled = rate == Rate ? stereo : Resample(stereo, rate, Rate);
            if (normalize)
                Normalize(resampled, 0.891f); // -1 dBFS
            Directory.CreateDirectory(targetDirectory);
            string name = FreeName(targetDirectory, CleanName(Path.GetFileNameWithoutExtension(source)) + ".wav");
            string path = Path.Combine(targetDirectory, name);
            string temp = path + ".part";
            WriteWav(temp, resampled);
            File.Move(temp, path);
            return name;
        }

        public static TimeSpan Duration(string wav)
        {
            var info = new FileInfo(wav);
            return TimeSpan.FromSeconds(Math.Max(0, info.Length - 44) / (double)(Rate * 4));
        }

        private static string CleanName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            name = name.Trim().TrimEnd('.');
            return name.Length == 0 ? "son" : name.Length > 80 ? name.Substring(0, 80) : name;
        }

        private static string FreeName(string dir, string name)
        {
            string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
            string candidate = name;
            for (int i = 2; File.Exists(Path.Combine(dir, candidate)) || File.Exists(Path.Combine(dir, candidate + ".part")); i++)
                candidate = stem + " (" + i + ")" + ext;
            return candidate;
        }

        // ---------------- Traitement ----------------

        private static float[] ToStereo(float[] data, int channels)
        {
            if (channels == 2)
                return data;
            int frames = data.Length / channels;
            var result = new float[frames * 2];
            for (int f = 0; f < frames; f++)
            {
                float l, r;
                if (channels == 1)
                    l = r = data[f];
                else
                {
                    // Multicanal (5.1…) : avant gauche / droit, plus centre à -3 dB.
                    l = data[f * channels];
                    r = data[f * channels + 1];
                    if (channels >= 3)
                    {
                        float c = data[f * channels + 2] * 0.707f;
                        l += c;
                        r += c;
                    }
                }
                result[f * 2] = l;
                result[f * 2 + 1] = r;
            }
            return result;
        }

        // Interpolation cubique (Catmull-Rom) par canal ; filtre passe-bas simple avant une réduction de fréquence.
        private static float[] Resample(float[] stereo, int from, int to)
        {
            int frames = stereo.Length / 2;
            if (to < from)
                LowPass(stereo, to / 2.0 * 0.9, from);
            int outFrames = (int)((long)frames * to / from);
            var result = new float[outFrames * 2];
            double step = from / (double)to;
            for (int ch = 0; ch < 2; ch++)
            {
                for (int i = 0; i < outFrames; i++)
                {
                    double pos = i * step;
                    int k = (int)pos;
                    float t = (float)(pos - k);
                    float p0 = At(stereo, k - 1, ch, frames), p1 = At(stereo, k, ch, frames);
                    float p2 = At(stereo, k + 1, ch, frames), p3 = At(stereo, k + 2, ch, frames);
                    result[i * 2 + ch] = p1 + 0.5f * t * (p2 - p0 + t * (2 * p0 - 5 * p1 + 4 * p2 - p3 + t * (3 * (p1 - p2) + p3 - p0)));
                }
            }
            return result;
        }

        private static float At(float[] stereo, int frame, int ch, int frames)
        {
            frame = Math.Max(0, Math.Min(frames - 1, frame));
            return stereo[frame * 2 + ch];
        }

        // Passe-bas du 2e ordre (biquad), appliqué deux fois.
        private static void LowPass(float[] stereo, double cutoff, int rate)
        {
            double w = 2 * Math.PI * cutoff / rate, alpha = Math.Sin(w) / (2 * 0.7071), cos = Math.Cos(w);
            double a0 = 1 + alpha;
            double b0 = (1 - cos) / 2 / a0, b1 = (1 - cos) / a0, b2 = b0, a1 = -2 * cos / a0, a2 = (1 - alpha) / a0;
            for (int pass = 0; pass < 2; pass++)
                for (int ch = 0; ch < 2; ch++)
                {
                    double x1 = 0, x2 = 0, y1 = 0, y2 = 0;
                    for (int i = ch; i < stereo.Length; i += 2)
                    {
                        double x = stereo[i];
                        double y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
                        x2 = x1; x1 = x; y2 = y1; y1 = y;
                        stereo[i] = (float)y;
                    }
                }
        }

        private static void Normalize(float[] data, float target)
        {
            float peak = 0;
            foreach (float v in data)
                peak = Math.Max(peak, Math.Abs(v));
            if (peak < 1e-5f)
                return;
            float gain = target / peak;
            for (int i = 0; i < data.Length; i++)
                data[i] *= gain;
        }

        private static void WriteWav(string path, float[] stereo)
        {
            int dataBytes = stereo.Length * 2;
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            using (var w = new BinaryWriter(stream))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(36 + dataBytes);
                w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                w.Write(16);
                w.Write((short)1);       // PCM
                w.Write((short)2);       // stéréo
                w.Write(Rate);
                w.Write(Rate * 4);       // octets par seconde
                w.Write((short)4);       // alignement
                w.Write((short)16);      // bits
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(dataBytes);
                var buffer = new byte[65536];
                int n = 0;
                foreach (float v in stereo)
                {
                    int s = (int)Math.Round(Math.Max(-1f, Math.Min(1f, v)) * 32767);
                    buffer[n++] = (byte)(s & 255);
                    buffer[n++] = (byte)((s >> 8) & 255);
                    if (n == buffer.Length)
                    {
                        w.Write(buffer, 0, n);
                        n = 0;
                    }
                }
                w.Write(buffer, 0, n);
            }
        }

        // ---------------- Décodage (Media Foundation) ----------------

        private static float[] Decode(string path, out int channels, out int rate)
        {
            int hr = MFStartup(0x00020070, 0);
            if (hr < 0)
                throw new InvalidOperationException("Media Foundation indisponible sur ce Windows (Media Feature Pack ?)");
            IMFSourceReader reader = null;
            try
            {
                hr = MFCreateSourceReaderFromURL(Path.GetFullPath(path), IntPtr.Zero, out reader);
                if (hr < 0)
                    throw new InvalidDataException("format non reconnu par Windows (0x" + hr.ToString("X8") + ")");
                Check(reader.SetStreamSelection(AllStreams, false));
                Check(reader.SetStreamSelection(FirstAudioStream, true), "aucune piste audio");

                IMFMediaType wanted;
                Check(MFCreateMediaType(out wanted));
                try
                {
                    Guid major = MFMediaType_Audio, sub = MFAudioFormat_Float;
                    Guid kMajor = MF_MT_MAJOR_TYPE, kSub = MF_MT_SUBTYPE;
                    Check(wanted.SetGUID(ref kMajor, ref major));
                    Check(wanted.SetGUID(ref kSub, ref sub));
                    Check(reader.SetCurrentMediaType(FirstAudioStream, IntPtr.Zero, wanted), "décodage impossible");
                }
                finally
                {
                    Marshal.ReleaseComObject(wanted);
                }
                IMFMediaType actual;
                Check(reader.GetCurrentMediaType(FirstAudioStream, out actual));
                try
                {
                    Guid kCh = MF_MT_AUDIO_NUM_CHANNELS, kRate = MF_MT_AUDIO_SAMPLES_PER_SECOND;
                    Check(actual.GetUINT32(ref kCh, out channels));
                    Check(actual.GetUINT32(ref kRate, out rate));
                }
                finally
                {
                    Marshal.ReleaseComObject(actual);
                }
                if (channels < 1 || rate < 1000)
                    throw new InvalidDataException("format audio inattendu");

                var data = new List<float>(rate * channels * 10);
                long limit = (long)rate * channels * MaxSeconds;
                while (true)
                {
                    int stream, flags;
                    long time;
                    IMFSample sample;
                    Check(reader.ReadSample(FirstAudioStream, 0, out stream, out flags, out time, out sample), "lecture interrompue");
                    if (sample != null)
                    {
                        try
                        {
                            IMFMediaBuffer buffer;
                            Check(sample.ConvertToContiguousBuffer(out buffer));
                            try
                            {
                                IntPtr ptr;
                                int max, length;
                                Check(buffer.Lock(out ptr, out max, out length));
                                try
                                {
                                    var chunk = new float[length / 4];
                                    Marshal.Copy(ptr, chunk, 0, chunk.Length);
                                    data.AddRange(chunk);
                                }
                                finally
                                {
                                    buffer.Unlock();
                                }
                            }
                            finally
                            {
                                Marshal.ReleaseComObject(buffer);
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(sample);
                        }
                    }
                    if ((flags & EndOfStream) != 0)
                        break;
                    if (data.Count > limit)
                        throw new InvalidDataException("son trop long (plus de " + (MaxSeconds / 60) + " minutes)");
                }
                return data.ToArray();
            }
            finally
            {
                if (reader != null)
                    Marshal.ReleaseComObject(reader);
                MFShutdown();
            }
        }

        private static void Check(int hr, string message = null)
        {
            if (hr < 0)
                throw new InvalidDataException((message ?? "erreur de Media Foundation") + " (0x" + hr.ToString("X8") + ")");
        }

        private const int AllStreams = unchecked((int)0xFFFFFFFE);
        private const int FirstAudioStream = unchecked((int)0xFFFFFFFD);
        private const int EndOfStream = 0x2;

        private static readonly Guid MF_MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid MF_MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid MF_MT_AUDIO_NUM_CHANNELS = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a");
        private static readonly Guid MF_MT_AUDIO_SAMPLES_PER_SECOND = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
        private static readonly Guid MFMediaType_Audio = new Guid("73647561-0000-0010-8000-00AA00389B71");
        private static readonly Guid MFAudioFormat_Float = new Guid("00000003-0000-0010-8000-00AA00389B71");

        [DllImport("mfplat.dll")]
        private static extern int MFStartup(int version, int flags);

        [DllImport("mfplat.dll")]
        private static extern int MFShutdown();

        [DllImport("mfplat.dll")]
        private static extern int MFCreateMediaType(out IMFMediaType type);

        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
        private static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IMFSourceReader reader);

        // Interfaces COM : seules les méthodes utilisées ont une vraie signature, les autres réservent
        // leur place dans la table virtuelle (jamais appelées).
        [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFSourceReader
        {
            [PreserveSig] int GetStreamSelection(int stream, [MarshalAs(UnmanagedType.Bool)] out bool selected);
            [PreserveSig] int SetStreamSelection(int stream, [MarshalAs(UnmanagedType.Bool)] bool selected);
            [PreserveSig] int GetNativeMediaType(int stream, int index, out IMFMediaType type);
            [PreserveSig] int GetCurrentMediaType(int stream, out IMFMediaType type);
            [PreserveSig] int SetCurrentMediaType(int stream, IntPtr reserved, IMFMediaType type);
            [PreserveSig] int SetCurrentPosition(ref Guid format, IntPtr position);
            [PreserveSig] int ReadSample(int stream, int control, out int actualStream, out int flags, out long timestamp, out IMFSample sample);
        }

        [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFMediaType
        {
            void A01(); void A02(); void A03(); void A04();
            [PreserveSig] int GetUINT32(ref Guid key, out int value);
            void A06(); void A07(); void A08(); void A09(); void A10(); void A11(); void A12(); void A13(); void A14(); void A15();
            void A16(); void A17(); void A18(); void A19(); void A20(); void A21();
            [PreserveSig] int SetGUID(ref Guid key, ref Guid value);
        }

        [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFSample
        {
            // IMFAttributes (30 méthodes)
            void A01(); void A02(); void A03(); void A04(); void A05(); void A06(); void A07(); void A08(); void A09(); void A10();
            void A11(); void A12(); void A13(); void A14(); void A15(); void A16(); void A17(); void A18(); void A19(); void A20();
            void A21(); void A22(); void A23(); void A24(); void A25(); void A26(); void A27(); void A28(); void A29(); void A30();
            // IMFSample
            void S01(); void S02(); void S03(); void S04(); void S05(); void S06(); void S07(); void S08();
            [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
        }

        [ComImport, Guid("045FA593-8799-42b8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFMediaBuffer
        {
            [PreserveSig] int Lock(out IntPtr buffer, out int maxLength, out int currentLength);
            [PreserveSig] int Unlock();
        }
    }
}
