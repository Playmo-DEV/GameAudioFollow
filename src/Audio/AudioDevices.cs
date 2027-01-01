using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using GameAudioFollow.Interop;

namespace GameAudioFollow.Audio
{
    internal sealed class AudioDeviceInfo
    {
        public string Id;
        public string Name;
        public DeviceState State;
        // Type de périphérique (PKEY_AudioEndpoint_FormFactor) : 4 = micro, 5 = casque-micro, -1 = inconnu.
        public int FormFactor = -1;

        public const int FormFactorMicrophone = 4;
        public const int FormFactorHeadset = 5;

        // Un micro ou un casque-micro n'est jamais modifié par l'application.
        public bool IsMicrophone { get { return FormFactor == FormFactorMicrophone || FormFactor == FormFactorHeadset; } }
    }

    internal sealed class SessionInfo
    {
        public int ProcessId;
        public string DeviceId;
        public AudioSessionState State;
        // Identifiant de session Windows. Pour "Écouter ce périphérique" : "...\svchost.exe%b{GUID de l'entrée}".
        public string Identifier;
        // Identifiant unique de cette session-ci (change à chaque ouverture de l'application).
        public string Instance;
        // Session partagée "Sons système" de Windows (plusieurs processus, ProcessId = 0).
        public bool IsSystemSounds;
    }

    internal static class AudioDevices
    {
        private static string GetSessionIdentifier(IAudioSessionControl2 control, bool instance)
        {
            IntPtr raw;
            int hr = instance ? control.GetSessionInstanceIdentifier(out raw) : control.GetSessionIdentifier(out raw);
            if (hr < 0 || raw == IntPtr.Zero)
                return null;
            try
            {
                return Marshal.PtrToStringUni(raw);
            }
            finally
            {
                Marshal.FreeCoTaskMem(raw);
            }
        }

        private const int E_NOTFOUND = unchecked((int)0x80070490);
        private const uint CLSCTX_ALL = 0x17;
        private const int AUDCLNT_S_NO_SINGLE_PROCESS = 0x0889000D;
        private static readonly PropertyKey FriendlyNameKey =
            new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
        private static readonly PropertyKey FormFactorKey =
            new PropertyKey(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);
        private static readonly Guid IidAudioSessionManager2 = typeof(IAudioSessionManager2).GUID;

        public static IMMDeviceEnumerator CreateEnumerator()
        {
            return (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        }

        // Sortie par défaut de Windows (rôle Console = "Périphérique par défaut" dans le panneau Son).
        // Lecture seule : l'application ne modifie JAMAIS ce réglage.
        public static string GetDefaultRenderId(IMMDeviceEnumerator enumerator, ERole role)
        {
            IMMDevice device;
            int hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, role, out device);
            if (hr == E_NOTFOUND || hr < 0 || device == null)
                return null;
            try
            {
                string id;
                return device.GetId(out id) >= 0 ? id : null;
            }
            finally
            {
                Marshal.ReleaseComObject(device);
            }
        }

        public static List<AudioDeviceInfo> ListRender(IMMDeviceEnumerator enumerator, DeviceState mask)
        {
            return List(enumerator, EDataFlow.Render, mask);
        }

        // Entrées (enregistrement) : uniquement lues, sauf "Écouter ce périphérique" d'une entrée qui n'est pas un micro.
        public static List<AudioDeviceInfo> ListCapture(IMMDeviceEnumerator enumerator, DeviceState mask)
        {
            return List(enumerator, EDataFlow.Capture, mask);
        }

        private static List<AudioDeviceInfo> List(IMMDeviceEnumerator enumerator, EDataFlow flow, DeviceState mask)
        {
            var result = new List<AudioDeviceInfo>();
            IMMDeviceCollection collection;
            if (enumerator.EnumAudioEndpoints(flow, mask, out collection) < 0 || collection == null)
                return result;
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
                        var info = new AudioDeviceInfo();
                        device.GetId(out info.Id);
                        device.GetState(out info.State);
                        info.Name = GetFriendlyName(device) ?? info.Id;
                        info.FormFactor = GetFormFactor(device);
                        result.Add(info);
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
            return result;
        }

