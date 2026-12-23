using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace MuteController
{
    /// <summary>Tiene aperto il microfono delle cuffie (o quello predefinito), senza conservare l'audio.</summary>
    sealed class Microphone : IDisposable
    {
        readonly IntPtr handle;
        public string Description { get; } = L.T("predefinito", "default");

        public Microphone(List<string> deviceNames, string headset)
        {
            int device = -1;
            for (int i = 0; i < waveInGetNumDevs(); i++)
            {
                if (waveInGetDevCaps((IntPtr)i, out Caps caps, Marshal.SizeOf(typeof(Caps))) != 0 || caps.Name.Length == 0) continue;
                // winmm tronca i nomi a 31 caratteri: confronto con quelli completi.
                string full = deviceNames.FirstOrDefault(n => n.StartsWith(caps.Name, StringComparison.Ordinal));
                if (headset.Length == 0 || full == null || full.IndexOf(headset, StringComparison.OrdinalIgnoreCase) < 0) continue;
                device = i;
                Description = full;
            }
            var format = new WaveFormat { Tag = 1, Channels = 1, Rate = 16000, Bytes = 32000, Align = 2, Bits = 16 };
            int result = waveInOpen(out handle, device, ref format, IntPtr.Zero, IntPtr.Zero, 0);
            if (result != 0) throw new InvalidOperationException(L.T("Impossibile aprire il microfono (codice ", "Cannot open the microphone (code ") + result + ").");
            waveInStart(handle);
        }

        public static bool Available => waveInGetNumDevs() > 0;

        public void Dispose() { waveInReset(handle); waveInClose(handle); }

        [StructLayout(LayoutKind.Sequential, Pack = 2)] struct WaveFormat { public short Tag, Channels; public int Rate, Bytes; public short Align, Bits, Extra; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        struct Caps
        {
            public short Manufacturer, Product; public int Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            public int Formats; public short Channels, Reserved;
        }
        [DllImport("winmm.dll")] static extern int waveInGetNumDevs();
        [DllImport("winmm.dll", EntryPoint = "waveInGetDevCapsW", CharSet = CharSet.Unicode)] static extern int waveInGetDevCaps(IntPtr id, out Caps caps, int size);
        [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, int id, ref WaveFormat f, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);
    }
}
