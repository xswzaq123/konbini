using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Konbini.Video;

namespace Konbini
{
    public class YtDownloaderTool : ITool
    {
        public string Name { get { return "YouTube Downloader"; } }
        public string Category { get { return "Video"; } }
        public string Description { get { return "Paste a YouTube link and save the video as MP4 in the quality you pick, or just the sound as MP3. Only download videos you have the right to keep."; } }
        public Control CreateView() { return new YtDownloaderView(); }
    }

    /// <summary>One video at a time: paste a link, Get info, pick a quality, Download. yt-dlp and ffmpeg are downloaded
    /// components (asked first); nothing runs until the user clicks.</summary>
    public class YtDownloaderView : UserControl, IBusy
    {
        private readonly TextBox link;
        private readonly Button infoBtn, downloadBtn, cancelBtn, openBtn, folderBtn, thumbBtn;
        private readonly PictureBox thumb;
        private readonly Label title, meta, folderLabel, status;
        private readonly ComboBox quality;
        private readonly SlimProgress bar;
        private readonly Card videoCard, saveCard;
        private YtInfo info;
        private string folder, lastFile;
        private volatile bool cancel;
        private int job;

        /// <summary>Test switch: the folder downloads go to (otherwise the user's Downloads folder).</summary>
        public static string FolderOverride;

        public bool Busy { get; private set; }

        public YtDownloaderView()
        {
            Dock = DockStyle.Fill; Font = Theme.Body; BackColor = Theme.Bg;
            folder = FolderOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            int line = TextRenderer.MeasureText("Ag", Theme.Body).Height, rowH = line + Math.Max(10, line * 2 / 3);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.AutoScroll = false; root.HorizontalScroll.Maximum = 0; root.HorizontalScroll.Visible = false; root.HorizontalScroll.Enabled = false; root.AutoScroll = true;
            Controls.Add(root);
            int row = 0; // fixed rows: hidden cards must keep their place

            // ---- link ----
            var linkCard = NewCard("VIDEO LINK");
            var lg = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
            lg.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); lg.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); lg.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            link = new TextBox();
            Ui.Cue(link, "https://www.youtube.com/watch?v=…");
            var framed = Ui.Frame(link); framed.Dock = DockStyle.Fill; framed.Height = rowH; framed.Margin = new Padding(0, 3, 8, 3);
            infoBtn = Theme.PrimaryButton("Get video");
            infoBtn.Margin = new Padding(0, 3, 0, 3);
            // Save thumbnail works from the link alone (i.ytimg.com, no yt-dlp), so it sits beside Get video
            thumbBtn = Theme.SecondaryButton("Save thumbnail"); thumbBtn.Margin = new Padding(8, 3, 0, 3); thumbBtn.Padding = infoBtn.Padding;
            lg.Controls.Add(framed, 0, 0); lg.Controls.Add(infoBtn, 1, 0); lg.Controls.Add(thumbBtn, 2, 0);
            var hint = Theme.MutedLabel("Paste a link to one YouTube video or Short, then Get video to download it, or Save thumbnail for its picture at the largest size. Playlists aren't downloaded, only the video in the link.");
            hint.Margin = new Padding(0, 4, 0, 0); hint.Dock = DockStyle.Fill;
            lg.Controls.Add(hint, 0, 1); lg.SetColumnSpan(hint, 3);
            linkCard.Controls.Add(lg); FitCard(linkCard, lg);
            root.Controls.Add(linkCard, 0, row++);

