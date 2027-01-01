using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace GameAudioFollow.Interop
{
    // Interface COM non documentée IPolicyConfig (CPolicyConfigClient), utilisée par le panneau Son de
    // Windows pour lire/écrire les propriétés d'un périphérique. Vtable : IUnknown (0-2), 8 méthodes non
    // utilisées (3-10), GetPropertyValue (11), SetPropertyValue (12), SetDefaultEndpoint (13, JAMAIS appelée).
    // Signature vérifiée sous Windows 11 : (deviceId, BOOL bFxStore, PROPERTYKEY*, PROPVARIANT*).
    internal sealed class PolicyConfig : IDisposable
    {
        [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
        private class PolicyConfigClient
        {
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int PropertyFn(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string deviceId, int fxStore,
                                        ref PropertyKey key, ref PropVariant value);

        private static readonly Guid IidPolicyConfig = new Guid("F8679F50-850A-41CF-9C72-430F290290C8");
        private const int SlotGetProperty = 11;
        private const int SlotSetProperty = 12;

        private object instance;
        private IntPtr pointer;
        private readonly PropertyFn getProperty;
        private readonly PropertyFn setProperty;

        private PolicyConfig(object instance, IntPtr pointer)
        {
            this.instance = instance;
            this.pointer = pointer;
            IntPtr vtable = Marshal.ReadIntPtr(pointer);
            getProperty = (PropertyFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtable, SlotGetProperty * IntPtr.Size), typeof(PropertyFn));
            setProperty = (PropertyFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtable, SlotSetProperty * IntPtr.Size), typeof(PropertyFn));
        }

        public static PolicyConfig TryCreate(out string error)
        {
            error = null;
            try
            {
                object obj = new PolicyConfigClient();
                IntPtr unknown = Marshal.GetIUnknownForObject(obj);
                try
                {
                    Guid iid = IidPolicyConfig;
                    IntPtr ptr;
                    int hr = Marshal.QueryInterface(unknown, ref iid, out ptr);
                    if (hr < 0)
                    {
                        error = "IPolicyConfig indisponible (0x" + hr.ToString("X8") + ")";
                        return null;
                    }
                    return new PolicyConfig(obj, ptr);
                }
                finally
                {
                    Marshal.Release(unknown);
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        // L'appelant doit libérer la valeur avec NativeMethods.PropVariantClear.
        public int Get(string deviceId, PropertyKey key, out PropVariant value)
        {
            value = new PropVariant();
            return getProperty(pointer, deviceId, 0, ref key, ref value);
        }

        public int Set(string deviceId, PropertyKey key, ref PropVariant value)
        {
            return setProperty(pointer, deviceId, 0, ref key, ref value);
        }

        public void Dispose()
        {
            if (pointer != IntPtr.Zero)
            {
                Marshal.Release(pointer);
                pointer = IntPtr.Zero;
            }
            if (instance != null)
            {
                Marshal.ReleaseComObject(instance);
                instance = null;
            }
        }
    }

    // "Écouter ce périphérique" (Son > Enregistrement > Propriétés > Écouter) d'un périphérique d'ENTRÉE.
    // Quand l'écoute est active, Windows lit l'entrée sur une sortie depuis svchost.exe (service audio).
    //   {24dbb0fc-...},0 : VT_LPWSTR identifiant de la sortie ("Lire sur ce périphérique"), vide = sortie par défaut
    //   {24dbb0fc-...},1 : VT_BOOL écoute activée
    // Vérifié sous Windows 11 : écriture sans droits administrateur ; la nouvelle sortie est prise en compte
    // après avoir désactivé puis réactivé l'écoute.
    internal static class ListenControl
    {
        private static readonly Guid Fmt = new Guid("24dbb0fc-9311-4b3d-9cf0-18ff155639d4");
        private static readonly PropertyKey TargetKey = new PropertyKey(Fmt, 0);
        private static readonly PropertyKey EnabledKey = new PropertyKey(Fmt, 1);
        private const ushort VT_BOOL = 11;
        private const ushort VT_LPWSTR = 31;

        public static bool IsEnabled(PolicyConfig policy, string captureId)
        {
            PropVariant value;
            if (policy.Get(captureId, EnabledKey, out value) < 0)
                return false;
            try
            {
                return value.VarType == VT_BOOL && (short)value.Value.ToInt64() != 0;
            }
            finally
            {
                NativeMethods.PropVariantClear(ref value);
            }
        }

        // Identifiant de la sortie d'écoute, ou null si c'est la sortie par défaut de Windows.
        public static string GetTarget(PolicyConfig policy, string captureId)
        {
            PropVariant value;
            if (policy.Get(captureId, TargetKey, out value) < 0)
                return null;
            try
            {
                string id = value.VarType == VT_LPWSTR ? Marshal.PtrToStringUni(value.Value) : null;
                return string.IsNullOrEmpty(id) ? null : id;
            }
            finally
            {
                NativeMethods.PropVariantClear(ref value);
            }
        }

        public static int SetEnabled(PolicyConfig policy, string captureId, bool enabled)
        {
            var value = new PropVariant { VarType = VT_BOOL, Value = new IntPtr(enabled ? 0xFFFF : 0) };
            return policy.Set(captureId, EnabledKey, ref value);
        }

        // Change la sortie d'écoute (null = sortie par défaut) puis relance l'écoute si elle est active.
        public static int Retarget(PolicyConfig policy, string captureId, string renderId)
        {
            var value = new PropVariant();
            if (!string.IsNullOrEmpty(renderId))
            {
                value.VarType = VT_LPWSTR;
                value.Value = Marshal.StringToCoTaskMemUni(renderId);
            }
            int hr;
            try
            {
                hr = policy.Set(captureId, TargetKey, ref value);
            }
            finally
            {
                if (value.Value != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(value.Value);
            }
            if (hr < 0 || !IsEnabled(policy, captureId))
                return hr;
            SetEnabled(policy, captureId, false);
            Thread.Sleep(300);
            return SetEnabled(policy, captureId, true);
        }

        // Extrait l'identifiant (GUID) d'un périphérique d'entrée de l'identifiant d'une session d'écoute :
        // "...\svchost.exe%b{429EB88D-...}" -> "429EB88D-...".
        public static string CaptureGuidFromSession(string sessionIdentifier)
        {
            if (string.IsNullOrEmpty(sessionIdentifier))
                return null;
            const string marker = "svchost.exe%b{";
            int start = sessionIdentifier.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
                return null;
            start += marker.Length;
            int end = sessionIdentifier.IndexOf('}', start);
            return end > start ? sessionIdentifier.Substring(start, end - start) : null;
        }

        // "{0.0.1.00000000}.{429eb88d-...}" -> "429eb88d-...".
        public static string GuidOfEndpoint(string endpointId)
        {
            if (string.IsNullOrEmpty(endpointId))
                return null;
            int start = endpointId.LastIndexOf('{');
            int end = endpointId.LastIndexOf('}');
            return start >= 0 && end > start ? endpointId.Substring(start + 1, end - start - 1) : null;
        }
    }
}
