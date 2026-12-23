using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MuteController
{
    /// <summary>Hook di tastiera: vede i tasti multimediali e può impedirne la propagazione.</summary>
    sealed class KeyboardHook : IDisposable
    {
        static readonly Dictionary<int, string> Keys = new Dictionary<int, string>
            { { 0xB0, "next" }, { 0xB1, "previous" }, { 0xB2, "stop" }, { 0xB3, "playpause" } };

        readonly HookProc proc; // riferimento tenuto vivo: lo usa codice nativo
        readonly Func<string, bool> onButton;
        readonly HashSet<int> swallowed = new HashSet<int>();
        IntPtr hook;

        /// <param name="onButton">Restituisce true per non far arrivare il tasto alle altre app.</param>
        public KeyboardHook(Func<string, bool> onButton)
        {
            this.onButton = onButton;
            proc = Callback;
            hook = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, proc, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero) throw new Win32Exception();
        }

        IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                int vk = Marshal.ReadInt32(lParam);
                if (Keys.TryGetValue(vk, out string id))
                {
                    int msg = wParam.ToInt32();
                    if (msg == 0x100 || msg == 0x104)
                    {
                        if (onButton(id)) { swallowed.Add(vk); return (IntPtr)1; }
                    }
                    else if (swallowed.Remove(vk)) return (IntPtr)1;
                }
            }
            return CallNextHookEx(hook, code, wParam, lParam);
        }

        public void Dispose()
        {
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }

        delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc p, IntPtr mod, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int c, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string n);
    }

    /// <summary>Legge i pulsanti HID "consumer" (0x0C) e "telephony" (0x0B), anche in background.</summary>
    sealed class RawButtons : NativeWindow, IDisposable
    {
        readonly Action<string> onButton;
        readonly Dictionary<string, HashSet<uint>> pressed = new Dictionary<string, HashSet<uint>>();
        static readonly int HeaderSize = 8 + 2 * IntPtr.Size;

        public RawButtons(Action<string> onButton)
        {
            this.onButton = onButton;
            CreateHandle(new CreateParams { Caption = "MuteController" });
            var devices = new[]
            {
                new RawInputDevice { Page = 0x0C, Usage = 1, Flags = 0x100 /* INPUTSINK */, Target = Handle },
                new RawInputDevice { Page = 0x0B, Usage = 0, Flags = 0x120 /* INPUTSINK | PAGEONLY */, Target = Handle },
            };
            if (!RegisterRawInputDevices(devices, devices.Length, Marshal.SizeOf(typeof(RawInputDevice))))
                throw new Win32Exception();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0xFF /* WM_INPUT */)
            {
                try { Read(m.LParam); }
                catch (Exception e) { Log.Write("Raw input: " + e.Message); }
            }
            base.WndProc(ref m);
        }

        void Read(IntPtr handle)
        {
            int size = 0;
            GetRawInputData(handle, 0x10000003, IntPtr.Zero, ref size, HeaderSize);
            if (size <= HeaderSize + 8) return;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (GetRawInputData(handle, 0x10000003, buffer, ref size, HeaderSize) != size) return;
                if (Marshal.ReadInt32(buffer) != 2 /* RIM_TYPEHID */) return;
                IntPtr device = Marshal.ReadIntPtr(buffer, 8);
                int length = Marshal.ReadInt32(buffer, HeaderSize);
                int count = Marshal.ReadInt32(buffer, HeaderSize + 4);
                for (int i = 0; i < count; i++)
                    Report(device, buffer + HeaderSize + 8 + i * length, length);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        void Report(IntPtr device, IntPtr report, int length)
        {
            const uint Preparsed = 0x20000005;
            int size = 0;
            GetRawInputDeviceInfo(device, Preparsed, IntPtr.Zero, ref size);
            if (size <= 0) return;
            IntPtr data = Marshal.AllocHGlobal(size);
            try
            {
                if (GetRawInputDeviceInfo(device, Preparsed, data, ref size) <= 0) return;
                int n = HidP_MaxUsageListLength(0, 0, data);
                if (n <= 0) return;
                var usages = new uint[n]; // USAGE_AND_PAGE: usage nei 16 bit bassi, page negli alti
                if (HidP_GetUsagesEx(0, 0, usages, ref n, data, report, length) != 0x00110000) return;

                string key = device + ":" + Marshal.ReadByte(report);
                pressed.TryGetValue(key, out var before);
                var now = new HashSet<uint>(usages.Take(n));
                pressed[key] = now;
                bool telephony = IsTelephony(device);
                if (telephony)
                {
                    var bytes = new byte[length];
                    Marshal.Copy(report, bytes, 0, length);
                    Log.Write(L.T("Comando grezzo telefono: ", "Raw phone command: ") + BitConverter.ToString(bytes));
                }
                foreach (uint u in now) if (before == null || !before.Contains(u)) onButton(Describe(u));
                // Lo sgancio (hook switch) è uno stato, non un impulso: conta anche il rilascio.
                bool wasOffHook = before != null ? before.Contains(HookSwitch) : now.Count == 0 && telephony;
                if (wasOffHook && !now.Contains(HookSwitch)) onButton("hid:000B:0020:off");
            }
            finally { Marshal.FreeHGlobal(data); }
        }

        const uint HookSwitch = 0x000B0020;

        static bool IsTelephony(IntPtr device)
        {
            IntPtr info = Marshal.AllocHGlobal(32); // RID_DEVICE_INFO, usage page a offset 20
            try
            {
                int size = 32;
                Marshal.WriteInt32(info, 32);
                return GetRawInputDeviceInfo(device, 0x2000000B, info, ref size) > 0 && Marshal.ReadInt16(info, 20) == 0x0B;
            }
            finally { Marshal.FreeHGlobal(info); }
        }

        static string Describe(uint usage)
        {
            switch (usage)
            {
                case 0x000C00CD: return "playpause";
                case 0x000C00B0: return "play";
                case 0x000C00B1: return "pause";
                case 0x000C00B5: return "next";
                case 0x000C00B6: return "previous";
                case 0x000C00B7: return "stop";
                case 0x000C00E9: case 0x000C00EA: case 0x000C00E2: return "volume";
                default: return $"hid:{usage >> 16:X4}:{usage & 0xFFFF:X4}";
            }
        }

        public void Dispose() => DestroyHandle();

        [StructLayout(LayoutKind.Sequential)] struct RawInputDevice { public ushort Page, Usage; public int Flags; public IntPtr Target; }
        [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices(RawInputDevice[] d, int n, int size);
        [DllImport("user32.dll")] static extern int GetRawInputData(IntPtr h, uint cmd, IntPtr data, ref int size, int header);
        [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")] static extern int GetRawInputDeviceInfo(IntPtr h, uint cmd, IntPtr data, ref int size);
        [DllImport("hid.dll")] static extern int HidP_MaxUsageListLength(int type, ushort page, IntPtr preparsed);
        [DllImport("hid.dll")] static extern int HidP_GetUsagesEx(int type, ushort collection, [In, Out] uint[] list, ref int n, IntPtr preparsed, IntPtr report, int length);
    }
}
