using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using GameAudioFollow.Interop;

namespace GameAudioFollow.Audio
{
    // Prévient dès qu'une application ouvre une session audio sur une des sorties suivies (IAudioSessionNotification),
    // pour régler son volume avant qu'elle ne joue au lieu d'attendre la passe suivante.
    // Sync et Dispose : toujours depuis le même fil (MTA). Le rappel arrive sur un fil de Windows.
    internal sealed class SessionWatcher : IDisposable
    {
        private sealed class Watch
        {
            public object Manager;
            public IntPtr Callback;
        }

        private readonly Dictionary<string, Watch> watches = new Dictionary<string, Watch>(StringComparer.OrdinalIgnoreCase);
        private readonly AudioSessionNotification callback;

        public SessionWatcher(Action created)
        {
            callback = new AudioSessionNotification(created);
        }

        public void Sync(IMMDeviceEnumerator enumerator, List<AudioDeviceInfo> devices)
        {
            foreach (string gone in watches.Keys.Where(id => !devices.Any(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))).ToList())
            {
                Stop(watches[gone]);
                watches.Remove(gone);
            }
            foreach (AudioDeviceInfo device in devices)
                if (!watches.ContainsKey(device.Id))
                {
                    Watch watch = Start(enumerator, device.Id);
                    if (watch != null)
                        watches[device.Id] = watch;
                }
        }

        private Watch Start(IMMDeviceEnumerator enumerator, string id)
        {
            IMMDevice device;
            if (enumerator.GetDevice(id, out device) < 0 || device == null)
                return null;
            object managerObject = null;
            IntPtr pointer = IntPtr.Zero;
            bool registered = false;
            try
            {
                Guid iid = typeof(IAudioSessionManager2).GUID;
                if (device.Activate(ref iid, 0x17 /* CLSCTX_ALL */, IntPtr.Zero, out managerObject) < 0 || managerObject == null)
                    return null;
                var manager = (IAudioSessionManager2)managerObject;
                pointer = Marshal.GetComInterfaceForObject(callback, typeof(IAudioSessionNotification));
                if (manager.RegisterSessionNotification(pointer) < 0)
                    return null;
                registered = true;
                // Windows n'envoie les rappels qu'après une première énumération des sessions.
                IAudioSessionEnumerator sessions;
                if (manager.GetSessionEnumerator(out sessions) >= 0 && sessions != null)
                {
                    int count;
                    sessions.GetCount(out count);
                    Marshal.ReleaseComObject(sessions);
                }
                return new Watch { Manager = managerObject, Callback = pointer };
            }
            finally
            {
                if (!registered)
                {
                    if (pointer != IntPtr.Zero)
                        Marshal.Release(pointer);
                    if (managerObject != null)
                        Marshal.ReleaseComObject(managerObject);
                }
                Marshal.ReleaseComObject(device);
            }
        }

        private static void Stop(Watch watch)
        {
            ((IAudioSessionManager2)watch.Manager).UnregisterSessionNotification(watch.Callback);
            Marshal.Release(watch.Callback);
            Marshal.ReleaseComObject(watch.Manager);
        }

        public void Dispose()
        {
            foreach (Watch watch in watches.Values)
                Stop(watch);
            watches.Clear();
        }
    }

    // Public : nécessaire pour être appelé par COM. Ne fait que prévenir (jamais d'appel audio ici).
    [ComVisible(true)]
    public sealed class AudioSessionNotification : IAudioSessionNotification
    {
        private readonly Action created;

        internal AudioSessionNotification(Action created)
        {
            this.created = created;
        }

        public int OnSessionCreated(IntPtr newSession)
        {
            try { created(); } catch (Exception) { }
            return 0;
        }
    }
}