            // ---- video ----
            videoCard = NewCard("VIDEO");
            var vg = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            vg.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); vg.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            thumb = new PictureBox { Size = new Size(192, 108), SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(0, 0, 12, 0) };
            var text = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill };
            title = new Label { AutoSize = true, Font = Theme.Bold, UseMnemonic = false, MaximumSize = new Size(560, 0), Margin = new Padding(0, 0, 0, 4) };
            meta = Theme.MutedLabel(""); meta.UseMnemonic = false;
            text.Controls.Add(title); text.Controls.Add(meta);
            text.SizeChanged += delegate { title.MaximumSize = new Size(Math.Max(120, text.Width - 4), 0); };
            vg.Controls.Add(thumb, 0, 0); vg.Controls.Add(text, 1, 0);
            videoCard.Controls.Add(vg); FitCard(videoCard, vg);
            videoCard.Visible = false;
            root.Controls.Add(videoCard, 0, row++);

            // ---- save ----
            saveCard = NewCard("SAVE");
            var sg = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            sg.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); sg.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            quality = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, Margin = new Padding(0, 3, 0, 3) };
            AddRow(sg, "Quality:", quality);
            folderLabel = new Label { AutoSize = true, UseMnemonic = false, AutoEllipsis = true, Margin = new Padding(0, 7, 8, 0) };
            folderBtn = Theme.SecondaryButton("Change…");
            var fr = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
            fr.Controls.Add(folderLabel); fr.Controls.Add(folderBtn);
            AddRow(sg, "Save to:", fr);
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0) };
            downloadBtn = Theme.PrimaryButton("Download");
            cancelBtn = Theme.SecondaryButton("Cancel"); cancelBtn.Visible = false;
            openBtn = Theme.SecondaryButton("Show in folder"); openBtn.Visible = false;
            foreach (var b in new[] { downloadBtn, cancelBtn, openBtn }) { b.Margin = new Padding(0, 0, 8, 0); buttons.Controls.Add(b); }
            sg.Controls.Add(buttons, 0, sg.RowCount); sg.SetColumnSpan(buttons, 2); sg.RowCount++;
            bar = new SlimProgress { Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
            sg.Controls.Add(bar, 0, sg.RowCount); sg.SetColumnSpan(bar, 2); sg.RowCount++;
            saveCard.Controls.Add(sg); FitCard(saveCard, sg);
            // Always shown: the folder applies to thumbnails too. Quality and Download wait for Get video.
            root.Controls.Add(saveCard, 0, row++);

            status = Theme.MutedLabel(""); status.UseMnemonic = false; status.Dock = DockStyle.Fill; status.Margin = new Padding(2, 4, 0, 0);
            root.Controls.Add(status, 0, row++);
            root.RowCount = row + 1;
            for (int i = 0; i < row; i++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            ShowFolder();
            quality.Enabled = downloadBtn.Enabled = downloadBtn.Visible = false;

            infoBtn.Click += delegate { GetInfo(); };
            link.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; GetInfo(); } };
            downloadBtn.Click += delegate { StartDownload(); };
            cancelBtn.Click += delegate { cancel = true; status.Text = "Stopping…"; };
            openBtn.Click += delegate { if (lastFile != null && File.Exists(lastFile)) System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + lastFile + "\""); };
            thumbBtn.Click += delegate { SaveThumbnail(); };
            folderBtn.Click += delegate
            {
                using (var d = new FolderBrowserDialog { SelectedPath = folder, Description = "Save downloads to" })
                    if (d.ShowDialog(this) == DialogResult.OK) { folder = d.SelectedPath; ShowFolder(); }
            };
        }

        void ShowFolder() { folderLabel.Text = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar)); }

        /// <summary>Asks for yt-dlp (and ffmpeg for downloads) the first time. False if the user said no.</summary>
        bool Ensure(bool needFfmpeg)
        {
            if (!Konbini.Deps.DepPrompt.Ensure(FindForm(), Konbini.Deps.Registry.YtDlp)) return false;
            return !needFfmpeg || Konbini.Deps.DepPrompt.Ensure(FindForm(), Konbini.Deps.Registry.Ffmpeg);
        }

        public void GetInfo()
        {
            if (Busy) return;
            string id = YtDlp.VideoId(link.Text);
            if (id == null) { status.Text = "That doesn't look like a YouTube video link."; return; }
            if (!Ensure(false)) { status.Text = "yt-dlp is needed to read YouTube videos."; return; }
            int my = ++job;
            SetBusy(true, false);
            status.Text = "Getting video details…";
            cancel = false;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                YtInfo got = null; Bitmap img = null; string error = null;
                try
                {
                    got = YtDlp.GetInfo(id, () => cancel || IsDisposed);
                    try { img = Konbini.Thumbs.ThumbPicks.FetchThumbnail(id); } catch (Exception) { } // optional
                }
                catch (OperationCanceledException) { error = "Stopped."; }
                catch (Exception ex) { error = ex.Message; }
                OnUi(() =>
                {
                    SetBusy(false, false);
                    if (my != job) { if (img != null) img.Dispose(); return; }
                    if (error != null) { status.Text = error; if (img != null) img.Dispose(); return; }
                    ShowInfo(got, img);
                }, img);
            });
        }

        void ShowInfo(YtInfo got, Bitmap img)
        {
            info = got;
            var old = thumb.Image; thumb.Image = img; if (old != null) old.Dispose();
            thumb.Visible = img != null;
            title.Text = got.Title;
            meta.Text = string.Join(" · ", new[] { got.Channel, got.Duration }.Where(s => !string.IsNullOrEmpty(s)));
            quality.Items.Clear();
            foreach (var q in got.Qualities) quality.Items.Add(q);
            // Default: 1080p if there is one, otherwise the best below it
            int pick = got.Qualities.FindIndex(q => q.Height > 0 && q.Height <= 1080);
            if (quality.Items.Count > 0) quality.SelectedIndex = pick >= 0 ? pick : 0;
            videoCard.Visible = saveCard.Visible = true;
            quality.Enabled = downloadBtn.Enabled = downloadBtn.Visible = true;
            openBtn.Visible = false; bar.Value = 0;
            status.Text = "";
            Theme.Apply(this);
        }

        public void StartDownload()
        {
            if (Busy || info == null || quality.SelectedItem == null) return;
            var q = (YtQuality)quality.SelectedItem;
            if (!Ensure(true)) { status.Text = "yt-dlp and the video engine (ffmpeg) are needed to download."; return; }
            try { Directory.CreateDirectory(folder); }
            catch (Exception ex) { status.Text = "Can't save to the chosen folder: " + ex.Message; return; }
            string id = info.Id, dest = folder;
            int my = ++job;
            cancel = false;
            SetBusy(true, true);
            bar.Value = 0; openBtn.Visible = false;
            status.Text = "Starting…";
            Memory.RunStarting();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string saved = null, error = null;
                int lastPc = -1; string lastStage = null;
                try
                {
                    saved = YtDlp.Download(id, q.Height, dest, (pc, speed, stage) =>
                    {
                        int p = (int)pc;
                        if (p == lastPc && stage == lastStage) return;
                        lastPc = p; lastStage = stage;
                        OnUi(() =>
                        {
                            if (my != job || !Busy) return;
                            bar.Value = p;
                            status.Text = stage == "convert" ? (q.Height == 0 ? "Making the MP3…" : "Joining video and sound…")
                                : "Downloading… " + p + "%" + (speed.Length > 0 && !speed.Contains("Unknown") ? " · " + speed : "");
                        }, null);
                    }, () => cancel || IsDisposed);
                }
                catch (OperationCanceledException) { error = "Stopped. Nothing was saved."; }
                catch (Konbini.Deps.DependencyException ex) { error = ex.Message; }
                catch (Exception ex) { error = ex.Message; }
                OnUi(() =>
                {
                    SetBusy(false, true);
                    Memory.ReleaseAfterRun();
                    if (error != null) { status.Text = error; bar.Value = 0; return; }
                    lastFile = saved; bar.Value = 100; openBtn.Visible = true;
                    status.Text = "Saved " + Path.GetFileName(saved) + " (" + ImageUtil.FormatBytes(new FileInfo(saved).Length) + ").";
                }, null);
            });
        }

        /// <summary>Saves the largest thumbnail as the original JPEG from i.ytimg.com (no yt-dlp, no re-encoding).</summary>
        public void SaveThumbnail()
        {
            if (Busy) return;
            string id = YtDlp.VideoId(link.Text);
            if (id == null && info != null && link.Text.Trim().Length == 0) id = info.Id;
            if (id == null) { status.Text = "That doesn't look like a YouTube video link."; return; }
            try { Directory.CreateDirectory(folder); }
            catch (Exception ex) { status.Text = "Can't save to the chosen folder: " + ex.Message; return; }
            string dest = folder, known = info != null && info.Id == id ? info.Title : null;
            int my = ++job;
            SetBusy(true, false);
            status.Text = "Getting the thumbnail…";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string saved = null, error = null; int w = 0, h = 0;
                try
                {
                    var data = Konbini.Thumbs.ThumbPicks.FetchThumbnailBytes(id);
                    if (data == null) throw new IOException("This video has no thumbnail. Check the link.");
                    // Name it after the video: the title we already have, else YouTube's oEmbed (optional), else the ID
                    string title = known ?? Konbini.Thumbs.ThumbPicks.FetchTitle(id);
                    string name = SafeName(string.IsNullOrEmpty(title) ? "YouTube " + id : title) + " thumbnail.jpg";
                    using (var ms = new MemoryStream(data)) using (var img = Image.FromStream(ms)) { w = img.Width; h = img.Height; }
                    saved = YtDlp.Unique(Path.Combine(dest, name));
                    File.WriteAllBytes(saved, data);
                }
                catch (Exception ex) { error = ex.Message; }
                OnUi(() =>
                {
                    SetBusy(false, false);
                    if (my != job) return;
                    if (error != null) { status.Text = error; return; }
                    lastFile = saved; openBtn.Visible = true;
                    status.Text = "Saved " + Path.GetFileName(saved) + " (" + w + "×" + h + ").";
                }, null);
            });
        }

        static string SafeName(string s)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) s = (s ?? "").Replace(c, '_');
            s = s.Trim().TrimEnd('.');
            if (s.Length > 120) s = s.Substring(0, 120).Trim();
            return s.Length > 0 ? s : "YouTube video";
        }

        void SetBusy(bool busy, bool downloading)
        {
            Busy = busy;
            infoBtn.Enabled = link.Enabled = !busy;
            downloadBtn.Visible = (!busy || !downloading) && info != null;
            cancelBtn.Visible = busy && downloading;
            folderBtn.Enabled = thumbBtn.Enabled = !busy;
            quality.Enabled = !busy && info != null;
            downloadBtn.Enabled = !busy && info != null;
            if (busy && downloading) Theme.Apply(saveCard);
        }

        // Marshal to the UI thread; drops the update (and disposes the bitmap) if the page is gone.
        void OnUi(Action a, IDisposable orphan)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) { if (orphan != null) orphan.Dispose(); return; }
                BeginInvoke(a);
            }
            catch (InvalidOperationException) { if (orphan != null) orphan.Dispose(); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { cancel = true; if (thumb.Image != null) { thumb.Image.Dispose(); thumb.Image = null; } }
            base.Dispose(disposing);
        }

        // ---- layout helpers (same as Icon Maker) ----
        static void FitCard(Card card, Control body)
        {
            card.AutoSize = false;
            body.SizeChanged += delegate { card.Height = body.Height + card.Padding.Vertical; };
        }
        static Card NewCard(string t) { return new Card { Title = t, Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 8) }; }
        static void AddRow(TableLayoutPanel t, string label, Control c)
        {
            var l = Ui.L(label); l.Anchor = AnchorStyles.Left; l.Margin = new Padding(0, 0, 10, 0);
            t.Controls.Add(l, 0, t.RowCount); t.Controls.Add(c, 1, t.RowCount); t.RowCount++;
        }
    }
}
