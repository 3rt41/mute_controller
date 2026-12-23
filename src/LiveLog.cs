using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MuteController
{
    /// <summary>Registro in tempo reale: ogni comando ricevuto e cosa ne ha fatto l'app.</summary>
    sealed class LiveLog : Form
    {
        const int MaxRows = 2000;
        static string CopyText => L.T("Copia tutto", "Copy all");
        readonly Label state = new Label { Dock = DockStyle.Top, Height = 46, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White, Font = new Font("Segoe UI", 14, FontStyle.Bold) };
        readonly ListView list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, BackColor = Color.FromArgb(24, 24, 28), ForeColor = Color.Gainsboro, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 10.5f) };
        readonly Button copy = Tool(CopyText), clear = Tool(L.T("Pulisci", "Clear")), file = Tool(L.T("Apri file completo", "Open full log"));
        readonly CheckBox top = new CheckBox { Text = L.T("Sempre in primo piano", "Always on top"), Checked = true, AutoSize = true, Margin = new Padding(10, 10, 4, 4) };
        DateTime last;

        public LiveLog()
        {
            Text = "Mute Controller " + Application.ProductVersion + L.T(" - Registro in tempo reale", " - Live log");
            ClientSize = new Size(820, 460);
            MinimumSize = new Size(520, 260);
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(list, true, null);
            list.Columns.Add(L.T("Ora", "Time"), 120);
            list.Columns.Add(L.T("Dopo", "After"), 90, HorizontalAlignment.Right);
            list.Columns.Add(L.T("Evento", "Event"), 580);
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44 };
            bar.Controls.AddRange(new Control[] { copy, clear, file, top });
            Controls.Add(list);
            Controls.Add(state);
            Controls.Add(bar);

            top.CheckedChanged += (s, e) => TopMost = top.Checked;
            clear.Click += (s, e) => list.Items.Clear();
            file.Click += (s, e) => Process.Start("notepad.exe", "\"" + Log.FilePath + "\"");
            copy.Click += async (s, e) => await Copy();
            list.Resize += (s, e) => list.Columns[2].Width = Math.Max(200, list.ClientSize.Width - 214);
        }

        static Button Tool(string text) => new Button { Text = text, AutoSize = true, Height = 32, Margin = new Padding(6, 6, 0, 4) };

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Iscrizione e storico insieme: nessuna riga persa o doppia.
            foreach (var entry in Log.Subscribe(Received)) Add(entry.Key, entry.Value);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            Log.Unsubscribe(Received);
            base.OnHandleDestroyed(e);
        }

        void Received(DateTime time, string text)
        {
            try { BeginInvoke((Action)(() => Add(time, text))); }
            catch (InvalidOperationException) { } // finestra in chiusura
        }

        void Add(DateTime time, string text)
        {
            if (list.Items.Count >= MaxRows) list.Items.RemoveAt(0);
            string gap = last == default(DateTime) ? "" : "+" + (time - last).TotalSeconds.ToString("0.000") + " s";
            last = time;
            var item = new ListViewItem(new[] { time.ToString("HH:mm:ss.fff"), gap, Friendly(text) }) { ForeColor = ColorOf(text) };
            list.Items.Add(item);
            item.EnsureVisible();
        }

        public void ShowState(string text, Color color)
        {
            if (state.Text != text) state.Text = text;
            state.BackColor = color;
        }

        /// <summary>Nomi leggibili accanto ai codici, che restano per la diagnosi.</summary>
        public static string Friendly(string text) => text
            .Replace("hid:000B:0020:off", L.T("RIAGGANCIA", "HANG UP")).Replace("hid:000B:0020", L.T("SGANCIA", "PICK UP"))
            .Replace("hid:000B:002F", L.T("MUTE CUFFIE", "HEADSET MUTE")).Replace("hid:000B:0021", "FLASH")
            .Replace("playpause", L.T("PLAY/PAUSA", "PLAY/PAUSE")).Replace("Pulsante pause", "Pulsante PAUSA").Replace("Button pause", "Button PAUSE")
            .Replace("Pulsante play ", "Pulsante PLAY ").Replace("Button play ", "Button PLAY ");

        static Color ColorOf(string text)
        {
            if (text.Contains("DISATTIVATO") || text.Contains("SPENTO") || text.Contains("microphone OFF") || text.Contains("Microphone OFF")) return Color.Tomato;
            if (text.Contains("ATTIVATO") || text.Contains("ACCESO") || text.Contains("microphone ON") || text.Contains("Microphone ON")) return Color.LightGreen;
            if (text.StartsWith(L.T("Pulsante", "Button")) || text.StartsWith(L.T("Rotella", "Dial"))) return text.EndsWith(L.T("ignorato", "ignored")) ? Color.Khaki : Color.DeepSkyBlue;
            if (text.StartsWith(L.T("Risposta", "Headset reply"))) return Color.Khaki;
            if (text.StartsWith(L.T("Comando grezzo", "Raw phone"))) return Color.Gray;
            return Color.Gainsboro;
        }

        async Task Copy()
        {
            copy.Enabled = false;
            var report = new StringBuilder();
            report.AppendLine("Mute Controller " + Application.ProductVersion + " - Windows " + Environment.OSVersion.Version);
            try
            {
                foreach (string d in await Task.Run(() => Audio.HeadsetLevels(Settings.Headset))) report.AppendLine(L.T("Cuffie: ", "Headset: ") + d);
                foreach (string d in await Task.Run(() => CallControl.Describe())) report.AppendLine(L.T("Controllo chiamate: ", "Call control: ") + d);
            }
            catch (Exception e) { report.AppendLine(L.T("Dispositivi non leggibili: ", "Cannot read devices: ") + e.Message); }
            foreach (ListViewItem item in list.Items)
                report.AppendLine(string.Join("  ", item.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => s.Text)));
            try { Clipboard.SetText(report.ToString()); copy.Text = L.T("Copiato!", "Copied!"); }
            catch (ExternalException) { copy.Text = L.T("Appunti occupati, riprova", "Clipboard busy, try again"); }
            await Task.Delay(1500);
            if (IsDisposed) return;
            copy.Text = CopyText;
            copy.Enabled = true;
        }
    }
}
