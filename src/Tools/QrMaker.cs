using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Konbini.Qr;
using Konbini.Colours;

namespace Konbini
{
    public class QrMakerTool : ITool
    {
        public string Name { get { return "QR Code Maker"; } }
        public string Category { get { return "Images"; } }
        public string Description { get { return "Make a QR code for a link, text, Wi-Fi login, email, phone number or text message. Pick colours and a style, add your logo, and save it as PNG or SVG."; } }
        public Control CreateView() { return new QrMakerView(); }
    }

    public class QrMakerView : UserControl
    {
        static readonly string[] Kinds = { "Link or text", "Wi-Fi", "Email", "Phone call", "Text message (SMS)" };
        static readonly string[] Securities = { "WPA / WPA2 / WPA3", "WEP", "None (open)" };
        static readonly string[] SecurityCodes = { "WPA", "WEP", "nopass" };
        static readonly string[] EccNames = { "Low (7%)", "Medium (15%)", "Quartile (25%)", "High (30%)" };
        static readonly int[] Sizes = { 512, 1024, 2048 };

        private readonly ComboBox kind, security, style, ecc, size;
        private readonly TextBox text, ssid, password, emailTo, emailSubject, emailBody, phone, smsNumber, smsMessage, foreHex, backHex;
        private readonly CheckBox hiddenNet, transparent;
        private readonly Panel[] kindPanels;
        private readonly Button forePick, backPick, logoBtn, logoClear, savePng, saveSvg, copyBtn;
        private readonly PictureBox preview;
        private readonly Label info, warning, status;
        private readonly Timer redraw = new Timer { Interval = 120 };
        private Bitmap logo;
        private QrCode code;
        private string lastError;

        public QrMakerView()
        {
            Dock = DockStyle.Fill; Font = Theme.Body; BackColor = Theme.Bg;
            int line = TextRenderer.MeasureText("Ag", Theme.Body).Height, rowH = line + Math.Max(10, line * 2 / 3);
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);

            var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Margin = new Padding(0, 0, 6, 0) };
            left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            left.AutoScroll = false; left.HorizontalScroll.Maximum = 0; left.HorizontalScroll.Visible = false; left.HorizontalScroll.Enabled = false; left.AutoScroll = true;
            root.Controls.Add(left, 0, 0);

