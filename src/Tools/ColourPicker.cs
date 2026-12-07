using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Konbini.Colours;

namespace Konbini
{
    public class ColourPickerTool : ITool
    {
        public string Name { get { return "Colour Picker"; } }
        public string Category { get { return "Images"; } }
        public string Description { get { return "Pick a colour from anywhere on screen or from an image, copy it as HEX, RGB or HSL, check its contrast, and get palettes that go with it."; } }
        public Control CreateView() { return new ColourPickerView(); }
    }

    /// <summary>A colour square that paints itself (Theme.Apply resets BackColor on every control).</summary>
    public class Swatch : Control
    {
        private Color colour = Color.Gray;
        public bool ShowHex = true;
        public Color Colour { get { return colour; } set { colour = value; Invalidate(); } }
        public Swatch()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var p = Theme.RoundRect(r, Math.Min(8, Height / 4f)))
            {
                using (var b = new SolidBrush(colour)) g.FillPath(b, p);
                using (var pen = new Pen(Color.FromArgb(60, 128, 128, 128))) g.DrawPath(pen, p);
            }
            if (ShowHex && Height >= 40)
                TextRenderer.DrawText(g, ColourUtil.Hex(colour), new Font(Theme.Body.FontFamily, Math.Max(9f, Math.Min(20f, Height / 5f)), FontStyle.Bold), ClientRectangle, ColourUtil.TextOn(colour),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>A row of colours. Click copies one; double-click makes it the main colour.</summary>
    public class PaletteStrip : Control
    {
        public Palette Palette;
        public event Action<Color> Copy, Use;
        private int hover = -1;
        private readonly ToolTip tip = new ToolTip();
        public PaletteStrip()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }
        int At(Point p) { int n = Palette == null ? 0 : Palette.Colours.Count; return n == 0 || p.X < 0 || p.X >= Width ? -1 : Math.Min(n - 1, p.X * n / Math.Max(1, Width)); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i = At(e.Location);
            if (i != hover) { hover = i; Invalidate(); if (i >= 0) tip.SetToolTip(this, ColourUtil.Hex(Palette.Colours[i]) + " · click to copy, double-click to use it"); }
        }
        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); }
        protected override void OnMouseClick(MouseEventArgs e) { int i = At(e.Location); if (i >= 0 && Copy != null) Copy(Palette.Colours[i]); }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { int i = At(e.Location); if (i >= 0 && Use != null) Use(Palette.Colours[i]); }
        protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            if (Palette == null || Palette.Colours.Count == 0) return;
            int n = Palette.Colours.Count;
            using (var clip = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8))
            {
                g.SetClip(clip);
                using (var small = new Font(Theme.Body.FontFamily, 8f))
                    for (int i = 0; i < n; i++)
                    {
                        int x0 = i * Width / n, x1 = (i + 1) * Width / n;
                        var c = Palette.Colours[i];
                        using (var b = new SolidBrush(c)) g.FillRectangle(b, x0, 0, x1 - x0, Height);
                        var fg = ColourUtil.TextOn(c);
                        var cell = new Rectangle(x0, 0, x1 - x0, Height);
                        bool label = Palette.Labels != null && i < Palette.Labels.Length;
                        // Text only where it fits; the tooltip always has the value.
                        if (x1 - x0 >= TextRenderer.MeasureText("#000000", small).Width + 4)
                        {
                            var top = new Rectangle(x0, label ? Height / 2 - 2 : 0, x1 - x0, label ? Height / 2 : Height);
                            TextRenderer.DrawText(g, ColourUtil.Hex(c), small, top, fg, TextFormatFlags.HorizontalCenter | (label ? TextFormatFlags.Top : TextFormatFlags.VerticalCenter) | TextFormatFlags.NoPadding);
                            if (label) TextRenderer.DrawText(g, Palette.Labels[i], small, new Rectangle(x0, 4, x1 - x0, Height / 2 - 4), Color.FromArgb(200, fg), TextFormatFlags.HorizontalCenter | TextFormatFlags.Bottom | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                        }
                        if (i == hover) using (var pen = new Pen(fg, 2)) g.DrawRectangle(pen, x0 + 2, 2, x1 - x0 - 5, Height - 5);
                    }
                g.ResetClip();
                using (var pen = new Pen(Color.FromArgb(60, 128, 128, 128))) g.DrawPath(pen, clip);
            }
        }
    }

    /// <summary>Full-screen eyedropper over a frozen screenshot of every monitor, with a magnifier.
    /// Click to pick, Esc or right-click to cancel, arrow keys move one pixel.</summary>
    public class ScreenEyedropper : Form
    {
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        static readonly IntPtr PerMonitorV2 = new IntPtr(-4);

        private readonly Bitmap shot;
        private readonly Point origin;
        private Point cur;
        public Color? Picked;
        const int Cells = 15, Zoom = 9, LoupeSize = Cells * Zoom;

        ScreenEyedropper(Bitmap shot, Rectangle bounds)
        {
            this.shot = shot; origin = bounds.Location;
            FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; Bounds = bounds;
            ShowInTaskbar = false; TopMost = true; KeyPreview = true; Cursor = Cursors.Cross;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            cur = PointToClient(Cursor.Position);
        }

        /// <summary>Shows the eyedropper; null if cancelled. The owner window is hidden while the screen is captured.</summary>
        public static Color? Pick(Form owner)
        {
            // Real pixels, not the scaled copy Windows gives an app that isn't DPI-aware. Best effort: older Windows lacks it.
            IntPtr old = IntPtr.Zero;
            try { old = SetThreadDpiAwarenessContext(PerMonitorV2); } catch (EntryPointNotFoundException) { }
            double opacity = owner != null ? owner.Opacity : 1;
            try
            {
                if (owner != null) { owner.Opacity = 0; owner.Update(); Application.DoEvents(); Thread.Sleep(180); }
                var bounds = SystemInformation.VirtualScreen;
                var shot = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
                try
                {
                    using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
                    using (var f = new ScreenEyedropper(shot, bounds)) { f.ShowDialog(); return f.Picked; }
                }
                finally { shot.Dispose(); }
            }
            finally
            {
                if (owner != null) { owner.Opacity = opacity; owner.Activate(); }
                if (old != IntPtr.Zero) try { SetThreadDpiAwarenessContext(old); } catch (EntryPointNotFoundException) { }
            }
        }

        Color At(Point p)
        {
            int x = Math.Max(0, Math.Min(shot.Width - 1, p.X)), y = Math.Max(0, Math.Min(shot.Height - 1, p.Y));
            var c = shot.GetPixel(x, y); return Color.FromArgb(c.R, c.G, c.B);
        }

        Rectangle LoupeRect(Point p)
        {
            int w = LoupeSize + 2, h = LoupeSize + 30, x = p.X + 24, y = p.Y + 24;
            if (x + w > ClientSize.Width) x = p.X - 24 - w;
            if (y + h > ClientSize.Height) y = p.Y - 24 - h;
            return new Rectangle(x, y, w, h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.DrawImage(shot, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);
            var r = LoupeRect(cur);
            if (!Rectangle.Inflate(r, 2, 2).IntersectsWith(e.ClipRectangle)) return;
            g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half;
            var src = new Rectangle(cur.X - Cells / 2, cur.Y - Cells / 2, Cells, Cells);
            g.FillRectangle(Brushes.Black, r);
            g.DrawImage(shot, new Rectangle(r.X + 1, r.Y + 1, LoupeSize, LoupeSize), src, GraphicsUnit.Pixel);
            g.PixelOffsetMode = PixelOffsetMode.Default;
            using (var grid = new Pen(Color.FromArgb(40, 255, 255, 255)))
                for (int i = 1; i < Cells; i++) { g.DrawLine(grid, r.X + 1 + i * Zoom, r.Y + 1, r.X + 1 + i * Zoom, r.Y + LoupeSize); g.DrawLine(grid, r.X + 1, r.Y + 1 + i * Zoom, r.X + LoupeSize, r.Y + 1 + i * Zoom); }
            var mid = new Rectangle(r.X + 1 + Cells / 2 * Zoom, r.Y + 1 + Cells / 2 * Zoom, Zoom, Zoom);
            g.DrawRectangle(Pens.Black, mid.X - 1, mid.Y - 1, mid.Width + 1, mid.Height + 1);
            g.DrawRectangle(Pens.White, mid);
            var c = At(cur);
            var label = new Rectangle(r.X, r.Y + LoupeSize + 2, r.Width, 28);
            using (var b = new SolidBrush(c)) g.FillRectangle(b, label);
            TextRenderer.DrawText(g, ColourUtil.Hex(c) + "  Esc to cancel", Theme.Bold, label, ColourUtil.TextOn(c), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            g.DrawRectangle(Pens.White, r.X, r.Y, r.Width - 1, r.Height - 1); // inside r: a pen at r.Right/r.Bottom would be left behind as a trail
        }

        void MoveTo(Point p)
        {
            var before = LoupeRect(cur); cur = p;
            Invalidate(Rectangle.Inflate(before, 2, 2)); Invalidate(Rectangle.Inflate(LoupeRect(cur), 2, 2));
        }

        protected override void OnMouseMove(MouseEventArgs e) { MoveTo(e.Location); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) Picked = At(e.Location);
            Close();
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            int dx = e.KeyCode == Keys.Left ? -1 : e.KeyCode == Keys.Right ? 1 : 0, dy = e.KeyCode == Keys.Up ? -1 : e.KeyCode == Keys.Down ? 1 : 0;
            if (dx != 0 || dy != 0) { Cursor.Position = new Point(Cursor.Position.X + dx, Cursor.Position.Y + dy); MoveTo(PointToClient(Cursor.Position)); }
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { Picked = At(cur); Close(); }
            else if (e.KeyCode == Keys.Escape) Close();
        }
    }

    public class ColourPickerView : UserControl, IAcceptFiles
    {
        private readonly Swatch big;
        private readonly TextBox hexBox;
        private readonly TableLayoutPanel formats;
        private readonly Label status, imageHint;
        private readonly PictureBox picture;
        private readonly FlowLayoutPanel recent;
        private readonly Panel palettes;
        private readonly ComboBox exportFormat;
        private readonly Button pickBtn, openBtn, shuffleBtn;
        private Color colour = Color.FromArgb(59, 130, 246);
        private Bitmap image;
        private Palette imagePalette;
        private int ideasSeed = Environment.TickCount;
        private bool settingHex;
        private readonly List<Color> recentColours = new List<Color>();
        private readonly ToolTip recentTip = new ToolTip(), formatTip = new ToolTip();
        const int MaxRecent = 24;

        /// <summary>Test switch: where the recent colours are kept.</summary>
        public static string RootOverride;
        static string RecentFile
        {
            get
            {
                string dir = RootOverride ?? Path.Combine(AppInfo.Portable ? AppInfo.PortableDataDir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Konbini"), "");
                return Path.Combine(dir, "recent-colours.txt");
            }
        }

        public Color Colour { get { return colour; } }

        public ColourPickerView()
        {
            Dock = DockStyle.Fill; Font = Theme.Body; BackColor = Theme.Bg;
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);

            // ---- left: the colour, an image to pick from, recent colours ----
            var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0, 0, 6, 0), AutoScroll = true };
            left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.AutoScroll = false; left.HorizontalScroll.Maximum = 0; left.HorizontalScroll.Visible = false; left.HorizontalScroll.Enabled = false; left.AutoScroll = true;
            root.Controls.Add(left, 0, 0);

            var colourCard = new Card { Title = "COLOUR", Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 8) };
            var body = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            big = new Swatch { Dock = DockStyle.Fill, Height = 64, Margin = new Padding(0, 0, 0, 8) };
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = Padding.Empty };
            pickBtn = Theme.PrimaryButton("Pick from screen");
            openBtn = Theme.SecondaryButton("Open image…");
            hexBox = new TextBox { Width = 150, MaxLength = 40 };
            var hexFrame = Ui.Frame(hexBox);
            // One line tall, like the buttons beside it, with room for descenders.
            int line = TextRenderer.MeasureText("Ag", Theme.Body).Height, rowH = line + Math.Max(10, line * 2 / 3);
            hexFrame.Height = rowH;
            foreach (var b in new[] { pickBtn, openBtn }) { b.Padding = new Padding(b.Padding.Left, 0, b.Padding.Right, 0); b.MinimumSize = new Size(0, rowH); b.MaximumSize = new Size(0, rowH); b.Margin = new Padding(0, 3, 6, 3); }
            buttons.Controls.AddRange(new Control[] { pickBtn, openBtn });
            // Name and value on each row; click a value to copy it. One line each, so the card measures its height right.
            formats = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 6, 0, 0) };
            formats.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            formats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            hexFrame.Dock = DockStyle.Fill; hexFrame.Margin = new Padding(0, 6, 0, 0);
            body.Controls.Add(big); body.Controls.Add(buttons); body.Controls.Add(hexFrame); body.Controls.Add(formats);
            colourCard.Controls.Add(body);
            // Sized from the body's real height: as an AutoSize card it measured the body at another width and came out too tall.
            colourCard.AutoSize = false;
            body.SizeChanged += delegate { colourCard.Height = body.Height + colourCard.Padding.Vertical; };
            left.Controls.Add(colourCard, 0, 0);

            var imageCard = new Card { Title = "PICK FROM AN IMAGE", Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
            picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Cursor = Cursors.Cross, MinimumSize = new Size(0, 80) };
            imageHint = Theme.MutedLabel("Open, drop or paste (Ctrl+V) an image, then click it to pick a colour. Its main colours appear as a palette.");
            imageHint.Dock = DockStyle.Top; imageHint.UseMnemonic = false;
            imageCard.Controls.Add(picture); imageCard.Controls.Add(imageHint);
            left.Controls.Add(imageCard, 0, 1);

            var recentCard = new Card { Title = "RECENT", Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
            recent = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, MinimumSize = new Size(0, 30) };
            recentCard.Controls.Add(recent);
            left.Controls.Add(recentCard, 0, 2);
            // The image card takes the space left over, but never less than this: below it the column scrolls instead.
            EventHandler leftTheme = delegate { if (left.IsHandleCreated) Theme.NativeTheme(left, Theme.IsDark ? "DarkMode_Explorer" : null); };
            const int MinImage = 220;
            EventHandler fitLeft = delegate
            {
                int other = colourCard.Height + colourCard.Margin.Vertical + recentCard.Height + recentCard.Margin.Vertical;
                bool tight = left.ClientSize.Height - other < MinImage;
                var want = tight ? new RowStyle(SizeType.Absolute, MinImage) : new RowStyle(SizeType.Percent, 100);
                if (left.RowStyles[1].SizeType != want.SizeType) { left.RowStyles[1] = want; left.PerformLayout(); leftTheme(null, EventArgs.Empty); }
            };
            left.HandleCreated += leftTheme; left.BackColorChanged += leftTheme;
            left.Resize += fitLeft; colourCard.SizeChanged += fitLeft; recentCard.SizeChanged += fitLeft;

            // ---- right: palettes ----
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(6, 0, 0, 0) };
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.Controls.Add(right, 1, 0);
            var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 0, 0, 6) };
            shuffleBtn = Theme.SecondaryButton("New ideas");
            exportFormat = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
            exportFormat.Items.AddRange(new object[] { "HEX list", "CSS variables", "JSON array" });
            exportFormat.SelectedIndex = 0;
            status = Theme.MutedLabel("Click a colour in a palette to copy it; double-click to build palettes from it."); status.UseMnemonic = false;
            var copyAs = Ui.L("Copy palettes as:");
            bar.Controls.AddRange(new Control[] { shuffleBtn, copyAs, exportFormat, status });
            bar.SetFlowBreak(exportFormat, true);
            right.Controls.Add(bar, 0, 0);
            palettes = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            palettes.AutoScroll = false; palettes.HorizontalScroll.Maximum = 0; palettes.HorizontalScroll.Visible = false; palettes.HorizontalScroll.Enabled = false; palettes.AutoScroll = true;
            EventHandler scrollTheme = delegate { if (palettes.IsHandleCreated) Theme.NativeTheme(palettes, Theme.IsDark ? "DarkMode_Explorer" : null); };
            palettes.HandleCreated += scrollTheme; palettes.BackColorChanged += scrollTheme;
            right.Controls.Add(palettes, 0, 1);

            pickBtn.Click += delegate { PickFromScreen(); };
            openBtn.Click += delegate { OpenDialog(); };
            shuffleBtn.Click += delegate { ideasSeed = Environment.TickCount ^ new Random().Next(); ShowPalettes(); status.Text = "New palette ideas."; };
            big.Click += delegate { CopyText(ColourUtil.Hex(colour)); };
            hexBox.TextChanged += delegate
            {
                if (settingHex) return;
                var c = ColourUtil.Parse(hexBox.Text);
                if (c.HasValue && c.Value.ToArgb() != colour.ToArgb()) SetColour(c.Value, false, false);
            };
            hexBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; var c = ColourUtil.Parse(hexBox.Text); if (c.HasValue) SetColour(c.Value, true, true); else status.Text = "Type a colour like #3B82F6, rgb(59, 130, 246) or hsl(217, 91%, 60%)."; } };
            hexBox.Leave += delegate { AddRecent(colour); SetHex(); };
            picture.MouseClick += (s, e) => { var c = ImageColourAt(e.Location); if (c.HasValue) SetColour(c.Value, true, true); };
            picture.MouseMove += (s, e) => { var c = ImageColourAt(e.Location); if (c.HasValue) status.Text = ColourUtil.Hex(c.Value) + " under the pointer. Click to pick it."; };
            picture.Click += delegate { if (image == null) OpenDialog(); };
            Ui.Cue(hexBox, "#3B82F6 or rgb(…)");
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                AllowDrop = true;
                DragEnter += (s, e) => { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
                DragDrop += (s, e) => { var f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f != null) AddFiles(f); };
            }
            Theme.Apply(this);
            Settings.Changed += OnThemeChanged;
            Disposed += delegate { Settings.Changed -= OnThemeChanged; recentTip.Dispose(); formatTip.Dispose(); if (image != null) image.Dispose(); var old = picture.Image; picture.Image = null; if (old != null) old.Dispose(); };
            LoadRecent();
            SetColour(recentColours.Count > 0 ? recentColours[0] : colour, false, true);
        }

        // Swatches paint their parent's colour around their rounded corners: redraw after a theme change.
        void OnThemeChanged(object sender, EventArgs e) { if (IsDisposed) return; ShowPalettes(); ShowRecent(); big.Invalidate(); }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.O)) { OpenDialog(); return true; }
            if (keyData == (Keys.Control | Keys.V) && !(ActiveControl is FramedInput) && !(ActiveControl is TextBox))
            {
                if (Clipboard.ContainsImage()) { using (var img = Clipboard.GetImage()) if (img != null) LoadImage(new Bitmap(img), "Pasted image"); return true; }
                if (Clipboard.ContainsText()) { var c = ColourUtil.Parse(Clipboard.GetText()); if (c.HasValue) { SetColour(c.Value, true, true); return true; } }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        public void AddFiles(IList<string> files)
        {
            var f = files.FirstOrDefault(ImageUtil.IsImage);
            if (f != null) OpenImage(f);
        }

        private void OpenDialog()
        {
            using (var d = new OpenFileDialog { Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp", Title = "Choose an image to pick colours from" })
                if (d.ShowDialog(FindForm()) == DialogResult.OK) OpenImage(d.FileName);
        }

        public void OpenImage(string path)
        {
            try
            {
                Bitmap bmp;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var img = Image.FromStream(fs)) bmp = new Bitmap(img);
                LoadImage(bmp, Path.GetFileName(path));
            }
            catch (Exception ex)
            {
                MessageBox.Show(FindForm(), ex is ArgumentException || ex is OutOfMemoryException ? "That file isn't a readable image." : "Couldn't open it: " + BatchImagePanel.FriendlyError(ex), "Colour Picker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void LoadImage(Bitmap bmp, string name)
        {
            if (image != null) image.Dispose();
            image = bmp;
            var old = picture.Image; picture.Image = ImageUtil.Shrunk(bmp, 1024); if (old != null) old.Dispose();
            imagePalette = Palettes.FromImage(bmp, 6);
            imageHint.Text = name + " · " + bmp.Width + "×" + bmp.Height + ". Click it to pick a colour.";
            // Start from the most vivid of its main colours, not a dark or grey background.
            var start = imagePalette.Colours.OrderByDescending(c => { double h, s, l; ColourUtil.ToHsl(c, out h, out s, out l); return s * (1 - Math.Abs(l - 0.5) * 1.6); }).FirstOrDefault();
            if (imagePalette.Colours.Count > 0) SetColour(start, true, true);
            else ShowPalettes();
            status.Text = "The image's main colours are the first palette.";
        }

        private Color? ImageColourAt(Point p)
        {
            if (image == null) return null;
            var cs = picture.ClientSize;
            float k = Math.Min(cs.Width / (float)image.Width, cs.Height / (float)image.Height);
            float ox = (cs.Width - image.Width * k) / 2, oy = (cs.Height - image.Height * k) / 2;
            int x = (int)((p.X - ox) / k), y = (int)((p.Y - oy) / k);
            if (x < 0 || y < 0 || x >= image.Width || y >= image.Height) return null;
            var c = image.GetPixel(x, y);
            return Color.FromArgb(c.R, c.G, c.B);
        }

        private void PickFromScreen()
        {
            var c = ScreenEyedropper.Pick(FindForm());
            if (c.HasValue) { SetColour(c.Value, true, true); CopyText(ColourUtil.Hex(c.Value)); }
        }

        /// <summary>Makes a colour the main one: updates the swatch, formats, contrast and palettes.</summary>
        public void SetColour(Color c, bool remember, bool updateHex)
        {
            colour = Color.FromArgb(c.R, c.G, c.B);
            big.Colour = colour;
            if (updateHex) SetHex();
            ShowFormats();
            if (remember) AddRecent(colour);
            ShowPalettes();
        }

        private void SetHex() { settingHex = true; hexBox.Text = ColourUtil.Hex(colour); settingHex = false; }

        private void ShowFormats()
        {
            var list = ColourUtil.Formats(colour);
            double w = ColourUtil.Contrast(colour, Color.White), bk = ColourUtil.Contrast(colour, Color.Black);
            // Contrast rows too: not copied, but one line each like the rest.
            list.Add(new KeyValuePair<string, string>("White text", w.ToString("0.0") + ":1 · " + ColourUtil.Grade(w)));
            list.Add(new KeyValuePair<string, string>("Black text", bk.ToString("0.0") + ":1 · " + ColourUtil.Grade(bk)));
            if (formats.Controls.Count == 0)
            {
                formats.SuspendLayout();
                for (int i = 0; i < list.Count; i++)
                {
                    var name = new Label { AutoSize = true, Font = Theme.Bold, Margin = new Padding(0, 5, 8, 0), UseMnemonic = false };
                    var value = new Label { AutoSize = true, Margin = new Padding(0, 5, 10, 0), UseMnemonic = false, Cursor = Cursors.Hand };
                    var v = value;
                    value.Click += delegate { CopyText(v.Text); };
                    formatTip.SetToolTip(value, "Click to copy");
                    formats.Controls.Add(name, 0, i); formats.Controls.Add(value, 1, i);
                }
                var hint = Theme.MutedLabel("Click a value to copy it."); hint.Margin = new Padding(0, 6, 0, 0);
                formats.Controls.Add(hint, 0, list.Count); formats.SetColumnSpan(hint, 2);
                Theme.Apply(formats.Parent != null && formats.Parent.Parent != null ? formats.Parent.Parent : formats);
                formats.ResumeLayout();
            }
            for (int i = 0; i < list.Count; i++)
            {
                formats.GetControlFromPosition(0, i).Text = list[i].Key;
                formats.GetControlFromPosition(1, i).Text = list[i].Value;
            }
        }

        public List<Palette> CurrentPalettes()
        {
            var list = new List<Palette>();
            if (imagePalette != null && imagePalette.Colours.Count > 0) list.Add(imagePalette);
            list.AddRange(Palettes.Ideas(colour, ideasSeed, 3));
            list.AddRange(Palettes.From(colour));
            return list;
        }

        private void ShowPalettes()
        {
            var scroll = palettes.AutoScrollPosition;
            palettes.SuspendLayout();
            foreach (Control c in palettes.Controls.Cast<Control>().ToList()) c.Dispose();
            palettes.Controls.Clear();
            var list = CurrentPalettes();
            // Docked to the top, so the last one added is the topmost: add in reverse.
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var p = list[i];
                var group = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(0, 0, 8, 14) };
                group.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                group.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                var name = new Label { AutoSize = true, Font = Theme.Bold, Text = p.Name, UseMnemonic = false, Margin = new Padding(0, 6, 0, 0) };
                var copy = Theme.SecondaryButton("Copy");
                var note = Theme.MutedLabel(p.Note); note.UseMnemonic = false; note.AutoSize = false; note.AutoEllipsis = true; note.Dock = DockStyle.Fill;
                note.Height = TextRenderer.MeasureText("Ag", Theme.Body).Height + 4; note.Margin = new Padding(0, 0, 0, 4);
                var strip = new PaletteStrip { Palette = p, Dock = DockStyle.Fill, Height = p.Labels != null ? 64 : 52, Margin = Padding.Empty };
                var pal = p;
                copy.Click += delegate { CopyText(Palettes.Export(pal, Math.Max(0, exportFormat.SelectedIndex))); status.Text = "Copied the " + pal.Name + " palette (" + exportFormat.SelectedItem + ")."; };
                strip.Copy += c => CopyText(ColourUtil.Hex(c));
                strip.Use += c => SetColour(c, true, true);
                group.Controls.Add(name, 0, 0); group.Controls.Add(copy, 1, 0);
                group.Controls.Add(note, 0, 1); group.SetColumnSpan(note, 2);
                group.Controls.Add(strip, 0, 2); group.SetColumnSpan(strip, 2);
                palettes.Controls.Add(group);
            }
            Theme.Apply(palettes);
            palettes.ResumeLayout();
            palettes.AutoScrollPosition = new Point(-scroll.X, -scroll.Y);
        }

        private void CopyText(string text)
        {
            try { Clipboard.SetText(text); status.Text = "Copied " + (text.Length > 60 ? text.Substring(0, 57) + "…" : text.Replace("\r\n", " ")) + "."; }
            catch (ExternalException) { status.Text = "The clipboard is busy; try again."; }
        }

        // ---- recent colours ----

        private void AddRecent(Color c)
        {
            recentColours.RemoveAll(x => x.ToArgb() == c.ToArgb());
            recentColours.Insert(0, c);
            if (recentColours.Count > MaxRecent) recentColours.RemoveRange(MaxRecent, recentColours.Count - MaxRecent);
            ShowRecent();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RecentFile));
                File.WriteAllLines(RecentFile, recentColours.Select(ColourUtil.Hex).ToArray(), new UTF8Encoding(false));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void LoadRecent()
        {
            try
            {
                if (File.Exists(RecentFile))
                    foreach (var line in File.ReadAllLines(RecentFile).Take(MaxRecent)) { var c = ColourUtil.Parse(line); if (c.HasValue) recentColours.Add(c.Value); }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            ShowRecent();
        }

        private void ShowRecent()
        {
            recent.SuspendLayout();
            foreach (Control c in recent.Controls.Cast<Control>().ToList()) c.Dispose();
            recent.Controls.Clear();
            if (recentColours.Count == 0) { var l = Theme.MutedLabel("Colours you pick appear here."); l.Margin = new Padding(0, 6, 0, 0); recent.Controls.Add(l); }
            var tip = recentTip; tip.RemoveAll();
            foreach (var c in recentColours)
            {
                var s = new Swatch { Colour = c, ShowHex = false, Size = new Size(28, 28), Margin = new Padding(0, 0, 6, 6) };
                var col = c;
                s.Click += delegate { SetColour(col, true, true); };
                tip.SetToolTip(s, ColourUtil.Hex(c));
                recent.Controls.Add(s);
            }
            Theme.Apply(recent.Parent ?? recent); // from the card, so the row gets the card's colour
            recent.ResumeLayout();
        }
    }
}
