using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace MuteController
{
    sealed class AudioState
    {
        /// <summary>Un'app sta registrando dal microfono (= call in corso).</summary>
        public bool MicInUse;
        public bool HeadsetConnected;
        /// <summary>Tutti i microfoni in uso sono disattivati, da noi o dalle cuffie stesse (HFP AT+VGM=0).</summary>
        public bool MicOff;
        /// <summary>Nomi dei microfoni in uso.</summary>
        public string MicNames = "";
    }

    /// <summary>Accesso a Core Audio. Va usato da thread MTA (thread pool).</summary>
    static class Audio
    {
        const int Render = 0, Capture = 1, All = 2;
        const int DeviceActive = 1, SessionActive = 1, ClsCtxAll = 23;
        static readonly object Gate = new object();
        /// <summary>Microfoni silenziati da noi, da riattivare a fine call.</summary>
        static readonly HashSet<string> MutedByUs = new HashSet<string>();

        public static AudioState GetState(string headsetName)
        {
            lock (Gate)
            {
                var state = new AudioState { HeadsetConnected = headsetName.Length == 0 };
                ForEachDevice(All, d =>
                {
                    if (!state.HeadsetConnected)
                        state.HeadsetConnected = Name(d).IndexOf(headsetName, StringComparison.OrdinalIgnoreCase) >= 0;
                });
                bool anyOn = false;
                ForEachDevice(Capture, d =>
                {
                    if (!HasActiveSession(d)) return;
                    state.MicInUse = true;
                    state.MicNames += (state.MicNames == "" ? "" : ", ") + Name(d);
                    anyOn |= WithVolume(d, v =>
                    {
                        Check(v.GetMute(out bool m));
                        Check(v.GetVolume(out float level));
                        return !m && level > 0;
                    });
                });
                state.MicOff = state.MicInUse && !anyOn;
                return state;
            }
        }

        /// <summary>Volume e mute, lato ascolto e lato microfono, delle sole cuffie.</summary>
        public static List<string> HeadsetLevels(string headsetName)
        {
            lock (Gate)
            {
                var levels = new List<string>();
                foreach (int flow in new[] { Render, Capture })
                    ForEachDevice(flow, d =>
                    {
                        string name = Name(d);
                        if (name.IndexOf(headsetName, StringComparison.OrdinalIgnoreCase) < 0) return;
                        levels.Add(WithVolume(d, v =>
                        {
                            Check(v.GetMute(out bool m));
                            Check(v.GetVolume(out float level));
                            return (flow == Render ? L.T("ascolto", "output") : L.T("microfono", "microphone")) + $" \"{name}\" volume {level:P0}" + (m ? L.T(" MUTO", " MUTED") : "");
                        }));
                    });
                return levels;
            }
        }

        public static List<string> DeviceNames()
        {
            lock (Gate)
            {
                var names = new List<string>();
                ForEachDevice(All, d => names.Add(Name(d)));
                return names;
            }
        }

        /// <summary>
        /// Inverte il mute dei microfoni in uso e di quello predefinito per le comunicazioni.
        /// Restituisce il nuovo stato, o null se non c'è alcun microfono.
        /// </summary>
        public static bool? ToggleMute()
        {
            lock (Gate)
            {
                string defaultId = DefaultCaptureId();
                var targets = new List<string>();
                bool allMuted = true;
                ForEachDevice(Capture, d =>
                {
                    string id = Id(d);
                    if (id != defaultId && !HasActiveSession(d)) return;
                    targets.Add(id);
                    allMuted &= WithVolume(d, v => { Check(v.GetMute(out bool m)); return m; });
                });
                if (targets.Count == 0) return null;
                bool mute = !allMuted;
                SetMute(targets, mute);
                return mute;
            }
        }

        /// <summary>Riattiva solo i microfoni che abbiamo silenziato noi.</summary>
        public static void RestoreMuted()
        {
            lock (Gate)
                if (MutedByUs.Count > 0) SetMute(MutedByUs.ToList(), false);
        }

        static void SetMute(List<string> ids, bool mute)
        {
            ForEachDevice(Capture, d =>
            {
                string id = Id(d);
                if (!ids.Contains(id)) return;
                WithVolume(d, v => { Check(v.SetMute(mute, IntPtr.Zero)); return true; });
                if (mute) MutedByUs.Add(id); else MutedByUs.Remove(id);
            });
        }

        static string DefaultCaptureId()
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try
            {
                if (en.GetDefaultAudioEndpoint(Capture, 2 /* eCommunications */, out IMMDevice d) != 0) return null;
                try { return Id(d); } finally { Release(d); }
            }
            finally { Release(en); }
        }

        static void ForEachDevice(int flow, Action<IMMDevice> action)
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDeviceCollection list = null;
            try
            {
                Check(en.EnumAudioEndpoints(flow, DeviceActive, out list));
                Check(list.GetCount(out int n));
                for (int i = 0; i < n; i++)
                {
                    if (list.Item(i, out IMMDevice d) != 0) continue;
                    // Un dispositivo Bluetooth può sparire a metà enumerazione: non deve bloccare gli altri.
                    try { action(d); }
                    catch (COMException e) { Log.WriteOnce(L.T("Dispositivo audio saltato: ", "Audio device skipped: ") + e.Message); }
                    finally { Release(d); }
                }
            }
            finally { Release(list); Release(en); }
        }

        static bool HasActiveSession(IMMDevice device)
        {
            Guid iid = typeof(IAudioSessionManager2).GUID;
            Check(device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object o));
            IAudioSessionEnumerator sessions = null;
            try
            {
                Check(((IAudioSessionManager2)o).GetSessionEnumerator(out sessions));
                Check(sessions.GetCount(out int n));
                for (int i = 0; i < n; i++)
                {
                    if (sessions.GetSession(i, out IAudioSessionControl s) != 0) continue;
                    try { if (s.GetState(out int state) == 0 && state == SessionActive) return true; }
                    finally { Release(s); }
                }
                return false;
            }
            finally { Release(sessions); Release(o); }
        }

        /// <summary>Misuratore del microfono delle cuffie, da chiudere con Close.</summary>
        internal static object OpenMeter(string headsetName)
        {
            object meter = null;
            lock (Gate)
                ForEachDevice(Capture, d =>
                {
                    if (meter != null || Name(d).IndexOf(headsetName, StringComparison.OrdinalIgnoreCase) < 0) return;
                    Guid iid = typeof(IAudioMeterInformation).GUID;
                    Check(d.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out meter));
                });
            return meter ?? throw new InvalidOperationException(L.T("microfono delle cuffie non trovato", "headset microphone not found"));
        }

        internal static float Peak(object meter)
        {
            Check(((IAudioMeterInformation)meter).GetPeakValue(out float peak));
            return peak;
        }

        static T WithVolume<T>(IMMDevice device, Func<IAudioEndpointVolume, T> f)
        {
            Guid iid = typeof(IAudioEndpointVolume).GUID;
            Check(device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object o));
            try { return f((IAudioEndpointVolume)o); } finally { Release(o); }
        }

        internal static Dictionary<string, object> OpenVolumes(string headsetName)
        {
            var open = new Dictionary<string, object>();
            lock (Gate)
                ForEachDevice(Render, d =>
                {
                    if (Name(d).IndexOf(headsetName, StringComparison.OrdinalIgnoreCase) < 0) return;
                    Guid iid = typeof(IAudioEndpointVolume).GUID;
                    Check(d.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object o));
                    open[Id(d)] = o;
                });
            return open;
        }

        internal static float Level(object volume)
        {
            Check(((IAudioEndpointVolume)volume).GetVolume(out float level));
            return level;
        }

        internal static void Close(object volume) => Release(volume);

        static string Id(IMMDevice d) { Check(d.GetId(out string id)); return id; }

        static string Name(IMMDevice d)
        {
            Check(d.OpenPropertyStore(0, out IPropertyStore store));
            try
            {
                var key = new PropertyKey { Fmt = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };
                Check(store.GetValue(ref key, out PropVariant v));
                try { return v.Type == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(v.Value) ?? "" : ""; }
                finally { PropVariantClear(ref v); }
            }
            finally { Release(store); }
        }

        static void Check(int hr) { if (hr < 0) throw new COMException("Core Audio 0x" + hr.ToString("X8"), hr); }
        static void Release(object o) { if (o != null) Marshal.ReleaseComObject(o); }

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant v);
        [StructLayout(LayoutKind.Sequential, Pack = 4)] struct PropertyKey { public Guid Fmt; public int Pid; }
        [StructLayout(LayoutKind.Sequential)] struct PropVariant { public ushort Type, R1, R2, R3; public IntPtr Value, Value2; }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

        // L'ordine dei metodi deve ricalcare la vtable COM; quelli "_x" sono segnaposto non usati.
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int Item(int index, out IMMDevice device);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }
        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int _1(out int count);
            [PreserveSig] int _2(int index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }
        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionManager2
        {
            [PreserveSig] int _1(IntPtr a, int b, IntPtr c);
            [PreserveSig] int _2(IntPtr a, int b, IntPtr c);
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        }
        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetSession(int index, out IAudioSessionControl session);
        }
        [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl
        {
            [PreserveSig] int GetState(out int state);
        }
        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float peak);
        }
        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            [PreserveSig] int _1(IntPtr n);
            [PreserveSig] int _2(IntPtr n);
            [PreserveSig] int _3(out int n);
            [PreserveSig] int _4(float f, IntPtr c);
            [PreserveSig] int _5(float f, IntPtr c);
            [PreserveSig] int _6(out float f);
            [PreserveSig] int GetVolume(out float scalar);
            [PreserveSig] int _8(int ch, float f, IntPtr c);
            [PreserveSig] int _9(int ch, float f, IntPtr c);
            [PreserveSig] int _10(int ch, out float f);
            [PreserveSig] int _11(int ch, out float f);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr c);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }
    }

    sealed class MicLevel : IDisposable
    {
        readonly object meter;
        public MicLevel(string headset) { meter = Audio.OpenMeter(headset); }
        public float Read() => Audio.Peak(meter);
        public void Dispose() => Audio.Close(meter);
    }

    /// <summary>Volume d'ascolto delle cuffie, tenuto aperto per letture frequenti.</summary>
    sealed class HeadsetVolumes : IDisposable
    {
        readonly Dictionary<string, object> open;
        public HeadsetVolumes(string headset) { open = Audio.OpenVolumes(headset); }
        public Dictionary<string, float> Read() => open.ToDictionary(p => p.Key, p => Audio.Level(p.Value));
        public void Dispose() { foreach (object o in open.Values) Audio.Close(o); }
    }
}