        private static int GetFormFactor(IMMDevice device)
        {
            IPropertyStore store;
            if (device.OpenPropertyStore(0 /* STGM_READ */, out store) < 0 || store == null)
                return -1;
            try
            {
                PropertyKey key = FormFactorKey;
                PropVariant value;
                if (store.GetValue(ref key, out value) < 0)
                    return -1;
                try
                {
                    return value.VarType == 19 /* VT_UI4 */ ? (int)value.Value.ToInt64() : -1;
                }
                finally
                {
                    NativeMethods.PropVariantClear(ref value);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }

        private static string GetFriendlyName(IMMDevice device)
        {
            IPropertyStore store;
            if (device.OpenPropertyStore(0 /* STGM_READ */, out store) < 0 || store == null)
                return null;
            try
            {
                PropertyKey key = FriendlyNameKey;
                PropVariant value;
                if (store.GetValue(ref key, out value) < 0)
                    return null;
                try
                {
                    return value.VarType == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.Value) : null;
                }
                finally
                {
                    NativeMethods.PropVariantClear(ref value);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }

        // Liste les sessions audio (une par processus et par périphérique) sur les sorties actives.
        // includeSystemSounds : ajoute la session partagée "Sons système" (IsSystemSounds, ProcessId = 0).
        public static List<SessionInfo> ListRenderSessions(IMMDeviceEnumerator enumerator, IEnumerable<AudioDeviceInfo> devices,
                                                           bool includeSystemSounds = false)
        {
            var result = new List<SessionInfo>();
            VisitRenderSessions(enumerator, devices, (info, volume) => result.Add(info), includeSystemSounds);
            return result;
        }

        // Parcourt les sessions (une par application et par périphérique) en donnant accès à leur volume.
        // Le volume n'est valable que pendant l'appel : il est libéré juste après.
        // La session "Sons système" n'appartient à aucun processus : elle n'est visitée que si includeSystemSounds
        // est vrai, avec ProcessId = 0 et IsSystemSounds = true (jamais routée par application, voir RoutingEngine).
        public static void VisitRenderSessions(IMMDeviceEnumerator enumerator, IEnumerable<AudioDeviceInfo> devices,
                                               Action<SessionInfo, ISimpleAudioVolume> visit, bool includeSystemSounds = false)
        {
            foreach (AudioDeviceInfo deviceInfo in devices)
            {
                IMMDevice device;
                if (enumerator.GetDevice(deviceInfo.Id, out device) < 0 || device == null)
                    continue;
                object managerObject = null;
                IAudioSessionEnumerator sessions = null;
                try
                {
                    Guid iid = IidAudioSessionManager2;
                    if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out managerObject) < 0 || managerObject == null)
                        continue;
                    var manager = (IAudioSessionManager2)managerObject;
                    if (manager.GetSessionEnumerator(out sessions) < 0 || sessions == null)
                        continue;
                    int count;
                    sessions.GetCount(out count);
                    for (int i = 0; i < count; i++)
                    {
                        IAudioSessionControl control;
                        if (sessions.GetSession(i, out control) < 0 || control == null)
                            continue;
                        try
                        {
                            var control2 = control as IAudioSessionControl2;
                            if (control2 == null)
                                continue;
                            bool systemSounds = control2.IsSystemSoundsSession() == 0; // S_OK = session "Sons système"
                            if (systemSounds && !includeSystemSounds)
                                continue;
                            uint pid;
                            int hr = control2.GetProcessId(out pid);
                            if (!systemSounds && (hr < 0 || hr == AUDCLNT_S_NO_SINGLE_PROCESS || pid == 0))
                                continue;
                            AudioSessionState state;
                            control2.GetState(out state);
                            visit(new SessionInfo
                            {
                                ProcessId = systemSounds ? 0 : (int)pid,
                                DeviceId = deviceInfo.Id,
                                State = state,
                                Identifier = GetSessionIdentifier(control2, false),
                                Instance = GetSessionIdentifier(control2, true),
                                IsSystemSounds = systemSounds
                            }, control as ISimpleAudioVolume);
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(control);
                        }
                    }
                }
                finally
                {
                    if (sessions != null)
                        Marshal.ReleaseComObject(sessions);
                    if (managerObject != null)
                        Marshal.ReleaseComObject(managerObject);
                    Marshal.ReleaseComObject(device);
                }
            }
        }
    }
}
