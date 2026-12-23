using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;

namespace MuteController
{
    /// <summary>
    /// Riceve la pressione della rotella dal canale di configurazione delle cuffie (RFCOMM, lo stesso di Nothing X).
    /// In call le cuffie non inviano play/pausa al PC; la "modalità bassa latenza" invece la cambiano da sole e il
    /// suo stato si può leggere. Durante la call la pressione viene assegnata a quella, e ogni cambio è una pressione.
    /// A fine call tornano l'azione e lo stato originali.
    /// Protocollo documentato da ear-web (radiance-project) e BudsLink (maniacx).
    /// </summary>
    sealed class DialLink : IDisposable
    {
        const int GetGestures = 0xC018, SetGesture = 0xF003, GetLatency = 0xC041, SetLatency = 0xF040;
        const byte Case = 4, Button = 1, SinglePress = 1, LowLatency = 17;
        const int ReplyMs = 2000, PollMs = 40, RetryMs = 5000;

        readonly Func<Stream> connect;
        readonly Action onPress;
        readonly Thread thread;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly object replyGate = new object();
        Stream stream;
        int awaited;
        byte[] reply;
        byte sequence;
        volatile bool stopped, active, lost, watching;
        int state = -1;

        public volatile bool Connected;
        /// <summary>La pressione è assegnata e lo stato viene letto.</summary>
        public bool Watching => watching;

        /// <summary>Vero durante le call.</summary>
        public bool Active { get => active; set { if (active == value) return; active = value; wake.Set(); } }

        public DialLink(Func<Stream> connect, Action onPress)
        {
            this.connect = connect;
            this.onPress = onPress;
            thread = new Thread(Run) { IsBackground = true, Name = "Canale cuffie" };
            thread.Start();
        }

        void Run()
        {
            while (!stopped)
            {
                try
                {
                    using (stream = connect())
                    {
                        lost = false;
                        new Thread(Read) { IsBackground = true }.Start(stream);
                        Connected = true;
                        Log.Write("Canale cuffie: collegato");
                        Serve();
                    }
                }
                catch (Exception e) { if (!stopped) Log.WriteOnce("Canale cuffie non disponibile: " + e.Message); }
                Connected = watching = false;
                if (!stopped) wake.WaitOne(RetryMs);
            }
        }

        void Serve()
        {
            // Rimasta assegnata a noi (app terminata o cuffie scollegate a metà call): si ripristina subito.
            if (Settings.DialAction != 0 && !active) Assign((byte)Settings.DialAction, true);
            while (!stopped && !lost)
            {
                if (active) Watch();
                else wake.WaitOne(1000);
            }
            if (lost) throw new IOException("collegamento interrotto");
        }

        void Watch()
        {
            int before = Request(GetLatency)[0];
            byte original = Action();
            Log.Write($"Canale cuffie: azione della pressione {original}, bassa latenza {before}");
            if (Settings.DialAction == 0) { Settings.DialAction = original == 0 ? (byte)2 : original; Settings.Save(); }
            if (original != LowLatency) Assign(LowLatency, false);
            byte now = Action();
            Log.Write(now == LowLatency ? "Canale cuffie: PRONTO, premi la rotella" : "Canale cuffie: assegnazione rifiutata, azione " + now);
            state = before;
            watching = true;
            try
            {
                while (active && !stopped && !lost)
                {
                    Request(GetLatency); // il confronto è in Received: vale anche per gli avvisi spontanei
                    Thread.Sleep(PollMs);
                }
            }
            finally { watching = false; }
            if (lost) return;
            if (state != before) Request(SetLatency, (byte)(before == 1 ? 1 : 2), 0); // 1 = accesa, 2 = spenta
            Assign((byte)Settings.DialAction, true);
        }

        byte Action()
        {
            byte[] p = Request(GetGestures);
            for (int i = 1; i + 3 < p.Length; i += 4)
                if (p[i] == Case && p[i + 1] == Button && p[i + 2] == SinglePress) return p[i + 3];
            return 0;
        }

        void Assign(byte action, bool restored)
        {
            Request(SetGesture, 1, Case, Button, SinglePress, action);
            if (!restored) return;
            Settings.DialAction = 0;
            Settings.Save();
            Log.Write("Canale cuffie: azione della pressione ripristinata (" + action + ")");
        }

        byte[] Request(int command, params byte[] payload)
        {
            lock (replyGate) { awaited = command & 0x7FFF; reply = null; }
            byte[] frame = Encode(command, payload, sequence = (byte)(sequence % 250 + 1));
            stream.Write(frame, 0, frame.Length);
            lock (replyGate)
            {
                if (reply == null) Monitor.Wait(replyGate, ReplyMs);
                awaited = 0;
                if (reply == null || (reply.Length == 0 && command < 0xF000)) throw new IOException("nessuna risposta a " + command.ToString("X4"));
                return reply;
            }
        }

        void Received(int command, byte[] payload)
        {
            bool answered;
            lock (replyGate)
            {
                answered = command == awaited;
                if (answered) { reply = payload; Monitor.Pulse(replyGate); }
            }
            if ((command & 0x7FFF) == (GetLatency & 0x7FFF) && payload.Length > 0)
            {
                if (!watching || payload[0] == state) return;
                state = payload[0];
                onPress();
            }
            else if (!answered) Log.Write($"Messaggio cuffie {command:X4}: {BitConverter.ToString(payload)}");
        }

