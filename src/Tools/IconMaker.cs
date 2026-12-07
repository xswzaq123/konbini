using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Konbini.Colours;
using Konbini.Icons;

namespace Konbini
{
    public class IconMakerTool : ITool
    {
        public string Name { get { return "Icon Maker"; } }
        public string Category { get { return "Images"; } }
        public string Description { get { return "Turn a picture or a few letters into a Windows app icon (.ico), a full set of website favicons with the HTML to add them, and PNGs in every size."; } }
        public Control CreateView() { return new IconMakerView(); }
    }

    /// <summary>Draws the icon at its real sizes on light and dark, in a browser tab and on a taskbar.</summary>
    public class IconPreview : Control
    {
        static readonly int[] Sizes = { 16, 24, 32, 48, 64, 128, 256 };
        private readonly Dictionary<int, Bitmap> cache = new Dictionary<int, Bitmap>();
        private string title = "My site";

        public IconPreview()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public string TabTitle { get { return title; } set { title = string.IsNullOrWhiteSpace(value) ? "My site" : value; Invalidate(); } }

        public void SetMaster(Bitmap master)
        {
            foreach (var b in cache.Values) b.Dispose();
            cache.Clear();
            if (master != null) foreach (int s in Sizes.Concat(new[] { 20 })) cache[s] = IconMaker.Scale(master, s);
            Height = PreferredHeight();
            Invalidate();
        }

        int PreferredHeight() { return 2 * (256 + 46) + 2 * 46 + 70; }

        protected override void Dispose(bool disposing) { if (disposing) { foreach (var b in cache.Values) b.Dispose(); cache.Clear(); } base.Dispose(disposing); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            if (cache.Count == 0) return;
            int y = 0;
            foreach (bool dark in new[] { false, true })
            {
                var bg = dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(243, 243, 243);
                var fg = dark ? Color.FromArgb(200, 200, 200) : Color.FromArgb(80, 80, 80);
                var row = new Rectangle(0, y, Width, 256 + 40);
                using (var b = new SolidBrush(bg)) g.FillRectangle(b, row);
                int x = 12;
                foreach (int s in Sizes)
                {
                    if (x + s > Width - 8 && s > 32) break; // the biggest ones only when there's room; never drawn scaled
                    g.DrawImageUnscaled(cache[s], x, y + 12 + 256 - s);
                    TextRenderer.DrawText(g, s.ToString(), Theme.Body, new Rectangle(x - 6, y + 12 + 256 + 2, s + 12, 22), fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
                    x += s + 18;
                }
                y += row.Height + 6;
            }
            // Browser tabs, light and dark.
            foreach (bool dark in new[] { false, true })
            {
                var strip = new Rectangle(0, y, Width, 40);
                using (var b = new SolidBrush(dark ? Color.FromArgb(32, 33, 36) : Color.FromArgb(222, 225, 230))) g.FillRectangle(b, strip);
                var tab = new Rectangle(10, y + 6, Math.Min(240, Width - 20), 34);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var p = Theme.RoundRect(new RectangleF(tab.X, tab.Y, tab.Width, tab.Height + 10), 8))
                using (var b = new SolidBrush(dark ? Color.FromArgb(53, 54, 58) : Color.White)) { g.SetClip(strip); g.FillPath(b, p); g.ResetClip(); }
                g.SmoothingMode = SmoothingMode.None;
                g.DrawImageUnscaled(cache[16], tab.X + 12, tab.Y + 9);
                TextRenderer.DrawText(g, title, Theme.Body, new Rectangle(tab.X + 36, tab.Y, tab.Width - 60, tab.Height), dark ? Color.FromArgb(232, 234, 237) : Color.FromArgb(32, 33, 36), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, "×", Theme.Body, new Rectangle(tab.Right - 24, tab.Y, 16, tab.Height), dark ? Color.FromArgb(180, 180, 180) : Color.FromArgb(95, 99, 104), TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
                y += strip.Height + 6;
            }
            // A taskbar with the icon among plain placeholders.
            var bar = new Rectangle(0, y, Width, 48);
            using (var b = new SolidBrush(Color.FromArgb(28, 28, 32))) g.FillRectangle(b, bar);
            int cx = Math.Max(10, Width / 2 - 100);
            for (int i = 0; i < 5; i++)
            {
                int bx = cx + i * 44;
                if (i == 2)
                {
                    using (var hb = new SolidBrush(Color.FromArgb(60, 255, 255, 255))) g.FillRectangle(hb, bx - 6, y + 4, 40, 40);
                    g.DrawImageUnscaled(cache[24], bx + 2, y + 12);
                    using (var ub = new SolidBrush(Color.FromArgb(96, 205, 255))) g.FillRectangle(ub, bx + 6, y + 41, 16, 3);
                }
                else using (var pb = new SolidBrush(Color.FromArgb(70, 70, 78))) g.FillRectangle(pb, bx + 2, y + 12, 24, 24);
            }
        }
    }

