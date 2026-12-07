using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Konbini.Thumbs;

namespace Konbini
{
    /// <summary>Implemented by tool views that aren't a batch list but still take files (Home's "Open tool").</summary>
    public interface IAcceptFiles { void AddFiles(IList<string> files); }

    public class ThumbnailHelperTool : ITool
    {
        public string Name { get { return "Thumbnail Helper"; } }
        public string Category { get { return "Images"; } }
        public string Description { get { return "Check a YouTube thumbnail against what works (readable text, contrast, a big clear subject) and get improved versions to compare as they'd look on YouTube."; } }
        public Control CreateView() { return new ThumbnailHelperView(); }
    }

    public class ThumbnailHelperView : UserControl, IAcceptFiles
    {
        private readonly PictureBox original;
        private readonly Label fileLabel, scoreLabel, status;
        private readonly FlowLayoutPanel checks, tiles;
        private readonly TextBox textBox;
        private readonly Button openBtn, makeBtn;
        private readonly ComboBox viewMode;
        private readonly CheckBox darkMode;
        private ThumbReport report;
        private List<ThumbVariant> variants = new List<ThumbVariant>();
        private int job;

        public ThumbnailHelperView()
        {
            Dock = DockStyle.Fill; Font = Theme.Body; BackColor = Theme.Bg;
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);