            // ---- content ----
            var contentCard = NewCard("WHAT IT OPENS");
            var cg = Grid();
            kind = Combo(Kinds, 220);
            AddRow(cg, "Type:", kind);
            text = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Height = rowH * 3, Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3) };
            Ui.Cue(text, "https://… or any text");
            var textFrame = Ui.Frame(text); textFrame.Height = rowH * 3; textFrame.Margin = new Padding(0, 3, 0, 3);
            var pText = KindPanel(cg, textFrame);
            ssid = new TextBox(); password = new TextBox(); hiddenNet = new CheckBox { Text = "Hidden network", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
            security = Combo(Securities, 200);
            var pWifi = KindPanel(cg, Field("Network name:", ssid, rowH), Field("Password:", password, rowH), Labeled("Security:", security), hiddenNet);
            emailTo = new TextBox(); emailSubject = new TextBox(); emailBody = new TextBox();
            var pEmail = KindPanel(cg, Field("To:", emailTo, rowH), Field("Subject:", emailSubject, rowH), Field("Message:", emailBody, rowH));
            phone = new TextBox();
            var pPhone = KindPanel(cg, Field("Number:", phone, rowH));
            smsNumber = new TextBox(); smsMessage = new TextBox();
            var pSms = KindPanel(cg, Field("Number:", smsNumber, rowH), Field("Message:", smsMessage, rowH));
            kindPanels = new[] { pText, pWifi, pEmail, pPhone, pSms };
            Ui.Cue(ssid, "Exactly as it appears on your phone"); Ui.Cue(phone, "+44 20 7946 0000"); Ui.Cue(smsNumber, "+1 555 0100");
            contentCard.Controls.Add(cg); FitCard(contentCard, cg);
            left.Controls.Add(contentCard, 0, 0);

            // ---- look ----
            var lookCard = NewCard("LOOK");
            var lg = Grid();
            style = Combo(new[] { "Square", "Rounded", "Dots" }, 160);
            AddRow(lg, "Style:", style);
            foreHex = new TextBox { Text = "#000000", Width = 90 }; backHex = new TextBox { Text = "#FFFFFF", Width = 90 };
            forePick = Theme.SecondaryButton("Choose…"); backPick = Theme.SecondaryButton("Choose…");
            AddRow(lg, "Code colour:", Row(Sized(Ui.Frame(foreHex), 100, rowH), forePick));
            transparent = new CheckBox { Text = "Transparent", AutoSize = true, Margin = new Padding(6, 9, 0, 0) };
            AddRow(lg, "Background:", Row(Sized(Ui.Frame(backHex), 100, rowH), backPick, transparent));
            logoBtn = Theme.SecondaryButton("Add logo…"); logoClear = Theme.SecondaryButton("Remove"); logoClear.Visible = false;
            AddRow(lg, "Logo:", Row(logoBtn, logoClear));
            ecc = Combo(EccNames, 160); ecc.SelectedIndex = 1;
            AddRow(lg, "Error correction:", ecc);
            var eccNote = Theme.MutedLabel("Higher survives scratches, dirt and a logo, but makes a denser code. A logo switches it to High.");
            eccNote.Dock = DockStyle.Fill; eccNote.Margin = new Padding(0, 4, 0, 0);
            lg.Controls.Add(eccNote, 0, lg.RowCount); lg.SetColumnSpan(eccNote, 2); lg.RowCount++;
            lookCard.Controls.Add(lg); FitCard(lookCard, lg);
            left.Controls.Add(lookCard, 0, 1);

            // ---- save ----
            var saveCard = NewCard("SAVE");
            var sg = Grid();
            size = Combo(new[] { "512 × 512 px", "1024 × 1024 px", "2048 × 2048 px" }, 160); size.SelectedIndex = 1;
            AddRow(sg, "PNG size:", size);
            savePng = Theme.PrimaryButton("Save PNG…"); saveSvg = Theme.SecondaryButton("Save SVG…"); copyBtn = Theme.SecondaryButton("Copy image");
            var br = Row(savePng, saveSvg, copyBtn);
            sg.Controls.Add(br, 0, sg.RowCount); sg.SetColumnSpan(br, 2); sg.RowCount++;
            status = Theme.MutedLabel("SVG stays sharp at any size, for print and design apps."); status.UseMnemonic = false; status.Dock = DockStyle.Fill;
            sg.Controls.Add(status, 0, sg.RowCount); sg.SetColumnSpan(status, 2); sg.RowCount++;
            saveCard.Controls.Add(sg); FitCard(saveCard, sg);
            left.Controls.Add(saveCard, 0, 2);
            for (int i = 0; i < 3; i++) left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); left.RowCount = 4;

            // ---- preview ----
            var prevCard = new Card { Title = "PREVIEW", Dock = DockStyle.Fill, Margin = new Padding(6, 0, 0, 0) };
            var pv = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            pv.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pv.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); pv.RowStyles.Add(new RowStyle(SizeType.AutoSize)); pv.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            preview = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.CenterImage, Margin = new Padding(0, 4, 0, 8) };
            info = Theme.MutedLabel(""); info.Dock = DockStyle.Fill; info.UseMnemonic = false;
            warning = new Label { AutoSize = true, Dock = DockStyle.Fill, UseMnemonic = false, ForeColor = Color.FromArgb(217, 119, 6), Margin = new Padding(0, 6, 0, 0) };
            pv.Controls.Add(preview, 0, 0); pv.Controls.Add(info, 0, 1); pv.Controls.Add(warning, 0, 2);
            prevCard.Controls.Add(pv);
            root.Controls.Add(prevCard, 1, 0);

            // ---- events ----
            redraw.Tick += delegate { redraw.Stop(); Rebuild(); };
            EventHandler changed = delegate { redraw.Stop(); redraw.Start(); };
            kind.SelectedIndexChanged += delegate { ShowKind(); changed(null, EventArgs.Empty); };
            foreach (var c in new[] { security, style, ecc }) c.SelectedIndexChanged += changed;
            foreach (var t in new[] { text, ssid, password, emailTo, emailSubject, emailBody, phone, smsNumber, smsMessage, foreHex, backHex }) t.TextChanged += changed;
            hiddenNet.CheckedChanged += changed; transparent.CheckedChanged += delegate { backHex.Parent.Enabled = backPick.Enabled = !transparent.Checked; changed(null, EventArgs.Empty); };
            preview.SizeChanged += changed;
            forePick.Click += delegate { ChooseColour(foreHex); };
            backPick.Click += delegate { ChooseColour(backHex); };
            logoBtn.Click += delegate { ChooseLogo(); };
            logoClear.Click += delegate { SetLogo(null); };
            savePng.Click += delegate { Save(false); };
            saveSvg.Click += delegate { Save(true); };
            copyBtn.Click += delegate { Copy(); };
            Disposed += delegate { redraw.Dispose(); if (logo != null) logo.Dispose(); var o = preview.Image; preview.Image = null; if (o != null) o.Dispose(); };

            Theme.Apply(this);
            foreach (var b in new[] { forePick, backPick, logoBtn, logoClear, savePng, saveSvg, copyBtn })
            {
                b.Padding = new Padding(b.Padding.Left, 0, b.Padding.Right, 0);
                b.MinimumSize = new Size(0, rowH); b.MaximumSize = new Size(0, rowH); b.Margin = new Padding(0, 3, 6, 3);
            }
            kind.SelectedIndex = 0; security.SelectedIndex = 0; style.SelectedIndex = 0;
            ShowKind();
            Rebuild();
        }

        /// <summary>The exact text the code holds, built from the fields for the chosen type.</summary>
        public string Payload()
        {
            switch (kind.SelectedIndex)
            {
                case 1: return ssid.Text.Length == 0 ? "" : QrPayload.Wifi(ssid.Text, password.Text, SecurityCodes[Math.Max(0, security.SelectedIndex)], hiddenNet.Checked);
                case 2: return emailTo.Text.Trim().Length == 0 ? "" : QrPayload.Email(emailTo.Text, emailSubject.Text, emailBody.Text);
                case 3: return phone.Text.Trim().Length == 0 ? "" : QrPayload.Phone(phone.Text);
                case 4: return smsNumber.Text.Trim().Length == 0 ? "" : QrPayload.Sms(smsNumber.Text, smsMessage.Text);
                default: return text.Text.Trim();
            }
        }

        public QrLook Look()
        {
            return new QrLook
            {
                Style = (QrStyle)Math.Max(0, style.SelectedIndex),
                Fore = ColourUtil.Parse(foreHex.Text) ?? Color.Black,
                Back = ColourUtil.Parse(backHex.Text) ?? Color.White,
                Transparent = transparent.Checked,
                Logo = logo,
            };
        }

        /// <summary>The code for the current fields, or null (and lastError) when there's nothing to encode or it's too long.</summary>
        public QrCode Code { get { return code; } }

        void Rebuild()
        {
            string payload = Payload();
            code = null; lastError = null;
            if (payload.Length > 0)
            {
                var level = logo != null ? QrEcc.High : (QrEcc)Math.Max(0, ecc.SelectedIndex);
                try { code = QrCode.Encode(payload, level); }
                catch (ArgumentException ex) { lastError = ex.Message; }
            }
            var look = Look();
            var old = preview.Image;
            int px = Math.Max(64, Math.Min(preview.ClientSize.Width, preview.ClientSize.Height) - 4);
            if (code != null && preview.ClientSize.Width > 0)
            {
                // Whole pixels per module so the preview is crisp
                int n = code.Size + QrLook.Quiet * 2, per = Math.Max(1, px / n);
                preview.Image = QrRender.Render(code, per * n, look);
            }
            else preview.Image = null;
            if (old != null) old.Dispose();
            savePng.Enabled = saveSvg.Enabled = copyBtn.Enabled = code != null;

            if (code == null)
            {
                info.Text = lastError ?? (kind.SelectedIndex == 0 ? "Type a link or some text." : "Fill in the fields to make the code.");
                warning.Text = "";
                return;
            }
            int bytes = Encoding.UTF8.GetByteCount(payload);
            info.Text = "Version " + code.Version + " · " + code.Size + " × " + code.Size + " modules · " + EccNames[(int)code.Ecc] + " error correction · " + bytes + " bytes"
                + "\nPrint it at least " + Math.Max(2, Math.Round((code.Size + 8) * 0.05, 1)).ToString("0.#") + " cm wide so phones can read it from arm's length.";
            warning.Text = Warnings(look, payload);
        }

        string Warnings(QrLook look, string payload)
        {
            var w = new StringBuilder();
            Color back = look.Transparent ? Color.White : look.Back;
            double contrast = ColourUtil.Contrast(look.Fore, back);
            if (Lum(look.Fore) > Lum(back)) w.AppendLine("⚠ Light code on a darker background: many scanners can't read inverted codes. Use a dark code on a light background.");
            else if (contrast < 4) w.AppendLine("⚠ Low contrast (" + contrast.ToString("0.0") + ":1). Some phones won't read it; aim for 4:1 or more.");
            if (look.Transparent) w.AppendLine("Transparent: put it on a light, plain background.");
            if (code.Version > 15) w.AppendLine("This is a dense code. Shorter text (or a short link) scans faster and more reliably.");
            if (kind.SelectedIndex == 0 && payload.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) w.AppendLine("Tip: start the link with https:// so every phone opens it as a website.");
            if (kind.SelectedIndex == 1 && security.SelectedIndex != 2 && password.Text.Length == 0) w.AppendLine("Enter the Wi-Fi password, or choose \"None (open)\".");
            return w.ToString().TrimEnd();
        }

        static double Lum(Color c) { return 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B; }

        void ShowKind()
        {
            for (int i = 0; i < kindPanels.Length; i++) kindPanels[i].Visible = i == kind.SelectedIndex;
        }

        void ChooseColour(TextBox box)
        {
            var cur = ColourUtil.Parse(box.Text);
            using (var d = new ColorDialog { Color = cur ?? Color.White, FullOpen = true })
                if (d.ShowDialog(FindForm()) == DialogResult.OK) box.Text = ColourUtil.Hex(d.Color);
        }

        void ChooseLogo()
        {
            using (var d = new OpenFileDialog { Title = "Choose a logo", Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico;*.webp|All files|*.*" })
            {
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                try
                {
                    Bitmap b;
                    using (var fs = File.OpenRead(d.FileName)) using (var img = Image.FromStream(fs)) b = new Bitmap(img); // copy: don't lock the file
                    Bitmap small = ImageUtil.Shrunk(b, 512);
                    if (small != b) b.Dispose();
                    SetLogo(small);
                }
                catch (Exception ex) { status.Text = "Couldn't open that picture: " + ex.Message; }
            }
        }

        public void SetLogo(Bitmap b)
        {
            if (logo != null && logo != b) logo.Dispose();
            logo = b;
            logoClear.Visible = b != null;
            ecc.Enabled = b == null;
            Rebuild();
        }

        void Save(bool svg)
        {
            if (code == null) return;
            using (var d = new SaveFileDialog { Title = svg ? "Save QR code as SVG" : "Save QR code as PNG", Filter = svg ? "SVG image|*.svg" : "PNG image|*.png",
                FileName = "QR code" + (svg ? ".svg" : ".png"), OverwritePrompt = true })
            {
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                try
                {
                    if (svg) File.WriteAllText(d.FileName, QrRender.Svg(code, Look()), new UTF8Encoding(false));
                    else using (var bmp = QrRender.Render(code, Sizes[Math.Max(0, size.SelectedIndex)], Look())) bmp.Save(d.FileName, ImageFormat.Png);
                    status.Text = "Saved " + Path.GetFileName(d.FileName) + ".";
                }
                catch (Exception ex) { status.Text = "Couldn't save: " + ex.Message; }
            }
        }

        void Copy()
        {
            if (code == null) return;
            var look = Look(); look.Transparent = false; // the clipboard drops transparency in most apps
            try { using (var bmp = QrRender.Render(code, Sizes[Math.Max(0, size.SelectedIndex)], look)) Clipboard.SetImage(bmp); status.Text = "Copied. Paste it into a document or chat."; }
            catch (ExternalException) { status.Text = "The clipboard is busy; try again."; }
        }

        // ---- layout helpers (same as Icon Maker) ----
        static void FitCard(Card card, Control body) { card.AutoSize = false; body.SizeChanged += delegate { card.Height = body.Height + card.Padding.Vertical; }; }
        static Card NewCard(string t) { return new Card { Title = t, Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 8) }; }
        static TableLayoutPanel Grid()
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return t;
        }
        static void AddRow(TableLayoutPanel t, string label, Control c)
        {
            var l = Ui.L(label); l.Anchor = AnchorStyles.Left; l.Margin = new Padding(0, 0, 10, 0);
            t.Controls.Add(l, 0, t.RowCount); t.Controls.Add(c, 1, t.RowCount); t.RowCount++;
        }
        static FlowLayoutPanel Row(params Control[] cs)
        {
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 2) };
            f.Controls.AddRange(cs);
            return f;
        }
        static Control Sized(Control c, int w, int h) { c.Width = w; c.Height = h; c.Margin = new Padding(0, 3, 6, 3); return c; }
        static ComboBox Combo(string[] items, int width)
        {
            var c = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, Margin = new Padding(0, 3, 0, 3) };
            c.Items.AddRange(items);
            if (items.Length > 0) c.SelectedIndex = 0;
            return c;
        }
        // A labelled text field that fills the width
        static Control Field(string label, TextBox box, int rowH)
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var l = Ui.L(label); l.Anchor = AnchorStyles.Left; l.Margin = new Padding(0, 0, 8, 0);
            var f = Ui.Frame(box); f.Dock = DockStyle.Fill; f.Height = rowH; f.Margin = new Padding(0, 3, 0, 3);
            t.Controls.Add(l, 0, 0); t.Controls.Add(f, 1, 0);
            return t;
        }
        static Control Labeled(string label, Control c)
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var l = Ui.L(label); l.Anchor = AnchorStyles.Left; l.Margin = new Padding(0, 0, 8, 0);
            t.Controls.Add(l, 0, 0); t.Controls.Add(c, 1, 0);
            return t;
        }
        // One panel per content type, spanning the grid; fields stack top-down at full width
        static Panel KindPanel(TableLayoutPanel grid, params Control[] fields)
        {
            var p = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Margin = new Padding(0, 4, 0, 0) };
            p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var f in fields) { if (!(f is CheckBox)) f.Dock = DockStyle.Fill; p.Controls.Add(f, 0, p.RowCount++); }
            grid.Controls.Add(p, 0, grid.RowCount); grid.SetColumnSpan(p, 2); grid.RowCount++;
            return p;
        }
    }
}