    public class IconMakerView : UserControl, IAcceptFiles
    {
        private readonly PictureBox sourceBox;
        private readonly Label sourceLabel, status, warning;
        private readonly TextBox lettersBox, bgHex, textHex, siteName;
        private readonly ComboBox fit, shape, background;
        private readonly NumBox padding;
        private readonly CheckBox trim, makeIco, makeFav, makePng;
        private readonly Button openBtn, makeBtn, openFolderBtn, copyHtmlBtn, bgPick, textPick;
        private readonly IconPreview preview;
        private readonly System.Windows.Forms.Timer redraw = new System.Windows.Forms.Timer { Interval = 120 };
        private Bitmap source, master;
        private string sourcePath, lastFolder;
        private int job;

        public IconMakerView()
        {
            Dock = DockStyle.Fill; Font = Theme.Body; BackColor = Theme.Bg;
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);

            var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true, Margin = new Padding(0, 0, 6, 0) };
            left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            left.AutoScroll = false; left.HorizontalScroll.Maximum = 0; left.HorizontalScroll.Visible = false; left.HorizontalScroll.Enabled = false; left.AutoScroll = true;
            root.Controls.Add(left, 0, 0);
            int line = TextRenderer.MeasureText("Ag", Theme.Body).Height, rowH = line + Math.Max(10, line * 2 / 3);

            // ---- source ----
            var srcCard = NewCard("PICTURE OR LETTERS");
            var src = Grid(2);
            openBtn = Theme.PrimaryButton("Open picture…");
            sourceBox = new PictureBox { Size = new Size(72, 72), SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(0, 0, 10, 0), Cursor = Cursors.Hand };
            sourceLabel = Theme.MutedLabel("Open, drop or paste (Ctrl+V) a logo or picture. A square PNG of 512 px or more works best."); sourceLabel.UseMnemonic = false; sourceLabel.Dock = DockStyle.Fill;
            src.Controls.Add(sourceBox, 0, 0); src.Controls.Add(sourceLabel, 1, 0);
            src.Controls.Add(openBtn, 0, 1); src.SetColumnSpan(openBtn, 2);
            lettersBox = new TextBox { MaxLength = 3 };
            var lettersRow = Row(Ui.L("Or letters instead:"), Sized(Ui.Frame(lettersBox), 90, rowH));
            src.Controls.Add(lettersRow, 0, 2); src.SetColumnSpan(lettersRow, 2);
            srcCard.Controls.Add(src); FitCard(srcCard, src);
            left.Controls.Add(srcCard);

            // ---- look ----
            var lookCard = NewCard("LOOK");
            var look = Grid(2);
            fit = Combo(new[] { "Fit inside (keep all of it)", "Fill the square (crop)" });
            shape = Combo(new[] { "Square", "Rounded square", "Circle" });
            padding = new NumBox { Minimum = 0, Maximum = 40, Value = 0, Width = 70 };
            background = Combo(new[] { "Transparent", "Colour" });
            bgHex = new TextBox { Text = "#3B82F6", MaxLength = 30 };
            bgPick = Theme.SecondaryButton("Choose…");
            textHex = new TextBox { Text = "#FFFFFF", MaxLength = 30 };
            textPick = Theme.SecondaryButton("Choose…");
            trim = new CheckBox { Text = "Trim empty edges first", Checked = true, AutoSize = true };
            AddRow(look, "Fit:", fit);
            AddRow(look, "Shape:", shape);
            AddRow(look, "Padding (%):", padding);
            AddRow(look, "Background:", background);
            AddRow(look, "Background colour:", Row(Sized(Ui.Frame(bgHex), 110, rowH), bgPick));
            AddRow(look, "Letter colour:", Row(Sized(Ui.Frame(textHex), 110, rowH), textPick));
            look.Controls.Add(trim, 0, look.RowCount); look.SetColumnSpan(trim, 2); look.RowCount++;
            lookCard.Controls.Add(look); FitCard(lookCard, look);
            left.Controls.Add(lookCard);

