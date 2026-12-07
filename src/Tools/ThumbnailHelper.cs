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
        public string Description { get { return "Endless thumbnail ideas: your picture redone in the looks of other genres or of thumbnails you like, with text hooks from your title, previewed the way YouTube shows them."; } }
        public Control CreateView() { return new ThumbnailHelperView(); }
    }

    /// <summary>What a mock video card shows under the thumbnail.</summary>
    public class CardInfo
    {
        public string Title, Channel, Meta, Length;
        public Bitmap Avatar;
        public Color AvatarColour;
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
        private readonly TextBox titleBox, channelBox;
        private readonly ComboBox feedPick;
        private readonly Label feedLabel;
        private readonly Button shuffleBtn;
        private ComboBox feedSource;
        private Label sourceLabel;
        private Button addLinksBtn, addImagesBtn, clearPicksBtn;
        private Control[] feedControls = new Control[0];
        private List<ThumbSample> picks;
        private Button exportFeedBtn, iconBtn;
        private string pastedDir;
        private Bitmap avatar;
        private List<ThumbSample> samples;
        private int feedSeed = Environment.TickCount, lastFeedWidth;
        private ThumbReport report;
        private List<ThumbVariant> variants = new List<ThumbVariant>();
        private int job;
        private ComboBox looks;
        private Button refLinksBtn, refImagesBtn;
        private Label refLabel;
        private readonly Dictionary<string, ThumbStyle> refStyles = new Dictionary<string, ThumbStyle>(); // read once per reference
        private int batches;
        const int BatchSize = 8, MoreLikeCount = 4;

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

            var textCard = new Card { Title = "IDEAS", Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 8) };
            var textBody = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            textBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            textBody.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            textBox = new TextBox { Dock = DockStyle.Fill, MaxLength = 60, Margin = new Padding(0, 5, 6, 0) };
            makeBtn = Theme.PrimaryButton("New ideas");
            var lookRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 4, 0, 0) };
            looks = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
            looks.Items.Add("Mix of genres");
            foreach (var n in StyleLibrary.Names) looks.Items.Add(n);
            looks.Items.Add("Like my examples");
            looks.SelectedIndex = 0;
            lookRow.Controls.AddRange(new Control[] { Ui.L("Looks:"), looks });
            var refRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 2, 0, 0) };
            refLabel = Theme.MutedLabel("Examples:"); refLabel.UseMnemonic = false; refLabel.Margin = new Padding(0, 8, 4, 0);
            refLinksBtn = Theme.SecondaryButton("Add links…"); refImagesBtn = Theme.SecondaryButton("Add images…");
            refRow.Controls.AddRange(new Control[] { refLabel, refLinksBtn, refImagesBtn });
            var textHint = Theme.MutedLabel("Each click makes " + BatchSize + " new ideas, with text from your video title or your own. Kept ones stay. For a look you like, add examples and pick \"Like my examples\".");
            textHint.MaximumSize = new Size(380, 0); textHint.UseMnemonic = false;
            textBody.Controls.Add(Ui.Frame(textBox), 0, 0); textBody.Controls.Add(makeBtn, 1, 0);
            textBody.Controls.Add(lookRow, 0, 1); textBody.SetColumnSpan(lookRow, 2);
            textBody.Controls.Add(refRow, 0, 2); textBody.SetColumnSpan(refRow, 2);
            textBody.Controls.Add(textHint, 0, 3); textBody.SetColumnSpan(textHint, 2);
            textCard.Controls.Add(textBody);
            left.Controls.Add(textCard, 0, 1);

            var scoreCard = new Card { Title = "READABILITY CHECK", Dock = DockStyle.Fill, Margin = Padding.Empty };
            // The score sits on the card's heading line, right-aligned, so the list of checks gets the whole body.
            scoreLabel = new Label { AutoSize = true, Font = new Font(Theme.Body.FontFamily, 13f, FontStyle.Bold), Text = "", Anchor = AnchorStyles.Top | AnchorStyles.Right };
            Action placeScore = () => scoreLabel.Location = new Point(scoreCard.ClientSize.Width - scoreCard.Padding.Right - scoreLabel.Width, Math.Max(4, (scoreCard.Padding.Top - scoreLabel.Height) / 2 + 1));
            scoreCard.Resize += delegate { placeScore(); };
            scoreLabel.SizeChanged += delegate { placeScore(); };
            checks = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
            checks.ClientSizeChanged += delegate { FitChecks(); };
            scoreCard.Controls.Add(checks); scoreCard.Controls.Add(scoreLabel);
            left.Controls.Add(scoreCard, 0, 2);

            // ---- right: versions previewed as YouTube cards ----
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(6, 0, 0, 0) };
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.Controls.Add(right, 1, 0);
            var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6), WrapContents = true };
            viewMode = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
            viewMode.Items.AddRange(new object[] { "Home feed (360×202)", "Up next sidebar (168×94)", "Big (640×360)", "In a feed with other videos" });
            viewMode.SelectedIndex = 0;
            darkMode = new CheckBox { Text = "Dark mode", Checked = true, AutoSize = true, Margin = new Padding(12, 7, 0, 0) };
            status = Theme.MutedLabel(""); status.Margin = new Padding(12, 7, 0, 0); status.UseMnemonic = false;
            feedLabel = Ui.L("In the feed:"); feedLabel.Margin = new Padding(0, 7, 4, 0);
            feedPick = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
            shuffleBtn = Theme.SecondaryButton("Shuffle");
            
            bar.Controls.AddRange(new Control[] { Ui.L("Preview as:"), viewMode, darkMode, status });
            right.Controls.Add(bar, 0, 0);
            var bar2 = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6), WrapContents = true };
            titleBox = new TextBox { Width = 250, MaxLength = 100, Margin = new Padding(3, 4, 10, 0) };
            channelBox = new TextBox { Width = 120, MaxLength = 40, Margin = new Padding(3, 4, 10, 0) };
            iconBtn = Theme.SecondaryButton("Icon…");
            feedSource = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 175 };
            feedSource.Items.AddRange(new object[] { "Made-up videos", "My picks", "My picks + made-up" });
            feedSource.SelectedIndex = 0;
            sourceLabel = Ui.L("Others:"); sourceLabel.Margin = new Padding(8, 7, 4, 0);
            addLinksBtn = Theme.SecondaryButton("Add links…"); addImagesBtn = Theme.SecondaryButton("Add images…"); clearPicksBtn = Theme.SecondaryButton("Clear picks");
            exportFeedBtn = Theme.PrimaryButton("Export this one…");
            bar2.Controls.AddRange(new Control[] { Ui.L("Video title:"), Ui.Frame(titleBox), Ui.L("Channel:"), Ui.Frame(channelBox), iconBtn, feedLabel, feedPick, sourceLabel, feedSource, shuffleBtn, exportFeedBtn, addLinksBtn, addImagesBtn, clearPicksBtn });
            feedControls = new Control[] { feedLabel, feedPick, sourceLabel, feedSource, shuffleBtn, exportFeedBtn, addLinksBtn, addImagesBtn, clearPicksBtn };
            bar2.SetFlowBreak(shuffleBtn, true);
            exportFeedBtn.Click += delegate
            {
                var shown = Shown(); int i = feedPick.SelectedIndex;
                if (i >= 0 && i < shown.Count && variants.Contains(shown[i])) Export(shown[i]);
            };
            foreach (var c in feedControls) c.Visible = false;
            feedSource.SelectedIndexChanged += delegate { if (viewMode.SelectedIndex == 3) ShowTiles(); };
            addLinksBtn.Click += delegate { AddLinks(); };
            addImagesBtn.Click += delegate { AddImages(); };
            clearPicksBtn.Click += delegate { ClearPicks(); };
            bar2.SetFlowBreak(iconBtn, true);
            right.Controls.Add(bar2, 0, 1);
            tiles = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true };
            right.Controls.Add(tiles, 0, 2);
            iconBtn.Click += delegate { PickIcon(); };
            shuffleBtn.Click += delegate { Shuffle(); };
            feedPick.SelectedIndexChanged += delegate { if (viewMode.SelectedIndex == 3) ShowTiles(); };
            var typing = new System.Windows.Forms.Timer { Interval = 250 };
            typing.Tick += delegate { typing.Stop(); RefreshCards(); SaveChannel(); };
            EventHandler retype = delegate { typing.Stop(); typing.Start(); };
            titleBox.TextChanged += retype; channelBox.TextChanged += retype;
            Disposed += delegate { typing.Dispose(); };
            tiles.SizeChanged += delegate { if (viewMode.SelectedIndex == 3 && Math.Abs(tiles.ClientSize.Width - lastFeedWidth) > 40) ShowTiles(); };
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
            darkMode.CheckedChanged += delegate { RefreshCards(); };
            Ui.Cue(textBox, "Your own text (optional)");
            refLinksBtn.Click += delegate { AddLinks(); };
            refImagesBtn.Click += delegate { AddImages(); };
            looks.SelectedIndexChanged += delegate { if (report != null) MakeVersions(); };
            Ui.Cue(titleBox, "Your video title");
            Ui.Cue(channelBox, "Your channel");
            LoadChannel();
            LoadPicks();
            typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(tiles, true, null);
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                AllowDrop = true;
                DragEnter += (s, e) => { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
                DragDrop += (s, e) => { var f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f != null) AddFiles(f); };
            }
            Theme.Apply(this);
            rowOrders.Add(viewMode.Parent.Controls.Cast<Control>().ToArray());
            rowOrders.Add(titleBox.Parent.Parent.Controls.Cast<Control>().ToArray());
            rowOrders.Add(looks.Parent.Controls.Cast<Control>().ToArray());
            inlineButtons = new Button[] { makeBtn, iconBtn, shuffleBtn, exportFeedBtn, addLinksBtn, addImagesBtn, clearPicksBtn };
            inputs = new Control[] { textBox, titleBox, channelBox, feedPick, feedSource }; // not viewMode: it keeps its natural height
            FitHeights();
            HandleCreated += delegate { FitHeights(); BeginInvoke((Action)FitHeights); }; // again once the drop-downs have their final height
            foreach (var cb in new[] { viewMode, feedPick, feedSource, looks }) cb.SizeChanged += delegate { RelayoutBars(); };
            ShowEmpty();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.O)) { OpenDialog(); return true; }
            if (keyData == (Keys.Control | Keys.V) && !(ActiveControlDeep() is TextBox) && Clipboard.ContainsImage()) { PasteImage(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private Control ActiveControlDeep()
        {
            var form = FindForm(); Control c = form != null ? form.ActiveControl : null;
            while (c is ContainerControl && ((ContainerControl)c).ActiveControl != null) c = ((ContainerControl)c).ActiveControl;
            return c;
        }

        // A pasted screenshot is saved as a PNG in a temp folder (deleted when the page closes) so it can be analysed like a file.
        private void PasteImage()
        {
            try
            {
                using (var img = Clipboard.GetImage())
                {
                    if (img == null) return;
                    if (pastedDir == null) { pastedDir = Path.Combine(Path.GetTempPath(), "konbini-pasted-" + Guid.NewGuid().ToString("N").Substring(0, 8)); Directory.CreateDirectory(pastedDir); }
                    string path = Path.Combine(pastedDir, "pasted thumbnail " + DateTime.Now.ToString("HHmmss") + ".png");
                    img.Save(path, ImageFormat.Png);
                    Open(path);
                }
            }
            catch (Exception ex) { MessageBox.Show(FindForm(), "Couldn't paste the image: " + BatchImagePanel.FriendlyError(ex), "Thumbnail Helper", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private bool IsPasted { get { return report != null && pastedDir != null && report.Path.StartsWith(pastedDir, StringComparison.OrdinalIgnoreCase); } }

        // The channel name and icon are remembered between sessions (next to the feed picks).
        private void LoadChannel()
        {
            try
            {
                string name = Path.Combine(ThumbPicks.Dir, "channel.txt"), icon = Path.Combine(ThumbPicks.Dir, "channel-icon.png");
                if (File.Exists(name)) channelBox.Text = File.ReadAllText(name, System.Text.Encoding.UTF8).Trim();
                if (File.Exists(icon)) using (var ms = new MemoryStream(File.ReadAllBytes(icon))) using (var b = new Bitmap(ms)) avatar = new Bitmap(b);
            }
            catch (Exception) { }
        }

        private void SaveChannel()
        {
            try
            {
                string name = Path.Combine(ThumbPicks.Dir, "channel.txt"), text = channelBox.Text.Trim();
                if (text.Length == 0 && !File.Exists(name)) return;
                Directory.CreateDirectory(ThumbPicks.Dir);
                File.WriteAllText(name, text, new System.Text.UTF8Encoding(true));
            }
            catch (Exception) { }
        }

        /// <summary>Redraws the cards after a title, channel or theme change without rebuilding the page, so it doesn't
        /// flicker or lose its scroll position.</summary>
        private void RefreshCards()
        {
            var scroll = tiles.AutoScrollPosition;
            if (viewMode.SelectedIndex == 3) { ShowTiles(); tiles.AutoScrollPosition = new Point(-scroll.X, -scroll.Y); return; }
            var shown = Shown();
            var tileList = tiles.Controls.OfType<TableLayoutPanel>().ToList();
            if (tileList.Count != shown.Count) { ShowTiles(); return; }
            int mode = Math.Max(0, viewMode.SelectedIndex), tw = mode == 1 ? 168 : mode == 2 ? 640 : 360;
            var info = MyCard();
            for (int i = 0; i < shown.Count; i++)
            {
                var pb = tileList[i].Controls.OfType<PictureBox>().FirstOrDefault();
                if (pb == null) continue;
                var old = pb.Image;
                pb.Image = Card(shown[i].Image, tw, mode == 1, darkMode.Checked, info);
                if (old != null) old.Dispose();
            }
        }

        private Button[] inlineButtons = new Button[0];
        private Control[] inputs = new Control[0];
        private List<Control[]> rowOrders = new List<Control[]>();

        /// <summary>Buttons that sit on a row with text boxes and drop-downs get the same height and top edge, so each row
        /// lines up. Measured, not hard-coded, so it holds at every DPI scale.</summary>
        private void FitHeights()
        {
            // One line of text plus room above and below, so descenders (g, y, p) are never clipped.
            int line = TextRenderer.MeasureText("Ag", Theme.Body).Height;
            int h = line + Math.Max(10, line * 2 / 3);
            foreach (var c in inputs)
            {
                var ctl = c is TextBox && c.Parent is FramedInput ? c.Parent : c;
                ctl.Margin = new Padding(ctl.Margin.Left, 3, ctl.Margin.Right, 3);
                if (ctl is FramedInput) ctl.Height = h;
                var cb = c as ComboBox;
                // A drop-down's height is its item height plus its frame, and only an owner-drawn one lets us set that.
                if (cb != null)
                {
                    cb.ItemHeight = Math.Max(1, h - 6);
                }
            }
            foreach (var b in inlineButtons)
            {
                b.Padding = new Padding(b.Padding.Left, 0, b.Padding.Right, 0);
                b.MinimumSize = new Size(0, h); b.MaximumSize = new Size(0, h);
                b.Margin = new Padding(b.Margin.Left, 3, b.Margin.Right, 3);
            }
            textBox.Parent.Margin = new Padding(0, 3, 6, 3);
            // Labels beside them: vertically centred on the row.
            foreach (Control c in titleBox.Parent.Parent.Controls)
                if (c is Label || c is CheckBox) c.Margin = new Padding(c.Margin.Left, 3 + (h - c.PreferredSize.Height) / 2, c.Margin.Right, 0);
            viewMode.Margin = new Padding(viewMode.Margin.Left, 3, viewMode.Margin.Right, 3);
            foreach (var single in new[] { viewMode, looks })
            {
                // A drop-down alone on its row keeps its natural height; its label is centred on it.
                single.Margin = new Padding(single.Margin.Left, 3, single.Margin.Right, 3);
                foreach (Control c in single.Parent.Controls)
                    if (c is Label || c is CheckBox) c.Margin = new Padding(c.Margin.Left, 3 + Math.Max(0, single.Height - c.PreferredSize.Height) / 2, c.Margin.Right, 0);
            }
            FixOrder();
            RelayoutBars();
        }

        // The toolbars size to their contents, but a drop-down's new height arrives after they've measured, which
        // clipped the bottom of "Preview as". Re-measure them whenever a control in them changes size.
        private void RelayoutBars()
        {
            foreach (var bar in new[] { viewMode.Parent, titleBox.Parent == null ? null : titleBox.Parent.Parent, looks.Parent })
            {
                if (bar == null) continue;
                // Never shorter than the tallest visible control plus its margins, so nothing in the row is cut off.
                int need = 0;
                foreach (Control c in bar.Controls) if (c.Visible) need = Math.Max(need, c.Height + c.Margin.Vertical);
                bar.MinimumSize = new Size(0, need);
                bar.PerformLayout();
                if (bar.Parent != null) bar.Parent.PerformLayout();
            }
        }

        // An owner-drawn drop-down's window is created (or recreated) out of order, which moves it within its
        // FlowLayoutPanel: put each row back in the order it was built.
        private void FixOrder()
        {
            foreach (var row in rowOrders)
                for (int i = 0; i < row.Length; i++)
                    if (row[i].Parent != null && row[i].Parent.Controls.GetChildIndex(row[i]) != i) row[i].Parent.Controls.SetChildIndex(row[i], i);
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
            var plan = Plan();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                ThumbReport r = null; List<ThumbVariant> v = null; string error = null;
                Func<bool> stale = () => id != job;
                try
                {
                    r = ThumbAnalyzer.Analyse(path, stale);
                    v = plan(r, stale);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { error = ex is OutOfMemoryException || ex is ArgumentException ? "That file isn't a readable image." : BatchImagePanel.FriendlyError(ex); }
                Deliver(id, r, v, error, null);
            });
        }

        /// <summary>A new batch of ideas. Kept ideas stay; the rest are replaced.</summary>
        private void MakeVersions()
        {
            int id = Interlocked.Increment(ref job);
            var r = report; var plan = Plan();
            SetBusy(looks.SelectedIndex == looks.Items.Count - 1 ? "Reading your examples' looks…" : "Thinking up ideas…");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<ThumbVariant> v = null; string error = null;
                try { v = plan(r, () => id != job); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { error = BatchImagePanel.FriendlyError(ex); }
                Deliver(id, null, v, error, null);
            });
        }

        /// <summary>Variations on one idea, placed right after it.</summary>
        private void MoreLike(ThumbIdea idea)
        {
            int id = Interlocked.Increment(ref job);
            var r = report; var hooks = Hooks.From(titleBox.Text, textBox.Text); string text = textBox.Text; int seed = NextSeed();
            SetBusy("Trying variations…");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<ThumbVariant> v = null; string error = null;
                try { v = IdeaEngine.MoreLike(r, idea, hooks, text, MoreLikeCount, seed, () => id != job).Cast<ThumbVariant>().ToList(); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { error = BatchImagePanel.FriendlyError(ex); }
                Deliver(id, null, v, error, idea);
            });
        }

        private int NextSeed() { return Environment.TickCount ^ (++batches * 7919); }

        // Captures the UI's choices (looks, hooks, examples) on the UI thread; the returned work runs on a worker.
        private Func<ThumbReport, Func<bool>, List<ThumbVariant>> Plan()
        {
            int look = looks.SelectedIndex, seed = NextSeed();
            bool fromExamples = look == looks.Items.Count - 1;
            var hooks = Hooks.From(titleBox.Text, textBox.Text); string text = textBox.Text;
            var keys = fromExamples ? ThumbPicks.Saved() : new List<string>();
            return (r, stale) =>
            {
                var rnd = new Random(seed);
                var pool = new List<ThumbStyle>();
                if (fromExamples)
                {
                    foreach (var key in keys)
                    {
                        if (stale()) throw new OperationCanceledException();
                        ThumbStyle st;
                        lock (refStyles) refStyles.TryGetValue(key, out st);
                        if (st == null)
                        {
                            try
                            {
                                using (var smp = ThumbPicks.Load(key, false))
                                    if (smp != null) st = StyleReader.Read(smp.Image, smp.Title, stale);
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception) { }
                            if (st != null) lock (refStyles) refStyles[key] = st;
                        }
                        if (st != null) pool.Add(st);
                    }
                    if (pool.Count == 0) throw new InvalidOperationException("Add some example thumbnails first (Add links… or Add images…), then pick \"Like my examples\".");
                }
                else if (look >= 1)
                {
                    var genre = StyleLibrary.Genres[look - 1];
                    for (int i = 0; i < BatchSize; i++) pool.Add(StyleLibrary.Make(genre, new Random(rnd.Next())));
                }
                else foreach (var genre in StyleLibrary.Genres) pool.Add(StyleLibrary.Make(genre, new Random(rnd.Next())));
                return IdeaEngine.Batch(r, pool, hooks, text, BatchSize, rnd.Next(), stale).Cast<ThumbVariant>().ToList();
            };
        }

        private void Deliver(int id, ThumbReport r, List<ThumbVariant> v, string error, ThumbIdea after)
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
                    if (r != null)
                    {
                        // A new picture: the old ideas were made from the old one.
                        if (report != null) report.Dispose(); report = r; ShowReport();
                        foreach (var x in variants) x.Dispose(); variants = new List<ThumbVariant>();
                    }
                    if (v != null)
                    {
                        int at = after != null ? variants.IndexOf(after) : -1;
                        if (at >= 0) variants.InsertRange(at + 1, v);
                        else
                        {
                            // Kept ideas stay at the front; the rest make way for the new batch.
                            foreach (var x in variants.Where(x => !IsKept(x)).ToList()) { x.Dispose(); variants.Remove(x); }
                            variants.AddRange(v);
                        }
                        RefreshPick(); ShowTiles();
                    }
                    int kept = variants.Count(IsKept);
                    status.Text = variants.Count + " ideas" + (kept > 0 ? ", " + kept + " kept" : "") + ". New ideas makes " + BatchSize + " more" + (kept > 0 ? "; kept ones stay." : ". Keep the ones worth trying.");
                });
            }
            catch (InvalidOperationException) { drop(); }
        }

        private static bool IsKept(ThumbVariant v) { var i = v as ThumbIdea; return i != null && i.Kept; }

        private void SetBusy(string text)
        {
            status.Text = text;
            makeBtn.Enabled = openBtn.Enabled = false;
        }

        private void ShowEmpty()
        {
            scoreLabel.Text = "";
            checks.Controls.Clear();
            checks.Controls.Add(Theme.MutedLabel("Open a thumbnail to see what's working and what to fix."));
            ClearTiles();
            AddHint();
        }

        private void AddHint()
        {
            var hint = new Label { AutoSize = true, Font = new Font(Theme.Body.FontFamily, 12f), UseMnemonic = false, Margin = new Padding(4, 20, 0, 0), MaximumSize = new Size(520, 0),
                Text = "Open your thumbnail or a frame from the video, drop it anywhere on this page, or paste a screenshot with Ctrl+V.\n\nYou'll get a batch of ideas: your picture in different genres' looks with different text. Keep the promising ones, ask for more like them, or make a whole new batch, as often as you like. Each is previewed the way YouTube shows it, next to other videos." };
            hint.Tag = "muted";
            tiles.Controls.Add(hint);
            Theme.Apply(tiles);
        }

        private void ShowReport()
        {
            var old = original.Image; original.Image = ImageUtil.Shrunk(report.Canvas, 640); if (old != null) old.Dispose();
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
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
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
            // Width left once a vertical scrollbar may appear; every row and label is held to it so text wraps
            // instead of scrolling sideways.
            int avail = Math.Max(140, checks.ClientSize.Width - (checks.VerticalScroll.Visible ? 0 : SystemInformation.VerticalScrollBarWidth) - 6);
            foreach (Control row in checks.Controls)
            {
                if (row is Label) { row.MaximumSize = new Size(avail, 0); continue; }
                row.MinimumSize = new Size(avail, 0); row.MaximumSize = new Size(avail, 0);
                int textW = avail - 22 - row.Margin.Horizontal - 4;
                foreach (Control l in row.Controls) if (l is Label && ((Label)l).Text.Length > 2) { l.MaximumSize = new Size(textW, 0); l.MinimumSize = new Size(textW, 0); }
            }
        }

        // The original comes first so the versions can be compared with it. It's shown, not owned: never disposed here.
        private List<ThumbVariant> Shown()
        {
            var shown = new List<ThumbVariant>();
            if (report != null && variants.Count > 0)
                shown.Add(new ThumbVariant { Name = "Your original", Why = "What you have now. Compare the ideas with it.", Image = report.Canvas });
            shown.AddRange(variants);
            return shown;
        }

        private CardInfo MyCard()
        {
            string t = titleBox.Text.Trim(), c = channelBox.Text.Trim();
            return new CardInfo { Title = t.Length > 0 ? t : "Your video title", Channel = c.Length > 0 ? c : "Your channel", Meta = "1.2K views · 1 day ago", Length = "12:34", Avatar = avatar, AvatarColour = Color.FromArgb(58, 134, 255) };
        }

        private void ClearTiles()
        {
            foreach (Control c in tiles.Controls.Cast<Control>().ToList())
            {
                foreach (var pb in c.Controls.OfType<PictureBox>()) if (pb.Image != null) pb.Image.Dispose();
                var own = c as PictureBox; if (own != null && own.Image != null) own.Image.Dispose();
                c.Dispose();
            }
            tiles.Controls.Clear();
        }

        // Keeps the "Show:" list in step with the original and the versions, keeping the choice where possible.
        private void RefreshPick()
        {
            string was = feedPick.SelectedItem as string;
            feedPick.Items.Clear();
            foreach (var v in Shown()) feedPick.Items.Add(v.Name);
            int i = was != null ? feedPick.Items.IndexOf(was) : -1;
            if (feedPick.Items.Count > 0) feedPick.SelectedIndex = i >= 0 ? i : 0;
        }

        private void ShowTiles()
        {
            bool feed = viewMode.SelectedIndex == 3;
            foreach (var c in feedControls) c.Visible = feed;
            FixOrder();
            if (feedSource != null && feedSource.Parent != null) { feedSource.Parent.PerformLayout(); if (feedSource.Parent.Parent != null) feedSource.Parent.Parent.PerformLayout(); }
            tiles.SuspendLayout();
            ClearTiles();
            if (feed) ShowFeed();
            else
            {
                int mode = Math.Max(0, viewMode.SelectedIndex);
                var shown = Shown();
                if (shown.Count == 0 && report == null) AddHint();
                for (int i = 0; i < shown.Count; i++)
                {
                    var v = shown[i];
                    bool isOriginal = !variants.Contains(v);
                    int tw = mode == 1 ? 168 : mode == 2 ? 640 : 360;
                    var mock = Card(v.Image, tw, mode == 1, darkMode.Checked, MyCard());
                    var tile = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Margin = new Padding(0, 0, 14, 14) };
                    var pb = new PictureBox { Image = mock, SizeMode = PictureBoxSizeMode.AutoSize, Margin = Padding.Empty, Cursor = Cursors.Hand };
                    int index = i;
                    pb.Click += delegate { feedPick.SelectedIndex = index; viewMode.SelectedIndex = 3; };
                    var name = new Label { AutoSize = true, Font = Theme.Bold, Text = v.Name, UseMnemonic = false, Margin = new Padding(0, 6, 0, 0) };
                    var why = Theme.MutedLabel(v.Why + " Click the picture to see it in a feed."); why.MaximumSize = new Size(Math.Max(220, Math.Min(mock.Width, 400)), 0); why.UseMnemonic = false; why.Margin = Padding.Empty;
                    name.MaximumSize = why.MaximumSize;
                    tile.Controls.Add(pb); tile.Controls.Add(name); tile.Controls.Add(why);
                    if (!isOriginal)
                    {
                        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 4, 0, 0), MaximumSize = new Size(Math.Max(220, mock.Width), 0) };
                        var variant = v; var idea = v as ThumbIdea;
                        if (idea != null)
                        {
                            var keep = idea.Kept ? Theme.PrimaryButton("Kept ✓") : Theme.SecondaryButton("Keep");
                            keep.Click += delegate { idea.Kept = !idea.Kept; ShowTilesKeepScroll(); };
                            var more = Theme.SecondaryButton("More like this");
                            more.Click += delegate { MoreLike(idea); };
                            actions.Controls.Add(keep); actions.Controls.Add(more);
                        }
                        var export = Theme.SecondaryButton("Export…");
                        export.Click += delegate { Export(variant); };
                        actions.Controls.Add(export);
                        tile.Controls.Add(actions);
                    }
                    tiles.Controls.Add(tile);
                }
            }
            Theme.Apply(tiles);
            if (tiles.IsHandleCreated) Theme.NativeTheme(tiles, Theme.IsDark ? "DarkMode_Explorer" : null);
            tiles.ResumeLayout();
        }

        private void ShowTilesKeepScroll()
        {
            var scroll = tiles.AutoScrollPosition;
            ShowTiles();
            tiles.AutoScrollPosition = new Point(-scroll.X, -scroll.Y);
            int kept = variants.Count(IsKept);
            status.Text = variants.Count + " ideas, " + kept + " kept. New ideas replaces the others.";
        }

        /// <summary>The chosen thumbnail in a 3-column home feed among other videos (made up, the user's picks, or both), at a random spot.</summary>
        private void ShowFeed()
        {
            var shown = Shown();
            if (shown.Count == 0)
            {
                tiles.Controls.Add(Theme.MutedLabel("Open a thumbnail first, then see how it stands out among other videos."));
                return;
            }
            int source = Math.Max(0, feedSource.SelectedIndex); // 0 made up, 1 my picks, 2 both
            if (picks == null) LoadPicks();
            var rnd = new Random(feedSeed);
            var others = new List<ThumbSample>();
            if (source != 0) others.AddRange(picks.OrderBy(x => rnd.Next()).Take(8));
            if (source == 0 || (source == 2 && others.Count < 8))
            {
                if (samples == null) samples = ThumbSamples.Make(feedSeed, 8);
                others.AddRange(samples.Take(8 - others.Count));
            }
            others = others.OrderBy(x => rnd.Next()).ToList();
            var mine = shown[Math.Max(0, Math.Min(shown.Count - 1, feedPick.SelectedIndex))];
            exportFeedBtn.Enabled = variants.Contains(mine);
            int avail = Math.Max(480, tiles.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 8);
            lastFeedWidth = tiles.ClientSize.Width;
            int cols = 3, gap = 14, total = others.Count + 1, rows = (total + cols - 1) / cols;
            int cw = Math.Max(150, Math.Min(360, (avail - gap * (cols - 1)) / cols));
            int slot = rnd.Next(total);
            bool dark = darkMode.Checked;
            var cards = new List<Bitmap>();
            try
            {
                for (int i = 0, s = 0; i < total; i++)
                {
                    if (i == slot) cards.Add(Card(mine.Image, cw, false, dark, MyCard()));
                    else
                    {
                        var smp = others[s++];
                        cards.Add(Card(smp.Image, cw, false, dark, new CardInfo { Title = smp.Title, Channel = smp.Channel, Meta = smp.Meta, Length = smp.Length, AvatarColour = smp.AvatarColour }));
                    }
                }
                int ch = cards.Max(c => c.Height);
                var grid = new Bitmap(cols * cw + gap * (cols - 1) + 2 * gap, rows * ch + (rows - 1) * gap + 2 * gap, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(grid))
                {
                    g.Clear(dark ? Color.FromArgb(15, 15, 15) : Color.White);
                    for (int i = 0; i < cards.Count; i++) g.DrawImage(cards[i], gap + (i % cols) * (cw + gap), gap + (i / cols) * (ch + gap));
                }
                tiles.Controls.Add(new PictureBox { Image = grid, SizeMode = PictureBoxSizeMode.AutoSize, Margin = Padding.Empty });
                string about = source == 0 ? "The other videos are made up, drawn in different styles."
                    : picks.Count == 0 ? "You haven't added any videos yet: use Add links… or Add images…" + (source == 2 ? " Made-up ones fill the gaps." : "")
                    : "The others are your " + picks.Count + " pick" + (picks.Count == 1 ? "" : "s") + (source == 2 && others.Any(o => samples != null && samples.Contains(o)) ? ", with made-up ones filling the gaps." : ".");
                var where = Theme.MutedLabel("Does yours catch your eye first? It's in row " + (slot / cols + 1) + ", column " + (slot % cols + 1) + ". " + about + " Shuffle to move it.");
                where.MaximumSize = new Size(grid.Width, 0); where.UseMnemonic = false; where.Margin = new Padding(0, 8, 0, 0);
                tiles.SetFlowBreak(tiles.Controls[0], true);
                tiles.Controls.Add(where);
            }
            finally { foreach (var c in cards) c.Dispose(); }
        }

        // Cached picks only: nothing is downloaded here.
        private void LoadPicks()
        {
            if (picks != null) foreach (var p in picks) p.Dispose();
            picks = new List<ThumbSample>();
            foreach (var key in ThumbPicks.Saved())
            {
                try { var s = ThumbPicks.Load(key, false); if (s != null) picks.Add(s); }
                catch (Exception) { }
            }
            clearPicksBtn.Text = picks.Count > 0 ? "Clear picks (" + picks.Count + ")" : "Clear picks";
            if (refLabel != null) refLabel.Text = "Examples: " + picks.Count;
        }

        private void AddLinks()
        {
            string text = null;
            using (var f = new Form { Text = "Add YouTube videos", FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent, AutoScaleMode = AutoScaleMode.Dpi, Font = Theme.Body, ClientSize = new Size(520, 300) })
            {
                var lay = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
                lay.RowStyles.Add(new RowStyle(SizeType.AutoSize)); lay.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); lay.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var hint = new Label { AutoSize = true, MaximumSize = new Size(490, 0), UseMnemonic = false, Margin = new Padding(0, 0, 0, 6),
                    Text = "Paste links to videos you compete with, one per line (youtube.com/watch?v=…, youtu.be/…, or Shorts). Only each video's thumbnail, title and channel name are downloaded from YouTube, and they're kept on this PC." };
                var box = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, AcceptsReturn = true };
                var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0) };
                var ok = Theme.PrimaryButton("Add"); ok.DialogResult = DialogResult.OK;
                var cancel = Theme.SecondaryButton("Cancel"); cancel.DialogResult = DialogResult.Cancel;
                buttons.Controls.Add(ok); buttons.Controls.Add(cancel);
                lay.Controls.Add(hint, 0, 0); lay.Controls.Add(box, 0, 1); lay.Controls.Add(buttons, 0, 2);
                f.Controls.Add(lay); f.AcceptButton = null; f.CancelButton = cancel;
                Theme.Apply(f);
                if (f.ShowDialog(FindForm()) != DialogResult.OK) return;
                text = box.Text;
            }
            var ids = ThumbPicks.ParseIds(text);
            if (ids.Count == 0) { MessageBox.Show(FindForm(), "No YouTube video links were found in that text.", "Thumbnail Helper"); return; }
            status.Text = "Downloading " + ids.Count + " thumbnail" + (ids.Count == 1 ? "" : "s") + "…";
            addLinksBtn.Enabled = false;
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                var added = new List<string>(); var errors = new List<string>();
                foreach (var id in ids)
                {
                    try { using (ThumbPicks.Load("yt:" + id, true)) { } added.Add("yt:" + id); }
                    catch (Exception ex) { errors.Add(id + ": " + ex.Message); }
                }
                if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)delegate { addLinksBtn.Enabled = true; PicksAdded(added, errors); });
            });
        }

        private void AddImages()
        {
            using (var d = new OpenFileDialog { Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp", Multiselect = true, Title = "Choose thumbnails to compare with" })
            {
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                var added = new List<string>(); var errors = new List<string>();
                foreach (var f in d.FileNames)
                {
                    try { using (ThumbPicks.Load("file:" + f, false)) { } added.Add("file:" + f); }
                    catch (Exception ex) { errors.Add(Path.GetFileName(f) + ": " + ex.Message); }
                }
                PicksAdded(added, errors);
            }
        }

        private void PicksAdded(List<string> added, List<string> errors)
        {
            try { ThumbPicks.Save(ThumbPicks.Saved().Concat(added)); }
            catch (Exception ex) { errors.Add("Couldn't save the list: " + BatchImagePanel.FriendlyError(ex)); }
            LoadPicks();
            status.Text = "Added " + added.Count + ". " + picks.Count + " pick" + (picks.Count == 1 ? "" : "s") + " in all.";
            refLabel.Text = "Examples: " + picks.Count;
            if (added.Count > 0 && looks.SelectedIndex != looks.Items.Count - 1 && report != null)
                status.Text += " Pick \"Like my examples\" in Looks to make ideas in their style.";
            if (viewMode.SelectedIndex == 3) ShowTiles();
            if (errors.Count > 0) MessageBox.Show(FindForm(), "Some couldn't be added:\n\n" + string.Join("\n", errors.Take(10).ToArray()), "Thumbnail Helper", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void ClearPicks()
        {
            if (picks == null) LoadPicks();
            if (picks.Count == 0) return;
            if (MessageBox.Show(FindForm(), "Remove all " + picks.Count + " picks from the feed? Downloaded YouTube thumbnails are deleted from the cache; your own image files aren't touched.", "Thumbnail Helper", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            lock (refStyles) refStyles.Clear();
            try { ThumbPicks.Clear(); } catch (Exception ex) { MessageBox.Show(FindForm(), "Couldn't clear: " + BatchImagePanel.FriendlyError(ex), "Thumbnail Helper"); }
            LoadPicks();
            ShowTiles();
        }

        private void Shuffle()
        {
            feedSeed = Environment.TickCount ^ new Random().Next();
            if (samples != null) { foreach (var s in samples) s.Dispose(); samples = null; }
            ShowTiles();
        }

        private void PickIcon()
        {
            using (var d = new OpenFileDialog { Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif", Title = "Choose your channel icon" })
            {
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                try
                {
                    Bitmap sq;
                    using (var src = new Bitmap(d.FileName))
                    {
                        int s = Math.Min(src.Width, src.Height);
                        sq = new Bitmap(96, 96, PixelFormat.Format32bppArgb);
                        using (var g = Graphics.FromImage(sq))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(src, new Rectangle(0, 0, 96, 96), new Rectangle((src.Width - s) / 2, (src.Height - s) / 2, s, s), GraphicsUnit.Pixel);
                        }
                    }
                    if (avatar != null) avatar.Dispose();
                    avatar = sq;
                    try { Directory.CreateDirectory(ThumbPicks.Dir); sq.Save(Path.Combine(ThumbPicks.Dir, "channel-icon.png"), ImageFormat.Png); } catch (Exception) { }
                    ShowTiles();
                }
                catch (Exception) { MessageBox.Show(FindForm(), "That file isn't a readable image.", "Thumbnail Helper", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        /// <summary>The thumbnail as YouTube shows it on a 360-wide Home card, the 168-wide Up next row or a big card.</summary>
        public static Bitmap Mock(Bitmap thumb, int mode, bool dark)
        {
            return Card(thumb, mode == 1 ? 168 : mode == 2 ? 640 : 360, mode == 1, dark, new CardInfo { Title = "Your video title", Channel = "Your channel", Meta = "1.2K views · 1 day ago", Length = "12:34", AvatarColour = Color.FromArgb(58, 134, 255) });
        }

        /// <summary>One YouTube-style video card: rounded thumbnail with the length badge, then the channel icon, title
        /// (two lines at most), channel and views, on a dark or light page. <paramref name="side"/> is the Up next layout.</summary>
        public static Bitmap Card(Bitmap thumb, int tw, bool side, bool dark, CardInfo info)
        {
            int th = tw * 9 / 16;
            float s = side ? 1f : Math.Max(0.7f, Math.Min(1.2f, tw / 360f));
            float ts = side ? 1f : Math.Max(0.85f, s); // text never gets smaller than this, so it stays readable
            Color page = dark ? Color.FromArgb(15, 15, 15) : Color.White;
            Color text = dark ? Color.FromArgb(241, 241, 241) : Color.FromArgb(15, 15, 15), muted = dark ? Color.FromArgb(170, 170, 170) : Color.FromArgb(96, 96, 96);
            using (var titleFont = new Font("Segoe UI Semibold", (side ? 14f : 15f) * ts, GraphicsUnit.Pixel))
            using (var smallFont = new Font("Segoe UI", (side ? 12f : 13f) * ts, GraphicsUnit.Pixel))
            using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisWord })
            {
                const TextFormatFlags One = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
                int titleLine = TextRenderer.MeasureText("Ag", titleFont, Size.Empty, One).Height + 1, smallLine = TextRenderer.MeasureText("Ag", smallFont, Size.Empty, One).Height + 1;
                int textX = side ? tw + 8 : (int)(48 * s);
                int w = side ? tw + 220 : tw;
                int textW = w - textX - 4;
                int h = side ? Math.Max(th, 2 * titleLine + 2 * smallLine + 6) + 8 : th + (int)(12 * s) + 2 * titleLine + 2 * smallLine + 10;
                var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(page);
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    var r = new RectangleF(0, 0, tw, th);
                    using (var path = Theme.RoundRect(r, side ? 6 : 10 * s))
                    {
                        g.SetClip(path);
                        g.DrawImage(thumb, r);
                        g.ResetClip();
                    }
                    if (!string.IsNullOrEmpty(info.Length))
                    using (var f = new Font("Segoe UI", side ? 7.5f : 9f * s, FontStyle.Bold, GraphicsUnit.Point))
                    {
                        string len = info.Length;
                        var sz = TextRenderer.MeasureText(len, f, Size.Empty, One);
                        var badge = new Rectangle(tw - sz.Width - 12, th - sz.Height - 8, sz.Width + 8, sz.Height + 2);
                        using (var p = Theme.RoundRect(badge, 3)) using (var b = new SolidBrush(Color.FromArgb(225, 0, 0, 0))) g.FillPath(b, p);
                        // ClearType needs an opaque background colour to blend against: the badge's.
                        TextRenderer.DrawText(g, len, f, badge, Color.White, Color.FromArgb(18, 18, 18), One | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    }
                    float y = side ? 0 : th + 12 * s;
                    if (!side)
                    {
                        float d = 36 * s;
                        var circle = new RectangleF(0, y, d, d);
                        if (info.Avatar != null)
                            using (var clip = new GraphicsPath()) { clip.AddEllipse(circle); g.SetClip(clip); g.DrawImage(info.Avatar, circle); g.ResetClip(); }
                        else
                        {
                            using (var b = new SolidBrush(info.AvatarColour)) g.FillEllipse(b, circle);
                            string initial = string.IsNullOrEmpty(info.Channel) ? "" : info.Channel.Substring(0, 1).ToUpperInvariant();
                            using (var f = new Font("Segoe UI Semibold", 16f * s, GraphicsUnit.Pixel))
                                TextRenderer.DrawText(g, initial, f, Rectangle.Round(circle), Color.White, info.AvatarColour, One | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                        }
                    }
                    // Text is drawn with GDI ClearType (TextRenderer) onto the opaque page colour, so it's as crisp as the rest of the UI.
                    int ty = (int)y + (side ? 0 : -1);
                    foreach (var line in TitleLines(info.Title ?? "", titleFont, textW, One))
                    {
                        TextRenderer.DrawText(g, line, titleFont, new Rectangle(textX, ty, textW, titleLine), text, page, One);
                        ty += titleLine;
                    }
                    ty += 3;
                    TextRenderer.DrawText(g, info.Channel ?? "", smallFont, new Rectangle(textX, ty, textW, smallLine), muted, page, One);
                    TextRenderer.DrawText(g, info.Meta ?? "", smallFont, new Rectangle(textX, ty + smallLine, textW, smallLine), muted, page, One);
                }
                return bmp;
            }
        }

        // Word-wraps the title to at most two lines; the second ends in "…" if it doesn't fit, like YouTube.
        static List<string> TitleLines(string title, Font f, int width, TextFormatFlags flags)
        {
            var lines = new List<string>();
            var words = title.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string cur = "";
            for (int i = 0; i < words.Length; i++)
            {
                string next = cur.Length == 0 ? words[i] : cur + " " + words[i];
                if (cur.Length > 0 && TextRenderer.MeasureText(next, f, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width > width)
                {
                    if (lines.Count == 1) { lines.Add(string.Join(" ", new[] { cur }.Concat(words.Skip(i)).ToArray())); return lines; }
                    lines.Add(cur); cur = words[i];
                }
                else cur = next;
            }
            if (cur.Length > 0) lines.Add(cur);
            return lines;
        }

        private void Export(ThumbVariant v)
        {
            string dir = report != null && !IsPasted ? Path.GetDirectoryName(report.Path) : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            string baseName = report != null ? Path.GetFileNameWithoutExtension(report.Path) : "thumbnail";
            using (var d = new SaveFileDialog
            {
                Filter = "JPEG (best for YouTube)|*.jpg|PNG|*.png", InitialDirectory = dir,
                FileName = baseName + "_" + BatchImagePanel.SafeSuffix(v.Name) + ".jpg", OverwritePrompt = true, Title = "Export thumbnail (1920×1080)"
            })
            {
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                if (report != null && string.Equals(Path.GetFullPath(d.FileName), Path.GetFullPath(report.Path), StringComparison.OrdinalIgnoreCase))
                { MessageBox.Show(FindForm(), "Choose a different name so your original isn't replaced.", "Thumbnail Helper"); return; }
                try
                {
                    long size = Save(v.Image, d.FileName);
                    status.Text = "Saved " + Path.GetFileName(d.FileName) + " (1920×1080, " + ImageUtil.FormatBytes(size) + ")." +
                        (size > MaxBytes ? " It's over YouTube's 2 MB limit: export as JPEG instead." : "");
                }
                catch (Exception ex) { MessageBox.Show(FindForm(), "Couldn't save: " + BatchImagePanel.FriendlyError(ex), "Thumbnail Helper", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        public const int ExportW = 1920, ExportH = 1080;
        const long MaxBytes = 2 * 1024 * 1024;

        /// <summary>Saves at 1920×1080. JPEG starts at quality 92 and steps down until it's under YouTube's 2 MB limit.</summary>
        public static long Save(Bitmap img, string path)
        {
            using (var big = new Bitmap(ExportW, ExportH, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(big))
                using (var attrs = new ImageAttributes())
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.CompositingQuality = CompositingQuality.HighQuality;
                    attrs.SetWrapMode(WrapMode.TileFlipXY); // no dark fringe at the edges
                    g.DrawImage(img, new Rectangle(0, 0, ExportW, ExportH), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, attrs);
                }
                if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) { big.Save(path, ImageFormat.Png); return new FileInfo(path).Length; }
                byte[] data = null;
                for (int q = 92; q >= 50; q -= 6)
                {
                    data = Conversion.ImageConv.JpegBytes(big, q);
                    if (data.Length <= MaxBytes) break;
                }
                File.WriteAllBytes(path, data);
                return data.Length;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Interlocked.Increment(ref job);
                if (report != null) report.Dispose();
                foreach (var v in variants) v.Dispose();
                if (original.Image != null) original.Image.Dispose();
                if (avatar != null) avatar.Dispose();
                if (pastedDir != null) try { Directory.Delete(pastedDir, true); } catch (Exception) { }
                if (samples != null) foreach (var x in samples) x.Dispose();
                if (picks != null) foreach (var x in picks) x.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
