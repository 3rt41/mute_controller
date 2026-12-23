using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MuteController
{
    /// <summary>
    /// Dichiara alle cuffie Bluetooth che c'è una call (HID telephony, LED "Off-Hook"). In modalità
    /// telefono le cuffie possono inviare i pulsanti solo se sanno di essere in chiamata; la
    /// pressione torna come cambio dell'hook switch, letto da RawButtons. Metodi da thread pool.
    /// </summary>
    sealed class CallControl : IDisposable
    {
        readonly object gate = new object();
        readonly List<SafeFileHandle> devices = new List<SafeFileHandle>();
        bool disposed;

        volatile bool found;
        public bool Found => found;

        /// <summary>Descrizione dei dispositivi di controllo chiamate presenti, per registro e diagnosi.</summary>
        public static List<string> Describe()
        {
            var paths = Paths();
            return paths.Count == 0 ? new List<string> { L.T("nessuno", "none") } : paths.ConvertAll(p => (IsUsb(p) ? L.T("[USB, ignorato] ", "[USB, ignored] ") : "") + p);
        }

        public void Start()
        {
            lock (gate)
            {
                if (disposed) return;
                foreach (var old in devices) old.Dispose(); // riaperti: dopo una riconnessione non valgono più
                devices.Clear();
                foreach (string path in Paths())
                {
                    if (IsUsb(path)) continue; // cuffie USB: non sono le nostre
                    var h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                    if (h.IsInvalid) { Log.Write(L.T("Controllo chiamate non apribile (", "Cannot open call control (") + Marshal.GetLastWin32Error() + "): " + path); continue; }
                    if (Declare(h)) { devices.Add(h); Log.Write(L.T("Call segnalata alle cuffie: ", "Call signalled to the headset: ") + path); }
                    else h.Dispose();
                }
                found = devices.Count > 0;
                if (!found) { if (!explained) Log.Write(L.T("Nessun controllo chiamate Bluetooth utilizzabile. In Windows: ", "No usable Bluetooth call control. In Windows: ") + Registered()); explained = true; }
            }
        }

        static bool explained;

        /// <summary>Telefonia Bluetooth registrata in Windows: dice se manca il dispositivo o solo il suo uso.</summary>
        static string Registered()
        {
            using (var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\BTHHFENUM"))
            {
                string[] names = root?.GetSubKeyNames() ?? new string[0];
                return names.Length == 0 ? L.T("nessun dispositivo di telefonia", "no telephony device") : string.Join(", ", names);
            }
        }

        /// <summary>Dopo una pressione la cuffia considera chiusa la call: va dichiarata di nuovo.</summary>
        public void Renew()
        {
            lock (gate)
                foreach (var h in devices)
                {
                    bool closed = Signal(h, false), opened = Signal(h, true);
                    Log.Write(L.T("Call ridichiarata alle cuffie", "Call signalled again to the headset") + (closed && opened ? "" : L.T(" (rifiutata)", " (rejected)")));
                }
        }

        /// <summary>
        /// Le cuffie reagiscono al passaggio "nessuna call" -> "call": se era rimasta dichiarata (app
        /// terminata a metà call), dichiararla di nuovo non avrebbe effetto. La pausa rende visibile il passaggio.
        /// </summary>
        static bool Declare(SafeFileHandle device)
        {
            Signal(device, false);
            Thread.Sleep(150);
            return Signal(device, true);
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                foreach (var h in devices) { Signal(h, false); h.Dispose(); }
                devices.Clear();
            }
        }

        static bool Signal(SafeFileHandle device, bool inCall)
        {
            if (!HidD_GetPreparsedData(device, out IntPtr data)) return false;
            try
            {
                var caps = new ushort[32]; // HIDP_CAPS: [3] = lunghezza del report di output
                if (HidP_GetCaps(data, caps) != Success || caps[3] == 0) { Log.Write(L.T("Controllo chiamate senza output", "Call control without output")); return false; }
                var report = new byte[caps[3]];
                var usage = new ushort[] { 0x17 }; // LED page, Off-Hook
                int n = 1;
                // Con il primo byte a zero HidP inserisce da sé il report ID corretto.
                int status = HidP_SetUsages(1, 0x08, 0, usage, ref n, data, report, report.Length);
                if (status != Success) { Log.Write(L.T("LED Off-Hook non disponibile: 0x", "Off-Hook LED unavailable: 0x") + status.ToString("X8")); return false; }
                if (!inCall) { byte id = report[0]; Array.Clear(report, 0, report.Length); report[0] = id; }
                if (HidD_SetOutputReport(device, report, report.Length) || WriteFile(device, report, report.Length, out _, IntPtr.Zero)) return true;
                Log.Write(L.T("Segnalazione call rifiutata: ", "Call signal rejected: ") + Marshal.GetLastWin32Error());
                return false;
            }
            finally { HidD_FreePreparsedData(data); }
        }

        static bool IsUsb(string path) => path.IndexOf("#VID_", StringComparison.OrdinalIgnoreCase) >= 0;

        static List<string> Paths()
        {
            var paths = new List<string>();
            int count = 0, size = Marshal.SizeOf(typeof(RawDevice));
            GetRawInputDeviceList(null, ref count, size);
            if (count <= 0) return paths;
            var list = new RawDevice[count + 8];
            count = list.Length;
            int got = GetRawInputDeviceList(list, ref count, size);
            for (int i = 0; i < got; i++)
            {
                if (list[i].Type != 2) continue;
                var info = new int[8]; // RID_DEVICE_INFO: [5] = usage page (16 bit bassi) e usage
                int bytes = info[0] = 32;
                if (GetRawInputDeviceInfo(list[i].Handle, 0x2000000B, info, ref bytes) <= 0 || (info[5] & 0xFFFF) != 0x0B) continue;
                var name = new StringBuilder(1024);
                int chars = name.Capacity;
                if (GetRawInputDeviceInfo(list[i].Handle, 0x20000007, name, ref chars) > 0) paths.Add(name.ToString());
            }
            return paths;
        }

        const int Success = 0x00110000;
        [StructLayout(LayoutKind.Sequential)] struct RawDevice { public IntPtr Handle; public int Type; }
        [DllImport("user32.dll", SetLastError = true)] static extern int GetRawInputDeviceList([Out] RawDevice[] list, ref int count, int size);
        [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")] static extern int GetRawInputDeviceInfo(IntPtr h, uint cmd, [In, Out] int[] data, ref int size);
        [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", CharSet = CharSet.Unicode)] static extern int GetRawInputDeviceInfo(IntPtr h, uint cmd, StringBuilder data, ref int size);
        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string path, uint access, int share, IntPtr sec, int mode, int flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(SafeFileHandle h, byte[] data, int size, out int written, IntPtr o);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_SetOutputReport(SafeFileHandle h, byte[] report, int size);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, [Out] ushort[] caps);
        [DllImport("hid.dll")] static extern int HidP_SetUsages(int type, ushort page, ushort collection, ushort[] usages, ref int n, IntPtr data, byte[] report, int size);
    }
}
