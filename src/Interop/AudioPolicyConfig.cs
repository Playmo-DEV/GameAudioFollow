using System;
using System.Runtime.InteropServices;

namespace GameAudioFollow.Interop
{
    // Accès à la fabrique WinRT interne "Windows.Media.Internal.AudioPolicyConfig".
    // C'est l'API NON DOCUMENTÉE utilisée par Paramètres > Son > Mélangeur de volume
    // (et par EarTrumpet / SoundVolumeView) pour la préférence de sortie par application.
    //
    // Disposition de la vtable (identique pour les deux IID connus) :
    //   0-2   IUnknown
    //   3-5   IInspectable
    //   6-24  19 méthodes non utilisées (volume groups, ringer, chat app...)
    //   25    SetPersistedDefaultAudioEndpoint(UINT32 pid, EDataFlow, ERole, HSTRING deviceId)
    //   26    GetPersistedDefaultAudioEndpoint(UINT32 pid, EDataFlow, ERole, HSTRING* deviceId)
    //   27    ClearAllPersistedApplicationDefaultEndpoints()  -> volontairement JAMAIS appelée
    //
    // Cette application n'utilise que EDataFlow.Render : aucune entrée / micro n'est touchée.
    internal sealed class AudioPolicyConfig : IDisposable
    {
        private const string ClassName = "Windows.Media.Internal.AudioPolicyConfig";
        private const string MmDevApiPrefix = @"\\?\SWD#MMDEVAPI#";
        private const string RenderInterfaceSuffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
        private const int SlotSetPersisted = 25;
        private const int SlotGetPersisted = 26;

        private static readonly Guid Iid21H2 = new Guid("ab3d4648-e242-459f-b02f-541c70306324");
        private static readonly Guid IidDownlevel = new Guid("2a59116d-6c4f-45e0-a74f-707e3fef9258");

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetPersistedFn(IntPtr self, uint processId, EDataFlow flow, ERole role, IntPtr deviceId);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetPersistedFn(IntPtr self, uint processId, EDataFlow flow, ERole role, out IntPtr deviceId);

        private IntPtr factory;
        private readonly SetPersistedFn setPersisted;
        private readonly GetPersistedFn getPersisted;

        public string Description { get; private set; }

        private AudioPolicyConfig(IntPtr factory, string description)
        {
            this.factory = factory;
            Description = description;
            IntPtr vtable = Marshal.ReadIntPtr(factory);
            setPersisted = (SetPersistedFn)Marshal.GetDelegateForFunctionPointer(
                Marshal.ReadIntPtr(vtable, SlotSetPersisted * IntPtr.Size), typeof(SetPersistedFn));
            getPersisted = (GetPersistedFn)Marshal.GetDelegateForFunctionPointer(
                Marshal.ReadIntPtr(vtable, SlotGetPersisted * IntPtr.Size), typeof(GetPersistedFn));
        }

        public static AudioPolicyConfig TryCreate(out string error)
        {
            error = null;
            IntPtr className;
            int hr = NativeMethods.WindowsCreateString(ClassName, ClassName.Length, out className);
            if (hr < 0)
            {
                error = "WindowsCreateString a échoué (0x" + hr.ToString("X8") + ")";
                return null;
            }
            try
            {
                var candidates = new[]
                {
                    new { Iid = Iid21H2, Name = "IAudioPolicyConfig (Windows 10 21H2+ / Windows 11)" },
                    new { Iid = IidDownlevel, Name = "IAudioPolicyConfig (Windows 10 1803-21H1)" }
                };
                foreach (var candidate in candidates)
                {
                    Guid iid = candidate.Iid;
                    IntPtr ptr;
                    hr = NativeMethods.RoGetActivationFactory(className, ref iid, out ptr);
                    if (hr >= 0 && ptr != IntPtr.Zero)
                        return new AudioPolicyConfig(ptr, candidate.Name);
                }
                error = "Fabrique AudioPolicyConfig introuvable (dernier HRESULT 0x" + hr.ToString("X8") +
                        "). Windows 10 1803 ou plus récent requis.";
                return null;
            }
            finally
            {
                NativeMethods.WindowsDeleteString(className);
            }
        }

        // mmDeviceId = identifiant IMMDevice ("{0.0.0.00000000}.{guid}") ou null pour "Par défaut".
        // Écrit les rôles Console et Multimedia, comme le fait la page Paramètres de Windows.
        public int SetRenderEndpoint(uint processId, string mmDeviceId)
        {
            IntPtr hstring = IntPtr.Zero;
            if (!string.IsNullOrEmpty(mmDeviceId))
            {
                string packed = MmDevApiPrefix + mmDeviceId + RenderInterfaceSuffix;
                int createHr = NativeMethods.WindowsCreateString(packed, packed.Length, out hstring);
                if (createHr < 0)
                    return createHr;
            }
            try
            {
                int hr = setPersisted(factory, processId, EDataFlow.Render, ERole.Console, hstring);
                if (hr < 0)
                    return hr;
                return setPersisted(factory, processId, EDataFlow.Render, ERole.Multimedia, hstring);
            }
            finally
            {
                if (hstring != IntPtr.Zero)
                    NativeMethods.WindowsDeleteString(hstring);
            }
        }

        // Renvoie null dans mmDeviceId si l'application suit la sortie par défaut.
        public int GetRenderEndpoint(uint processId, out string mmDeviceId)
        {
            return GetEndpoint(processId, EDataFlow.Render, out mmDeviceId);
        }

        // Lecture seule. Capture sert uniquement à vérifier qu'une entrée (micro) n'a jamais été modifiée :
        // l'application n'écrit QUE des sorties (Render).
        public int GetEndpoint(uint processId, EDataFlow flow, out string mmDeviceId)
        {
            mmDeviceId = null;
            IntPtr hstring;
            int hr = getPersisted(factory, processId, flow, ERole.Console, out hstring);
            if (hr < 0)
                return hr;
            try
            {
                mmDeviceId = Unpack(NativeMethods.HStringToString(hstring));
                return hr;
            }
            finally
            {
                if (hstring != IntPtr.Zero)
                    NativeMethods.WindowsDeleteString(hstring);
            }
        }

        private static string Unpack(string interfacePath)
        {
            if (string.IsNullOrEmpty(interfacePath))
                return null;
            string id = interfacePath;
            if (id.StartsWith(MmDevApiPrefix, StringComparison.OrdinalIgnoreCase))
            {
                id = id.Substring(MmDevApiPrefix.Length);
                int suffix = id.LastIndexOf('#');
                if (suffix > 0)
                    id = id.Substring(0, suffix);
            }
            return id;
        }

        public void Dispose()
        {
            if (factory != IntPtr.Zero)
            {
                Marshal.Release(factory);
                factory = IntPtr.Zero;
            }
        }
    }
}
