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
        readonly Label state = new Label { Dock = DockStyle.Top, Height = 46, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White, Font = new Font("Segoe UI", 14, FontStyle.Bold) };
        readonly ListView list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, BackColor = Color.FromArgb(24, 24, 28), ForeColor = Color.Gainsboro, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 10.5f) };
        readonly Button copy = Tool("Copia tutto"), clear = Tool("Pulisci"), file = Tool("Apri file completo");
        readonly CheckBox top = new CheckBox { Text = "Sempre in primo piano", Checked = true, AutoSize = true, Margin = new Padding(10, 10, 4, 4) };
        DateTime last;

        public LiveLog()
        {
            Text = "Mute Controller " + Application.ProductVersion + " - Registro in tempo reale";
            ClientSize = new Size(820, 460);
            MinimumSize = new Size(520, 260);
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(list, true, null);
            list.Columns.Add("Ora", 120);
            list.Columns.Add("Dopo", 90, HorizontalAlignment.Right);
            list.Columns.Add("Evento", 580);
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
            .Replace("hid:000B:0020:off", "RIAGGANCIA").Replace("hid:000B:0020", "SGANCIA")
            .Replace("hid:000B:002F", "MUTE CUFFIE").Replace("hid:000B:0021", "FLASH")
            .Replace("Pulsante rotella", "PRESSIONE ROTELLA")
            .Replace("playpause", "PLAY/PAUSA").Replace("Pulsante pause", "Pulsante PAUSA").Replace("Pulsante play ", "Pulsante PLAY ");

        static Color ColorOf(string text)
        {
            if (text.Contains("DISATTIVATO")) return Color.Tomato;
            if (text.Contains("ATTIVATO")) return Color.LightGreen;
            if (text.StartsWith("Pulsante") || text.StartsWith("Rotella")) return text.EndsWith("ignorato") ? Color.Khaki : Color.DeepSkyBlue;
            if (text.StartsWith("Risposta")) return Color.Khaki;
            if (text.StartsWith("Comando grezzo")) return Color.Gray;
            return Color.Gainsboro;
        }

        async Task Copy()
        {
            copy.Enabled = false;
            var report = new StringBuilder();
            report.AppendLine("Mute Controller " + Application.ProductVersion + " - Windows " + Environment.OSVersion.Version);
            try
            {
                foreach (string d in await Task.Run(() => Audio.HeadsetLevels(Settings.Headset))) report.AppendLine("Cuffie: " + d);
                foreach (string d in await Task.Run(() => CallControl.Describe())) report.AppendLine("Controllo chiamate: " + d);
            }
            catch (Exception e) { report.AppendLine("Dispositivi non leggibili: " + e.Message); }
            foreach (ListViewItem item in list.Items)
                report.AppendLine(string.Join("  ", item.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => s.Text)));
            try { Clipboard.SetText(report.ToString()); copy.Text = "Copiato!"; }
            catch (ExternalException) { copy.Text = "Appunti occupati, riprova"; }
            await Task.Delay(1500);
            if (IsDisposed) return;
            copy.Text = "Copia tutto";
            copy.Enabled = true;
        }
    }
}
