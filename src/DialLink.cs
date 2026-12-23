using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace MuteController
{
    /// <summary>
    /// Gestisce la pressione della rotella dal canale di configurazione delle cuffie (RFCOMM, lo stesso di Nothing X).
    /// In call le cuffie non inviano play/pausa al PC. Durante la call la doppia pressione viene
    /// assegnata a un'azione che il PC può rilevare. A fine call tornano l'azione e lo stato originali.
    /// Protocollo documentato da ear-web (radiance-project) e BudsLink (maniacx).
    /// </summary>
    sealed class DialLink : IDisposable
    {
        const int GetGestures = 0xC018, SetGesture = 0xF003, BatteryChanged = 0xE001, NoiseChanged = 0xE003;
        const byte Case = 4, None = 1, VoiceAssistant = 11, MuteMic = 25, News = 31;

        /// <summary>
        /// Voci "tabella-gesto": tabella 1 = normale, 9 = in chiamata; gesto 1 = pressione, 2 = doppia. In chiamata le
        /// cuffie accettano molte azioni ma ne eseguono poche (non bassa latenza, rumore e tasti multimediali: provate
        /// sulle cuffie vere). L'azione ufficiale, MuteMic, funziona ma spegne il microfono dentro le cuffie senza
        /// avvisare il PC: la completa MicMeter. Prima si provano le azioni che per funzionare devono avvisare un'app.
        /// </summary>
        static readonly string[] Slots = { "9-2", "1-1", "1-2" };
        static readonly byte[] Candidates = { News, VoiceAssistant };
        const int MaxSearches = 2;
        /// <summary>Tempo concesso per premere, per ogni azione provata.</summary>
        public static int TrialMs = 8000;

        const int ReplyMs = 700, Attempts = 4, RetryMs = 5000;
        public const int Roads = 3;

        /// <summary>
        /// Byte di controllo dei messaggi: i programmi che parlano con queste cuffie ne usano di diversi.
        /// Il terzo valore dice se numerare i messaggi.
        /// </summary>
        static readonly byte[][] Headers = { new byte[] { 0x60, 0x01, 1 }, new byte[] { 0x20, 0x01, 0 }, new byte[] { 0x20, 0x51, 0 } };
        /// <summary>Domande con cui si presentano gli altri programmi: batteria, protocollo, modello.</summary>
        static readonly int[] Greeting = { 0xC007, 0xC001, 0xF001, 0xC01C };

        readonly Func<int, Stream> connect;
        readonly Action onPress;
        readonly Action<string> onPrompt;
        readonly Thread thread;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly ManualResetEvent quit = new ManualResetEvent(false);
        readonly object replyGate = new object();
        Stream stream;
        int awaited, failures;
        byte[] reply, header = Headers[0];
        byte sequence;
        volatile bool stopped, active, lost, watching, answered, confirmed;
        volatile int push;
        volatile bool internalMute;

        public volatile bool Connected;
        /// <summary>La pressione è assegnata e lo stato viene letto.</summary>
        public bool Watching => watching;

        /// <summary>La doppia pressione spegne il microfono dentro le cuffie: il PC non riceve nulla.</summary>
        public bool InternalMute => internalMute;

        /// <summary>Vero durante le call.</summary>
        public bool Active { get => active; set { if (active == value) return; active = value; wake.Set(); } }

        public DialLink(Func<int, Stream> connect, Action onPress, Action<string> onPrompt)
        {
            this.onPrompt = onPrompt;
            this.connect = connect;
            this.onPress = onPress;
            thread = new Thread(Run) { IsBackground = true, Name = "Canale cuffie" };
            thread.Start();
        }

        /// <summary>I dettagli dei tentativi si scrivono solo per i primi giri, poi riempirebbero il registro.</summary>
        void Detail(string text) { if (failures < 2 * Roads) Log.Write("Canale cuffie: " + text); }

        void Run()
        {
            int road = Settings.DialRoad;
            while (!stopped)
            {
                try
                {
                    using (stream = connect(road))
                    {
                        lost = answered = false;
                        new Thread(Read) { IsBackground = true }.Start(stream);
                        Detail("collegato (strada " + (road + 1) + "), attendo risposta");
                        Greet();
                        failures = 0;
                        Connected = true;
                        Log.Write("Canale cuffie: LE CUFFIE RISPONDONO (strada " + (road + 1) + ", messaggi " + BitConverter.ToString(header, 0, 2) + ")");
                        if (Settings.DialRoad != road) { Settings.DialRoad = road; Settings.Save(); }
                        Serve();
                    }
                }
                catch (Exception e) { if (!stopped) Detail("strada " + (road + 1) + ": " + e.Message); }
                bool worked = Connected;
                Connected = watching = false;
                if (worked) { quit.WaitOne(1000); continue; }
                road = (road + 1) % Roads;
                if (++failures == 2 * Roads) Log.Write("Canale cuffie: nessuna risposta per ora, continuo a provare");
                quit.WaitOne(failures % Roads == 0 ? RetryMs : 500);
            }
        }

        /// <summary>Prova i formati di messaggio, finché le cuffie rispondono a uno.</summary>
        void Greet()
        {
            quit.WaitOne(300); // alcune cuffie scartano ciò che arriva appena aperto il canale
            foreach (byte[] candidate in Headers)
            {
                header = candidate;
                foreach (int command in Greeting)
                {
                    if (lost) throw new IOException("canale chiuso dalle cuffie");
                    if (stopped) return;
                    Send(command, new byte[0]);
                    quit.WaitOne(100);
                }
                for (int i = 0; i < 10 && !answered && !lost && !stopped; i++) quit.WaitOne(100);
                if (answered || stopped) return;
            }
            throw new IOException(lost ? "canale chiuso dalle cuffie" : "nessuna risposta");
        }

        void Serve()
        {
            // Rimasta assegnata a noi (app terminata o cuffie scollegate a metà call): si ripristina subito.
            if (Settings.DialSaved != "" && !active) Restore();
            while (!stopped && !lost)
            {
                if (active) Watch();
                else wake.WaitOne(1000);
            }
            if (lost && !stopped) throw new IOException("collegamento interrotto");
        }

        void Watch()
        {
            var table = Table();
            Log.Write("Canale cuffie: comandi attuali " + string.Join(" ", table.Select(p => p.Key + "=" + p.Value)));
            if (Settings.DialSaved == "")
            {
                // Una voce che non esiste ancora si riporta a "nessuna azione".
                Settings.DialSaved = string.Join(",", Slots.Select(k => k + "=" + (table.TryGetValue(k, out byte saved) ? saved : None)));
                Settings.Save();
            }
            try
            {
                push = Settings.DialPush;
                bool guide = Settings.DialPress == 0 && Settings.DialSearches < MaxSearches;
                if (Settings.DialPress != 0)
                {
                    if (Use((byte)Settings.DialPress)) { Log.Write("Canale cuffie: PRONTO, premi la rotella"); Wait(-1); return; }
                }
                else if (Settings.DialSearches < MaxSearches && FindAction()) return;
                if (!active || stopped) return;
                bool accepted = Use(MuteMic);
                watching = false;
                internalMute = accepted;
                if (accepted) Log.Write("Canale cuffie: PRONTO, 2 pressioni = microfono spento dalle cuffie");
                if (accepted && guide) onPrompt("Ora premi 2 volte e aspetta");
                Wait(-1);
            }
            finally
            {
                watching = internalMute = false;
                if (!lost) Restore();
            }
        }

        /// <summary>Prova le azioni una alla volta. Vero = trovata, e la call è finita usandola.</summary>
        bool FindAction()
        {
            for (int i = 0; i < Candidates.Length && active && !stopped; i++)
            {
                byte action = Candidates[i];
                confirmed = false;
                push = 0;
                if (!Use(action)) continue;
                Log.Write($"Canale cuffie: premi 2 volte la rotella (prova {i + 1} di {Candidates.Length}, azione {action})");
                onPrompt($"Premi 2 volte la rotella ({i + 1}/{Candidates.Length})");
                if (!Wait(TrialMs)) continue;
                Settings.DialPress = action;
                Settings.DialPush = push;
                Settings.Save();
                Log.Write("Canale cuffie: TROVATA, la pressione arriva (azione " + action + ", avviso " + push.ToString("X4") + ")");
                Wait(-1);
                return true;
            }
            if (active && !stopped) { Settings.DialSearches++; Settings.Save(); }
            return false;
        }

        /// <summary>Assegna l'azione alla pressione. Falso = le cuffie non l'hanno accettata.</summary>
        bool Use(byte action)
        {
            watching = false;
            foreach (string slot in action == MuteMic ? Slots.Take(1) : Slots) Assign(slot, action);
            bool accepted = Table().TryGetValue(Slots[0], out byte now) && now == action;
            if (!accepted) Log.Write("Canale cuffie: azione " + action + " rifiutata");
            watching = accepted;
            return accepted;
        }

        /// <summary>Attende la fine della call o, con un limite, una pressione (vero).</summary>
        bool Wait(int limit)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (active && !stopped && !lost)
            {
                if (limit >= 0 && confirmed) return true;
                if (limit >= 0 && clock.ElapsedMilliseconds > limit) return false;
                wake.WaitOne(200);
            }
            return confirmed;
        }

        /// <summary>Azioni della rotella: "tabella-gesto" -> azione.</summary>
        SortedDictionary<string, byte> Table()
        {
            byte[] p = Request(GetGestures);
            var table = new SortedDictionary<string, byte>();
            for (int i = 1; i + 3 < p.Length; i += 4)
                if (p[i] == Case) table[p[i + 1] + "-" + p[i + 2]] = p[i + 3];
            return table;
        }

        void Assign(string slot, byte action)
        {
            string[] s = slot.Split('-');
            Request(SetGesture, 1, Case, byte.Parse(s[0]), byte.Parse(s[1]), action);
        }

        void Restore()
        {
            foreach (string entry in Settings.DialSaved.Split(','))
            {
                string[] e = entry.Split('=');
                if (e.Length == 2 && byte.TryParse(e[1], out byte action)) Assign(e[0], action);
            }
            Log.Write("Canale cuffie: comandi originali ripristinati");
            Settings.DialSaved = "";
            Settings.Save();
        }

        void Send(int command, byte[] payload)
        {
            sequence = header[2] == 0 ? (byte)0 : (byte)(sequence % 250 + 1);
            byte[] frame = Encode(command, payload, sequence, header[0], header[1]);
            stream.Write(frame, 0, frame.Length);
            stream.Flush();
        }

        byte[] Request(int command, params byte[] payload)
        {
            for (int i = 0; i < Attempts; i++)
            {
                if (lost) throw new IOException("collegamento interrotto");
                lock (replyGate) { awaited = command & 0x7FFF; reply = null; }
                Send(command, payload);
                lock (replyGate)
                {
                    if (reply == null) Monitor.Wait(replyGate, ReplyMs);
                    awaited = 0;
                    if (reply != null) return reply;
                }
            }
            throw new IOException("nessuna risposta a " + command.ToString("X4"));
        }

        void Received(int command, byte[] payload)
        {
            answered = true;
            bool expected;
            lock (replyGate)
            {
                expected = command == awaited;
                if (expected) { reply = payload; Monitor.Pulse(replyGate); }
            }
            if (expected) return;
            Log.Write($"Messaggio cuffie {command:X4}: {BitConverter.ToString(payload)}");
            // Un avviso spontaneo (bit 15) mentre si attende la pressione: è lei, se non è batteria o rumore.
            if (!watching || (command & 0x8000) == 0 || command == BatteryChanged || command == NoiseChanged) return;
            if (push == 0) push = command;
            if (command != push) return;
            confirmed = true;
            onPress();
            wake.Set();
        }

        void Read(object source)
        {
            var input = (Stream)source;
            var buffer = new List<byte>();
            var chunk = new byte[1024];
            string reason = "chiuso";
            try
            {
                for (int n; (n = input.Read(chunk, 0, chunk.Length)) > 0;)
                {
                    if (!answered) Detail("ricevuto " + BitConverter.ToString(chunk, 0, Math.Min(n, 64)));
                    buffer.AddRange(chunk.Take(n));
                    while (Decode(buffer, out int command, out byte[] payload)) Received(command, payload);
                }
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is InvalidOperationException || e is UnauthorizedAccessException) { reason = e.Message; }
            if (input != stream) return;
            if (!answered) Detail("lettura terminata: " + reason);
            lost = true;
            wake.Set();
        }

        /// <summary>55 60 01, comando, lunghezza, sequenza, dati, CRC-16/MODBUS (little endian).</summary>
        public static byte[] Encode(int command, byte[] payload, byte sequence, byte control = 0x60, byte device = 0x01)
        {
            var f = new List<byte> { 0x55, control, device, (byte)command, (byte)(command >> 8), (byte)payload.Length, (byte)(payload.Length >> 8), sequence };
            f.AddRange(payload);
            int crc = Crc(f);
            f.Add((byte)crc);
            f.Add((byte)(crc >> 8));
            return f.ToArray();
        }

        /// <summary>
        /// Estrae un messaggio completo, scartando i byte non validi. Falso = servono altri dati.
        /// Il CRC in ricezione non è preteso: alcune cuffie lo annunciano senza inviarlo, e il canale è già affidabile.
        /// Se arriva dopo, viene scartato cercando l'inizio successivo.
        /// </summary>
        public static bool Decode(List<byte> b, out int command, out byte[] payload)
        {
            command = 0;
            payload = null;
            while (true)
            {
                int start = b.IndexOf(0x55);
                b.RemoveRange(0, start < 0 ? b.Count : start);
                if (b.Count < 8) return false;
                int length = b[5] | b[6] << 8, total = 8 + length;
                if (length > 4096 || (b[2] & 0x0F) != 1) { b.RemoveAt(0); continue; }
                if (b.Count < total) return false;
                command = b[3] | b[4] << 8;
                payload = b.GetRange(8, length).ToArray();
                int crc = Crc(b.Take(total));
                bool closed = b.Count >= total + 2 && b[total] == (byte)crc && b[total + 1] == (byte)(crc >> 8);
                b.RemoveRange(0, closed ? total + 2 : total);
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
            quit.Set();
            wake.Set();
            if (!thread.Join(2500)) { try { stream?.Dispose(); } catch (IOException) { } }
        }

        // ---- Collegamento Bluetooth ----

        static readonly Guid Service = new Guid("aeac4a03-dff5-498f-843a-34487cf133eb");

        /// <summary>
        /// Strade: 0 = socket, 1 = porta COM che Windows crea per il servizio (quella usata da ear-web nel browser), 2 = socket cifrato.
        /// </summary>
        public static Stream ConnectBluetooth(int road)
        {
            var found = Find(Settings.Headset);
            if (found.Count == 0) throw new IOException("cuffie non trovate tra i dispositivi Bluetooth connessi");
            if (road == 1) return OpenPort(found);
            Exception last = null;
            foreach (ulong address in found)
            {
                var socket = new Socket((AddressFamily)32, SocketType.Stream, (ProtocolType)3); // AF_BTH, RFCOMM
                if (road == 2) socket.SetSocketOption((SocketOptionLevel)3, (SocketOptionName)2, 1); // SO_BTH_ENCRYPT
                try { socket.Connect(new BluetoothEndPoint(address)); return new NetworkStream(socket, true); }
                catch (SocketException e) { socket.Dispose(); last = new IOException(e.Message + " (" + e.ErrorCode + ")"); }
            }
            throw last;
        }

        static Stream OpenPort(List<ulong> addresses)
        {
            using (var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\BTHENUM"))
                foreach (string service in root?.GetSubKeyNames() ?? new string[0])
                {
                    if (service.IndexOf(Service.ToString(), StringComparison.OrdinalIgnoreCase) < 0) continue;
                    using (var key = root.OpenSubKey(service))
                        foreach (string device in key.GetSubKeyNames())
                        {
                            if (!addresses.Any(a => device.IndexOf(a.ToString("X12"), StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                            using (var settings = key.OpenSubKey(device + @"\Device Parameters"))
                            {
                                if (!(settings?.GetValue("PortName") is string name)) continue;
                                var port = new SerialPort(name, 9600) { DtrEnable = true, RtsEnable = true, WriteTimeout = 3000 };
                                port.Open();
                                return port.BaseStream; // chiudendolo si chiude la porta
                            }
                        }
                }
            throw new IOException("nessuna porta COM per le cuffie");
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