            // ---- left: your thumbnail, text, score card ----
            var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0, 0, 6, 0) };
            left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.Controls.Add(left, 0, 0);

            var yours = new Card { Title = "YOUR THUMBNAIL", Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 8) };
            var yoursBody = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
            yoursBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            original = new PictureBox { Dock = DockStyle.Top, SizeMode = PictureBoxSizeMode.Zoom, Height = 160, BackColor = Theme.Input, Cursor = Cursors.Hand };
            fileLabel = Theme.MutedLabel("Open an image or drop it here. Use your thumbnail design, or a frame from the video.");
            fileLabel.MaximumSize = new Size(380, 0); fileLabel.UseMnemonic = false;
            openBtn = Theme.SecondaryButton("Open image…");
            yoursBody.Controls.Add(original); yoursBody.Controls.Add(fileLabel); yoursBody.Controls.Add(openBtn);
            yours.Controls.Add(yoursBody);
            left.Controls.Add(yours, 0, 0);

            var textCard = new Card { Title = "TEXT (OPTIONAL)", Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 8) };
            var textBody = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            textBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            textBody.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            textBox = new TextBox { Dock = DockStyle.Fill, MaxLength = 60, Margin = new Padding(0, 5, 6, 0) };
            makeBtn = Theme.PrimaryButton("Make versions");
            var textHint = Theme.MutedLabel("1–4 words work best, e.g. \"I QUIT\" or \"$5 vs $500\". Leave empty if the picture already has its text.");
            textHint.MaximumSize = new Size(380, 0); textHint.UseMnemonic = false;
            textBody.Controls.Add(textBox, 0, 0); textBody.Controls.Add(makeBtn, 1, 0);
            textBody.Controls.Add(textHint, 0, 1); textBody.SetColumnSpan(textHint, 2);
            textCard.Controls.Add(textBody);
            left.Controls.Add(textCard, 0, 1);

            var scoreCard = new Card { Title = "SCORE", Dock = DockStyle.Fill, Margin = Padding.Empty };
            scoreLabel = new Label { AutoSize = true, Font = new Font(Theme.Body.FontFamily, 20f, FontStyle.Bold), Text = "–", Dock = DockStyle.Top };
            checks = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
            checks.SizeChanged += delegate { FitChecks(); };
            scoreCard.Controls.Add(checks); scoreCard.Controls.Add(scoreLabel);
            left.Controls.Add(scoreCard, 0, 2);

            // ---- right: versions previewed as YouTube cards ----
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(6, 0, 0, 0) };
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.Controls.Add(right, 1, 0);
            var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6), WrapContents = true };
            viewMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
            viewMode.Items.AddRange(new object[] { "Home feed (360×202)", "Up next sidebar (168×94)", "Big (640×360)" });
            viewMode.SelectedIndex = 0;
            darkMode = new CheckBox { Text = "Dark mode", Checked = true, AutoSize = true, Margin = new Padding(12, 7, 0, 0) };
            status = Theme.MutedLabel(""); status.Margin = new Padding(12, 7, 0, 0); status.UseMnemonic = false;
            bar.Controls.AddRange(new Control[] { Ui.L("Preview as:"), viewMode, darkMode, status });
            right.Controls.Add(bar, 0, 0);
            tiles = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true };
            right.Controls.Add(tiles, 0, 1);
            // Vertical scrolling only, with dark scrollbars in dark mode.
            foreach (var p in new ScrollableControl[] { checks, tiles })
            {
                var sc = p;
                sc.AutoScroll = false; sc.HorizontalScroll.Maximum = 0; sc.HorizontalScroll.Visible = false; sc.HorizontalScroll.Enabled = false; sc.AutoScroll = true;
                EventHandler theme = delegate { if (sc.IsHandleCreated) Theme.NativeTheme(sc, Theme.IsDark ? "DarkMode_Explorer" : null); };
                sc.HandleCreated += theme; sc.BackColorChanged += theme;
            }

            openBtn.Click += delegate { OpenDialog(); };
            original.Click += delegate { OpenDialog(); };
            makeBtn.Click += delegate { if (report != null) MakeVersions(); else OpenDialog(); };
            textBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; makeBtn.PerformClick(); } };
            viewMode.SelectedIndexChanged += delegate { ShowTiles(); };
            darkMode.CheckedChanged += delegate { ShowTiles(); };
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                AllowDrop = true;
                DragEnter += (s, e) => { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
                DragDrop += (s, e) => { var f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f != null) AddFiles(f); };
            }
            Theme.Apply(this);
            ShowEmpty();
        }

        public void AddFiles(IList<string> files)
        {
            var f = files.FirstOrDefault(ImageUtil.IsImage);
            if (f != null) Open(f);
        }

        private void OpenDialog()
        {
            using (var d = new OpenFileDialog { Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff", Title = "Choose your thumbnail or a frame" })
                if (d.ShowDialog(FindForm()) == DialogResult.OK) Open(d.FileName);
        }

        /// <summary>Analyses the image, then makes the versions. Runs on a worker; the newest request wins.</summary>
        public void Open(string path)
        {
            int id = Interlocked.Increment(ref job);
            SetBusy("Checking your thumbnail…");
            string text = textBox.Text;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                ThumbReport r = null; List<ThumbVariant> v = null; string error = null;
                Func<bool> stale = () => id != job;
                try
                {
                    r = ThumbAnalyzer.Analyse(path, stale);
                    v = ThumbMaker.Make(r, text, stale);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { error = ex is OutOfMemoryException || ex is ArgumentException ? "That file isn't a readable image." : BatchImagePanel.FriendlyError(ex); }
                Deliver(id, r, v, error);
            });
        }

        private void MakeVersions()
        {
            int id = Interlocked.Increment(ref job);
            var r = report; string text = textBox.Text;
            SetBusy("Making versions…");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<ThumbVariant> v = null; string error = null;
                try { v = ThumbMaker.Make(r, text, () => id != job); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { error = BatchImagePanel.FriendlyError(ex); }
                Deliver(id, null, v, error);
            });
        }

        private void Deliver(int id, ThumbReport r, List<ThumbVariant> v, string error)
        {
            Action drop = () => { if (r != null) r.Dispose(); if (v != null) foreach (var x in v) x.Dispose(); };
            if (!IsHandleCreated || IsDisposed) { drop(); return; }
            try
            {
                BeginInvoke((Action)delegate
                {
                    if (id != job) { drop(); return; }
                    makeBtn.Enabled = openBtn.Enabled = true;
                    if (error != null) { status.Text = ""; MessageBox.Show(FindForm(), error, "Thumbnail Helper", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                    if (r != null) { if (report != null) report.Dispose(); report = r; ShowReport(); }
                    if (v != null) { foreach (var x in variants) x.Dispose(); variants = v; ShowTiles(); }
                    status.Text = variants.Count + (variants.Count == 1 ? " version" : " versions") + ". Export the one you like." + (textBox.Text.Trim().Length == 0 ? " Add text for more layouts." : "");
                });
            }
            catch (InvalidOperationException) { drop(); }
        }

        private void SetBusy(string text)
        {
            status.Text = text;
            makeBtn.Enabled = openBtn.Enabled = false;
        }

        private void ShowEmpty()
        {
            scoreLabel.Text = "–";
            checks.Controls.Clear();
            checks.Controls.Add(Theme.MutedLabel("Open a thumbnail to see what's working and what to fix."));
        }

        private void ShowReport()
        {
            var old = original.Image; original.Image = new Bitmap(report.Canvas); if (old != null) old.Dispose();
            fileLabel.Text = Path.GetFileName(report.Path) + " · " + report.SourceW + "×" + report.SourceH + " · " + ImageUtil.FormatBytes(report.FileBytes) +
                (report.Words.Count > 0 ? "\nText found: \"" + report.Text + "\"" : "");
            scoreLabel.Text = report.Score + " / 100";
            scoreLabel.ForeColor = report.Score >= 80 ? Color.FromArgb(52, 168, 83) : report.Score >= 55 ? Color.FromArgb(230, 160, 20) : Color.FromArgb(217, 70, 60);
            checks.SuspendLayout();
            checks.Controls.Clear();
            foreach (var c in report.Checks)
            {
                var row = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 8) };
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 22));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                var icon = new Label { AutoSize = true, Font = Theme.Bold, Margin = new Padding(0, 1, 0, 0),
                    Text = c.Level == CheckLevel.Good ? "✓" : c.Level == CheckLevel.Tip ? "!" : "✗",
                    ForeColor = c.Level == CheckLevel.Good ? Color.FromArgb(52, 168, 83) : c.Level == CheckLevel.Tip ? Color.FromArgb(230, 160, 20) : Color.FromArgb(217, 70, 60) };
                var title = new Label { AutoSize = true, Font = Theme.Bold, Text = c.Title, UseMnemonic = false, Margin = Padding.Empty };
                var detail = Theme.MutedLabel(c.Detail); detail.UseMnemonic = false; detail.Margin = Padding.Empty;
                row.Controls.Add(icon, 0, 0); row.Controls.Add(title, 1, 0); row.Controls.Add(detail, 1, 1);
                checks.Controls.Add(row);
            }
            Theme.Apply(checks);
            // Theme.Apply resets label colours; put the coloured icons back.
            int i = 0;
            foreach (TableLayoutPanel row in checks.Controls)
            {
                var c = report.Checks[i++];
                row.Controls[0].ForeColor = c.Level == CheckLevel.Good ? Color.FromArgb(52, 168, 83) : c.Level == CheckLevel.Tip ? Color.FromArgb(230, 160, 20) : Color.FromArgb(217, 70, 60);
            }
            checks.ResumeLayout();
            FitChecks();
        }

        private void FitChecks()
        {
            int w = Math.Max(120, checks.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 30);
            foreach (Control row in checks.Controls)
            {
                row.MaximumSize = new Size(w + 26, 0);
                foreach (Control l in row.Controls) if (l is Label && ((Label)l).Text.Length > 2) l.MaximumSize = new Size(w, 0);
            }
        }

        private void ShowTiles()
        {
            tiles.SuspendLayout();
            foreach (Control c in tiles.Controls.Cast<Control>().ToList())
            {
                var pb = c.Controls.OfType<PictureBox>().FirstOrDefault();
                if (pb != null && pb.Image != null) pb.Image.Dispose();
                c.Dispose();
            }
            tiles.Controls.Clear();
            int mode = Math.Max(0, viewMode.SelectedIndex);
            // The original comes first so the versions can be compared with it. It's shown, not owned: never disposed here.
            var shown = new List<ThumbVariant>();
            if (report != null && variants.Count > 0)
                shown.Add(new ThumbVariant { Name = "Your original", Why = "Score " + report.Score + " / 100. Compare the versions with this.", Image = report.Canvas });
            shown.AddRange(variants);
            foreach (var v in shown)
            {
                bool isOriginal = !variants.Contains(v);
                var mock = Mock(v.Image, mode, darkMode.Checked);
                var tile = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Margin = new Padding(0, 0, 14, 14) };
                var pb = new PictureBox { Image = mock, SizeMode = PictureBoxSizeMode.AutoSize, Margin = Padding.Empty };
                var name = new Label { AutoSize = true, Font = Theme.Bold, Text = v.Name, UseMnemonic = false, Margin = new Padding(0, 6, 0, 0) };
                var why = Theme.MutedLabel(v.Why); why.MaximumSize = new Size(Math.Max(220, mock.Width), 0); why.UseMnemonic = false; why.Margin = Padding.Empty;
                var export = Theme.SecondaryButton("Export…");
                var variant = v;
                export.Click += delegate { Export(variant); };
                tile.Controls.Add(pb); tile.Controls.Add(name); tile.Controls.Add(why);
                if (!isOriginal) tile.Controls.Add(export); else export.Dispose();
                tiles.Controls.Add(tile);
            }
            Theme.Apply(tiles);
            if (tiles.IsHandleCreated) Theme.NativeTheme(tiles, Theme.IsDark ? "DarkMode_Explorer" : null);
            tiles.ResumeLayout();
        }

        /// <summary>The thumbnail as YouTube shows it: rounded corners, the length badge, a placeholder title and
        /// channel line, on a dark or light page.</summary>
        public static Bitmap Mock(Bitmap thumb, int mode, bool dark)
        {
            int tw = mode == 1 ? 168 : mode == 2 ? 640 : 360, th = tw * 9 / 16;
            bool side = mode == 1;
            int w = side ? tw + 210 : tw, h = side ? th + 8 : th + 74;
            var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            Color page = dark ? Color.FromArgb(15, 15, 15) : Color.White, line = dark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(222, 222, 222);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(page);
                g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var r = new RectangleF(0, 0, tw, th);
                using (var path = Theme.RoundRect(r, mode == 1 ? 6 : 10))
                {
                    g.SetClip(path);
                    g.DrawImage(thumb, r);
                    g.ResetClip();
                }
                using (var f = new Font("Segoe UI", mode == 1 ? 7.5f : 9f, FontStyle.Bold, GraphicsUnit.Point))
                {
                    var sz = g.MeasureString("12:34", f);
                    var badge = new RectangleF(tw - sz.Width - 8, th - sz.Height - 6, sz.Width + 2, sz.Height);
                    using (var p = Theme.RoundRect(badge, 3)) using (var b = new SolidBrush(Color.FromArgb(205, 0, 0, 0))) g.FillPath(b, p);
                    g.DrawString("12:34", f, Brushes.White, badge.X + 1, badge.Y);
                }
                using (var b = new SolidBrush(line))
                {
                    if (side)
                    {
                        g.FillRectangle(b, tw + 10, 4, 180, 11); g.FillRectangle(b, tw + 10, 20, 130, 11); g.FillRectangle(b, tw + 10, 42, 90, 8);
                    }
                    else
                    {
                        g.FillEllipse(b, 0, th + 12, 36, 36);
                        g.FillRectangle(b, 48, th + 14, Math.Min(tw - 60, 270), 12); g.FillRectangle(b, 48, th + 32, Math.Min(tw - 100, 190), 12); g.FillRectangle(b, 48, th + 54, 120, 9);
                    }
                }
            }
            return bmp;
        }

        private void Export(ThumbVariant v)
        {
            string dir = report != null ? Path.GetDirectoryName(report.Path) : null;
            string baseName = report != null ? Path.GetFileNameWithoutExtension(report.Path) : "thumbnail";
            using (var d = new SaveFileDialog
            {
                Filter = "JPEG (best for YouTube)|*.jpg|PNG|*.png", InitialDirectory = dir,
                FileName = baseName + "_" + BatchImagePanel.SafeSuffix(v.Name) + ".jpg", OverwritePrompt = true, Title = "Export thumbnail"
            })
            {
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                if (report != null && string.Equals(Path.GetFullPath(d.FileName), Path.GetFullPath(report.Path), StringComparison.OrdinalIgnoreCase))
                { MessageBox.Show(FindForm(), "Choose a different name so your original isn't replaced.", "Thumbnail Helper"); return; }
                try { long size = Save(v.Image, d.FileName); status.Text = "Saved " + Path.GetFileName(d.FileName) + " (" + ImageUtil.FormatBytes(size) + ")."; }
                catch (Exception ex) { MessageBox.Show(FindForm(), "Couldn't save: " + BatchImagePanel.FriendlyError(ex), "Thumbnail Helper", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        /// <summary>Saves at 1280×720: JPEG starts at quality 92 and steps down until it's under YouTube's 2 MB limit.</summary>
        public static long Save(Bitmap img, string path)
        {
            if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) { img.Save(path, ImageFormat.Png); return new FileInfo(path).Length; }
            byte[] data = null;
            for (int q = 92; q >= 50; q -= 6)
            {
                data = Conversion.ImageConv.JpegBytes(img, q);
                if (data.Length <= 2 * 1024 * 1024) break;
            }
            File.WriteAllBytes(path, data);
            return data.Length;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Interlocked.Increment(ref job);
                if (report != null) report.Dispose();
                foreach (var v in variants) v.Dispose();
                if (original.Image != null) original.Image.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