            // ---- make ----
            var makeCard = NewCard("MAKE");
            var mk = Grid(1);
            makeIco = new CheckBox { Text = "Windows app icon (app.ico, 16–256 px)", Checked = true, AutoSize = true };
            makeFav = new CheckBox { Text = "Website favicons (favicon.ico, PNGs, apple-touch-icon, manifest, HTML)", Checked = true, AutoSize = true };
            makePng = new CheckBox { Text = "PNG in every size (16–1024 px)", Checked = false, AutoSize = true };
            siteName = new TextBox { MaxLength = 60 };
            makeBtn = Theme.PrimaryButton("Make icons");
            openFolderBtn = Theme.SecondaryButton("Open folder"); copyHtmlBtn = Theme.SecondaryButton("Copy HTML");
            openFolderBtn.Visible = copyHtmlBtn.Visible = false;
            mk.Controls.Add(makeIco); mk.Controls.Add(makeFav); mk.Controls.Add(makePng);
            mk.Controls.Add(Row(Ui.L("Site name:"), Sized(Ui.Frame(siteName), 200, rowH)));
            mk.Controls.Add(Row(makeBtn, openFolderBtn, copyHtmlBtn));
            status = Theme.MutedLabel("Icons go in a new folder next to your picture."); status.UseMnemonic = false; status.Dock = DockStyle.Fill;
            mk.Controls.Add(status);
            makeCard.Controls.Add(mk); FitCard(makeCard, mk);
            left.Controls.Add(makeCard);

            for (int i = 0; i < 3; i++) left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); left.RowCount = 4; // spare height goes here, not to the last card

            // ---- right: preview ----
            var prevCard = new Card { Title = "PREVIEW", Dock = DockStyle.Fill, Margin = new Padding(6, 0, 0, 0) };
            var scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            scroller.AutoScroll = false; scroller.HorizontalScroll.Maximum = 0; scroller.HorizontalScroll.Visible = false; scroller.HorizontalScroll.Enabled = false; scroller.AutoScroll = true;
            preview = new IconPreview { Dock = DockStyle.Top };
            warning = Theme.MutedLabel(""); warning.Dock = DockStyle.Top; warning.UseMnemonic = false; warning.Padding = new Padding(0, 0, 0, 8);
            scroller.Controls.Add(preview); scroller.Controls.Add(warning);
            prevCard.Controls.Add(scroller);
            root.Controls.Add(prevCard, 1, 0);
            foreach (var sc in new ScrollableControl[] { left, scroller })
            {
                var s = sc;
                EventHandler th = delegate { if (s.IsHandleCreated) Theme.NativeTheme(s, Theme.IsDark ? "DarkMode_Explorer" : null); };
                s.HandleCreated += th; s.BackColorChanged += th; s.SizeChanged += th; // again once a scrollbar can appear
            }