        void Read(object source)
        {
            var input = (Stream)source;
            var buffer = new List<byte>();
            var chunk = new byte[1024];
            try
            {
                for (int n; (n = input.Read(chunk, 0, chunk.Length)) > 0;)
                {
                    buffer.AddRange(chunk.Take(n));
                    while (Decode(buffer, out int command, out byte[] payload)) Received(command, payload);
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            if (input == stream) lost = true;
            wake.Set();
        }

        /// <summary>55 60 01, comando, lunghezza, sequenza, dati, CRC-16/MODBUS (little endian).</summary>
        public static byte[] Encode(int command, byte[] payload, byte sequence)
        {
            var f = new List<byte> { 0x55, 0x60, 0x01, (byte)command, (byte)(command >> 8), (byte)payload.Length, (byte)(payload.Length >> 8), sequence };
            f.AddRange(payload);
            int crc = Crc(f);
            f.Add((byte)crc);
            f.Add((byte)(crc >> 8));
            return f.ToArray();
        }

        /// <summary>Estrae un messaggio completo, scartando i byte non validi. Falso = servono altri dati.</summary>
        public static bool Decode(List<byte> b, out int command, out byte[] payload)
        {
            command = 0;
            payload = null;
            while (true)
            {
                int start = b.IndexOf(0x55);
                b.RemoveRange(0, start < 0 ? b.Count : start);
                if (b.Count < 8) return false;
                int length = b[5] | b[6] << 8, crc = (b[1] & 0x20) != 0 ? 2 : 0, total = 8 + length + crc;
                if (length > 4096) { b.RemoveAt(0); continue; }
                if (b.Count < total) return false;
                if (crc > 0 && Crc(b.Take(8 + length)) != (b[total - 2] | b[total - 1] << 8)) { b.RemoveAt(0); continue; }
                command = b[3] | b[4] << 8;
                payload = b.GetRange(8, length).ToArray();
                b.RemoveRange(0, total);
                return true;
            }
        }

        public static int Crc(IEnumerable<byte> data)
        {
            int crc = 0xFFFF;
            foreach (byte x in data)
            {
                crc ^= x;
                for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xA001 : crc >> 1;
            }
            return crc;
        }

        public void Dispose()
        {
            stopped = true;
            wake.Set();
            if (!thread.Join(2500)) { try { stream?.Dispose(); } catch (IOException) { } }
        }

        // ---- Collegamento Bluetooth ----

        static readonly Guid Service = new Guid("aeac4a03-dff5-498f-843a-34487cf133eb");

        public static Stream ConnectBluetooth()
        {
            var found = Find(Settings.Headset);
            if (found.Count == 0) throw new IOException("cuffie non trovate tra i dispositivi Bluetooth connessi");
            Exception last = null;
            foreach (ulong address in found)
            {
                var socket = new Socket((AddressFamily)32, SocketType.Stream, (ProtocolType)3); // AF_BTH, RFCOMM
                try { socket.Connect(new BluetoothEndPoint(address)); return new NetworkStream(socket, true); }
                catch (SocketException e) { socket.Dispose(); last = new IOException(e.Message + " (" + e.ErrorCode + ")"); }
            }
            throw last;
        }

        static List<ulong> Find(string name)
        {
            var found = new List<ulong>();
            var search = new Search { Size = Marshal.SizeOf(typeof(Search)), Connected = 1 };
            var info = new Device { Size = Marshal.SizeOf(typeof(Device)) };
            IntPtr h = BluetoothFindFirstDevice(ref search, ref info);
            if (h == IntPtr.Zero) return found;
            do { if (info.Connected != 0 && info.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) found.Add(info.Address); }
            while (BluetoothFindNextDevice(h, ref info));
            BluetoothFindDeviceClose(h);
            return found;
        }

        /// <summary>SOCKADDR_BTH: con porta 0 Windows cerca il canale del servizio indicato.</summary>
        sealed class BluetoothEndPoint : EndPoint
        {
            readonly ulong address;
            public BluetoothEndPoint(ulong address) { this.address = address; }
            public override AddressFamily AddressFamily => (AddressFamily)32;
            public override SocketAddress Serialize()
            {
                var a = new SocketAddress(AddressFamily, 30);
                byte[] mac = BitConverter.GetBytes(address), service = Service.ToByteArray();
                for (int i = 0; i < 8; i++) a[2 + i] = mac[i];
                for (int i = 0; i < 16; i++) a[10 + i] = service[i];
                return a;
            }
            public override EndPoint Create(SocketAddress a) => this;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Search { public int Size, Authenticated, Remembered, Unknown, Connected, Inquiry; public byte Timeout; public IntPtr Radio; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Device
        {
            public int Size; public ulong Address; public uint Class; public int Connected, Remembered, Authenticated;
            public int Seen1, Seen2, Seen3, Seen4, Used1, Used2, Used3, Used4; // due SYSTEMTIME
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;
        }
        [DllImport("bthprops.cpl", CharSet = CharSet.Unicode)] static extern IntPtr BluetoothFindFirstDevice(ref Search search, ref Device info);
        [DllImport("bthprops.cpl", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool BluetoothFindNextDevice(IntPtr h, ref Device info);
        [DllImport("bthprops.cpl")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool BluetoothFindDeviceClose(IntPtr h);
        public static int DeviceInfoSize => Marshal.SizeOf(typeof(Device));
        public static int SearchSize => Marshal.SizeOf(typeof(Search));
    }
}