            // ---- events ----
            openBtn.Click += delegate { OpenDialog(); };
            sourceBox.Click += delegate { OpenDialog(); };
            redraw.Tick += delegate { redraw.Stop(); Rebuild(); };
            EventHandler changed = delegate { redraw.Stop(); redraw.Start(); UpdateEnabled(); };
            foreach (var c in new[] { fit, shape, background }) c.SelectedIndexChanged += changed;
            padding.ValueChanged += changed; trim.CheckedChanged += changed;
            bgHex.TextChanged += changed; textHex.TextChanged += changed;
            lettersBox.TextChanged += delegate { if (lettersBox.Text.Trim().Length > 0 && source != null) ClearSource(); if (lettersBox.Text.Trim().Length > 0 && background.SelectedIndex == 0) background.SelectedIndex = 1; changed(null, EventArgs.Empty); };
            siteName.TextChanged += delegate { preview.TabTitle = siteName.Text; };
            bgPick.Click += delegate { ChooseColour(bgHex); };
            textPick.Click += delegate { ChooseColour(textHex); };
            makeBtn.Click += delegate { Make(); };
            openFolderBtn.Click += delegate { if (lastFolder != null && Directory.Exists(lastFolder)) Process.Start("explorer.exe", "\"" + lastFolder + "\""); };
            copyHtmlBtn.Click += delegate { try { Clipboard.SetText(IconMaker.Snippet); status.Text = "Copied the HTML. Paste it inside <head>."; } catch (ExternalException) { status.Text = "The clipboard is busy; try again."; } };
            Ui.Cue(lettersBox, "e.g. K"); Ui.Cue(siteName, "For the tab and manifest");
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                AllowDrop = true;
                DragEnter += (s, e) => { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
                DragDrop += (s, e) => { var f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f != null) AddFiles(f); };
            }
            Disposed += delegate { redraw.Dispose(); if (source != null) source.Dispose(); if (master != null) master.Dispose(); var o = sourceBox.Image; sourceBox.Image = null; if (o != null) o.Dispose(); };
            Theme.Apply(this);
            // Buttons beside inputs match their height, with room for descenders.
            foreach (var b in new[] { openBtn, bgPick, textPick, makeBtn, openFolderBtn, copyHtmlBtn })
            {
                b.Padding = new Padding(b.Padding.Left, 0, b.Padding.Right, 0);
                b.MinimumSize = new Size(0, rowH); b.MaximumSize = new Size(0, rowH); b.Margin = new Padding(0, 3, 6, 3);
            }
            UpdateEnabled();
            Rebuild();
        }

        // ---- small layout helpers ----
        // An AutoSize card measures its body at another width and comes out too tall: size it from the body instead.
        static void FitCard(Card card, Control body)
        {
            card.AutoSize = false;
            body.SizeChanged += delegate { card.Height = body.Height + card.Padding.Vertical; };
        }
        static Card NewCard(string title) { return new Card { Title = title, Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 8) }; }
        static TableLayoutPanel Grid(int cols)
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = cols };
            if (cols == 2) { t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); }
            else t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return t;
        }
        static FlowLayoutPanel Row(params Control[] cs)
        {
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 2) };
            f.Controls.AddRange(cs);
            return f;
        }
        static Control Sized(Control c, int w, int h) { c.Width = w; c.Height = h; c.Margin = new Padding(0, 3, 6, 3); return c; }
        static ComboBox Combo(string[] items)
        {
            var c = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210, Margin = new Padding(0, 3, 0, 3) };
            c.Items.AddRange(items); c.SelectedIndex = 0;
            return c;
        }
        static void AddRow(TableLayoutPanel t, string label, Control c)
        {
            var l = Ui.L(label); l.Anchor = AnchorStyles.Left; l.Margin = new Padding(0, 0, 10, 0);
            t.Controls.Add(l, 0, t.RowCount); t.Controls.Add(c, 1, t.RowCount); t.RowCount++;
        }

        void UpdateEnabled()
        {
            bool colour = background.SelectedIndex == 1;
            bgHex.Parent.Enabled = bgPick.Enabled = colour;
            bool letters = source == null;
            textHex.Parent.Enabled = textPick.Enabled = letters;
            fit.Enabled = trim.Enabled = !letters;
        }

        void ChooseColour(TextBox box)
        {
            var cur = ColourUtil.Parse(box.Text);
            using (var d = new ColorDialog { Color = cur ?? Color.White, FullOpen = true })
                if (d.ShowDialog(FindForm()) == DialogResult.OK) box.Text = ColourUtil.Hex(d.Color);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.O)) { OpenDialog(); return true; }
            if (keyData == (Keys.Control | Keys.V) && !(ActiveControl is FramedInput) && Clipboard.ContainsImage())
            {
                using (var img = Clipboard.GetImage()) if (img != null) SetSource(new Bitmap(img), null, "Pasted picture");
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        public void AddFiles(IList<string> files)
        {
            var f = files.FirstOrDefault(ImageUtil.IsImage);
            if (f != null) OpenImage(f);
        }

        void OpenDialog()
        {
            using (var d = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff", Title = "Choose a logo or picture" })
                if (d.ShowDialog(FindForm()) == DialogResult.OK) OpenImage(d.FileName);
        }

        public void OpenImage(string path)
        {
            try { SetSource(ImageUtil.Load(path), path, Path.GetFileName(path)); }
            catch (Exception ex)
            {
                MessageBox.Show(FindForm(), ex is ArgumentException || ex is OutOfMemoryException ? "That file isn't a readable image." : "Couldn't open it: " + BatchImagePanel.FriendlyError(ex), "Icon Maker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void SetSource(Bitmap bmp, string path, string name)
        {
            if (source != null) source.Dispose();
            source = bmp; sourcePath = path;
            var o = sourceBox.Image; sourceBox.Image = ImageUtil.Shrunk(bmp, 256); if (o != null) o.Dispose();
            sourceLabel.Text = name + " · " + bmp.Width + "×" + bmp.Height;
            if (lettersBox.Text.Length > 0) lettersBox.Text = "";
            if (string.IsNullOrWhiteSpace(siteName.Text) && path != null) siteName.Text = Path.GetFileNameWithoutExtension(path);
            UpdateEnabled();
            Rebuild();
        }

        void ClearSource()
        {
            if (source != null) source.Dispose();
            source = null; sourcePath = null;
            var o = sourceBox.Image; sourceBox.Image = null; if (o != null) o.Dispose();
            sourceLabel.Text = "Making an icon from letters.";
            UpdateEnabled();
        }

        public IconOptions Options()
        {
            var bg = background.SelectedIndex == 1 ? ColourUtil.Parse(bgHex.Text) : null;
            return new IconOptions
            {
                Fill = fit.SelectedIndex == 1, Shape = (IconShape)Math.Max(0, shape.SelectedIndex), PaddingPercent = (int)padding.Value,
                Background = bg, Trim = trim.Checked, Text = source == null ? lettersBox.Text : null, TextColour = ColourUtil.Parse(textHex.Text) ?? Color.White
            };
        }

        /// <summary>The 1024 px master for the current choices; null until there's a picture or letters.</summary>
        public Bitmap Master { get { return master; } }

        void Rebuild()
        {
            if (master != null) { master.Dispose(); master = null; }
            bool letters = source == null && lettersBox.Text.Trim().Length > 0;
            if (source == null && !letters) { preview.SetMaster(null); warning.Text = "Open a picture or type a letter or two to see the icon at every size."; makeBtn.Enabled = false; return; }
            master = IconMaker.MakeMaster(source, Options());
            preview.SetMaster(master);
            makeBtn.Enabled = true;
            string w = "";
            if (source != null)
            {
                var c = trim.Checked ? IconMaker.Content(source) : new Rectangle(0, 0, source.Width, source.Height);
                int side = fit.SelectedIndex == 1 ? Math.Min(c.Width, c.Height) : Math.Max(c.Width, c.Height);
                if (side < 256) w = "Your picture is only " + c.Width + "×" + c.Height + " px, so sizes above " + (side < 128 ? 64 : 128) + " px will look soft. ";
            }
            if (background.SelectedIndex == 1 && !ColourUtil.Parse(bgHex.Text).HasValue) w += "The background colour isn't a colour yet (try #3B82F6). ";
            warning.Text = w + "Shown at real size: check that the 16 and 32 px ones still read.";
        }

        void Make()
        {
            if (master == null) return;
            if (!makeIco.Checked && !makeFav.Checked && !makePng.Checked) { status.Text = "Tick at least one kind of icon to make."; return; }
            string baseDir = sourcePath != null ? Path.GetDirectoryName(sourcePath) : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            string name = (sourcePath != null ? Path.GetFileNameWithoutExtension(sourcePath) : "icon " + lettersBox.Text.Trim()) + " icons";
            string folder = UniqueFolder(baseDir, name);
            var copy = new Bitmap(master);
            bool ico = makeIco.Checked, fav = makeFav.Checked, png = makePng.Checked;
            string site = siteName.Text.Trim().Length > 0 ? siteName.Text.Trim() : "My site";
            var opt = Options();
            Color theme = opt.Background ?? Color.White;
            int id = ++job;
            makeBtn.Enabled = false; status.Text = "Making icons…";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<string> files = null; string error = null;
                try { files = IconMaker.WriteAll(copy, folder, ico, fav, png, site, theme, null); }
                catch (Exception ex) { error = BatchImagePanel.FriendlyError(ex); }
                finally { copy.Dispose(); }
                if (!IsHandleCreated || IsDisposed) return;
                BeginInvoke((Action)delegate
                {
                    if (id != job) return;
                    makeBtn.Enabled = master != null;
                    if (error != null) { status.Text = ""; MessageBox.Show(FindForm(), "Couldn't make the icons: " + error, "Icon Maker", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                    lastFolder = folder;
                    openFolderBtn.Visible = true; copyHtmlBtn.Visible = fav;
                    status.Text = "Made " + files.Count + " files in \"" + Path.GetFileName(folder) + "\"." + (fav ? " Put them at your site's root and paste the HTML into <head>." : "");
                });
            });
        }

        // "<name>", then "<name> (2)" and so on: an existing folder is never reused or overwritten.
        static string UniqueFolder(string dir, string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            string path = Path.Combine(dir, name);
            for (int i = 2; Directory.Exists(path) || File.Exists(path); i++) path = Path.Combine(dir, name + " (" + i + ")");
            return path;
        }
    }
}
