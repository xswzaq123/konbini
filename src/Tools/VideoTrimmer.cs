using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Konbini.Conversion;
using Konbini.Video;

namespace Konbini
{
    public class VideoTrimmerTool : ITool
    {
        public string Name { get { return "Video Trimmer"; } }
        public string Category { get { return "Video"; } }
        public string Description { get { return "Cut the start and end off videos. Preview with sound, set In and Out points, then save — instantly without quality loss, or frame-exact."; } }

        public Control CreateView()
        {
            var opts = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
            var mode = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
            mode.Items.AddRange(new object[] { "Lossless (instant, original quality)", "Precise (frame-exact, re-encodes)" });
            mode.SelectedIndex = 0;
            var hint = Theme.MutedLabel(""); hint.MaximumSize = new Size(300, 0);
            Action syncHint = () => hint.Text = mode.SelectedIndex == 0
                ? "Keeps the original quality and format. The cut starts at the nearest keyframe at or before In, so it may begin a moment early."
                : "Cuts exactly at your In and Out points. Saves as MP4 (H.264); takes about as long as playing the clip, or less.";
            mode.SelectedIndexChanged += delegate { syncHint(); };
            syncHint();
            opts.Controls.Add(Ui.L("Mode:"), 0, 0); opts.Controls.Add(mode, 1, 0);
            opts.Controls.Add(hint, 0, 1); opts.SetColumnSpan(hint, 2);

            var panel = new BatchImagePanel("Trim videos", opts) { Suffix = "_trimmed", MaxWorkers = 1 };
            panel.Noun = "video"; panel.DetailsHeader = "Details";
            panel.AutoSuffix = () => "_trimmed";

            var infos = new ConcurrentDictionary<string, ProbeInfo>(StringComparer.OrdinalIgnoreCase);
            // In/Out per file, in seconds. Missing = the whole video.
            var ranges = new ConcurrentDictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
            panel.Accept = p =>
            {
                try { var k = FileDetector.Detect(p); return k != null && k.Category == Conversion.Category.Video; } catch { return false; }
            };
            panel.Describe = p =>
            {
                if (!Ffmpeg.Available)
                {
                    try
                    {
                        var vp = WinRT.Await(WinRT.Open(p).Properties.GetVideoPropertiesAsync());
                        if (vp.Width > 0) return vp.Width + " × " + vp.Height + " · " + VideoCompress.FormatDuration(vp.Duration.TotalSeconds);
                    }
                    catch { }
                    return "Video";
                }
                var info = Ffmpeg.Probe(p);
                infos[p] = info;
                return info.DisplayWidth + " × " + info.DisplayHeight + " · " + Trim.Format(info.Duration);
            };
            panel.Thumbnail = (p, box) =>
            {
                ProbeInfo info; infos.TryGetValue(p, out info);
                double at = info != null && info.Duration > 0 ? Math.Min(1.0, info.Duration / 3) : 0;
                return Ffmpeg.Frame(p, at, box) ?? ImageUtil.IconThumb(p, box);
            };

            Action<string> showRange = p =>
            {
                double[] r; ProbeInfo i;
                if (!ranges.TryGetValue(p, out r) || !infos.TryGetValue(p, out i)) return;
                bool whole = r[0] <= 0.001 && r[1] >= i.Duration - 0.001;
                panel.ReportProgress(p, whole ? "Whole video (set In / Out)" : "Keep " + Trim.Format(r[0]) + " – " + Trim.Format(r[1]) + " (" + Trim.Format(r[1] - r[0]) + ")");
            };
            var editor = TrimEditor.Attach(panel, infos, ranges, i => new[] { 0.0, i.Duration }, showRange);

            bool precise = false;
            panel.BeforeRun = delegate
            {
                if (!Konbini.Deps.DepPrompt.Ensure(panel, Ffmpeg.Dep)) throw new OperationCanceledException();
                editor.Pause();
                precise = mode.SelectedIndex == 1;
            };
            panel.Process = (src, baseOut) =>
            {
                ProbeInfo info;
                if (!infos.TryGetValue(src, out info)) infos[src] = info = Ffmpeg.Probe(src);
                double[] r;
                if (!ranges.TryGetValue(src, out r)) r = new[] { 0.0, info.Duration };
                if (r[0] <= 0.001 && r[1] >= info.Duration - 0.001) return "Skipped: whole video selected (set In / Out points first)";
                string outPath = panel.ReservePath(baseOut + Trim.ExtensionFor(src, precise));
                string tmp = Path.Combine(Path.GetDirectoryName(outPath), "." + Path.GetFileNameWithoutExtension(outPath) + ".konbini-" + Guid.NewGuid().ToString("N").Substring(0, 8) + Path.GetExtension(outPath));
                try
                {
                    panel.ReportProgress(src, "Trimming…");
                    Trim.Run(src, tmp, r[0], r[1], precise, info, pc => panel.ReportProgress(src, "Trimming " + pc + "%"), () => panel.CancelRequested);
                    if (File.Exists(outPath)) File.Replace(tmp, outPath, null); else // overwrite only after the user confirmed; Replace keeps the original if it fails
                    File.Move(tmp, outPath);
                }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                return "Done · kept " + Trim.Format(r[0]) + " – " + Trim.Format(r[1]) + " (" + Trim.Format(r[1] - r[0]) + ") · " + ImageUtil.FormatBytes(new FileInfo(outPath).Length);
            };
            return panel;
        }
    }

    /// <summary>Video preview with a timeline: play/pause, scrub, and set the In and Out points of one video.</summary>
    public class TrimEditor : Card
    {
        public event Action<string, double, double> RangeChanged;
        public string CurrentPath;

        /// <summary>
        /// Puts an editor beside a batch's list and wires it up: picking a video opens it, the first video added opens automatically,
        /// and each file's In/Out is kept in <paramref name="ranges"/> (seconds). defaultRange gives a new file's range;
        /// showRange is called after a range changes (e.g. to show it in the list).
        /// </summary>
        public static TrimEditor Attach(BatchImagePanel panel, ConcurrentDictionary<string, ProbeInfo> infos, ConcurrentDictionary<string, double[]> ranges,
            Func<ProbeInfo, double[]> defaultRange, Action<string> showRange)
        {
            var editor = new TrimEditor();
            panel.SetSidePane(editor, 34);
            editor.RangeChanged += (p, a, b) => { ranges[p] = new[] { a, b }; if (showRange != null) showRange(p); };

            string loading = null;
            Action<string> open = p =>
            {
                if (p == null) { editor.Clear(); return; }
                if (p.Equals(editor.CurrentPath, StringComparison.OrdinalIgnoreCase) || p.Equals(loading, StringComparison.OrdinalIgnoreCase)) return;
                if (!Ffmpeg.Available) { editor.ShowNeedsEngine(() => { if (Konbini.Deps.DepPrompt.Ensure(panel, Ffmpeg.Dep)) { editor.CurrentPath = null; loading = null; editor.Clear(); } }); return; }
                loading = p;
                editor.ShowMessage("Opening " + Path.GetFileName(p) + "…");
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    ProbeInfo info = null; string error = null;
                    try { if (!infos.TryGetValue(p, out info)) infos[p] = info = Ffmpeg.Probe(p); }
                    catch (Exception ex) { error = ex.Message; }
                    if (!panel.IsHandleCreated) return;
                    panel.BeginInvoke((Action)delegate
                    {
                        if (loading != p) return;
                        loading = null;
                        if (error != null || info == null || !info.HasVideo) { editor.ShowMessage(error ?? "This file has no video in it."); return; }
                        double[] r;
                        bool isNew = !ranges.TryGetValue(p, out r);
                        if (isNew) ranges[p] = r = defaultRange(info);
                        editor.Load(p, info, r[0], r[1]);
                        if (isNew && showRange != null) showRange(p);
                    });
                });
            };
            Func<string> selected = () => panel.List.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag).FirstOrDefault();
            panel.List.SelectedIndexChanged += delegate { var s = selected(); if (s != null) open(s); };
            panel.ItemsChanged += delegate
            {
                var files = panel.Files;
                foreach (var k in ranges.Keys.ToList()) if (!files.Contains(k, StringComparer.OrdinalIgnoreCase)) { double[] x; ranges.TryRemove(k, out x); }
                if (editor.CurrentPath != null && !files.Contains(editor.CurrentPath, StringComparer.OrdinalIgnoreCase)) editor.Clear();
                if (editor.CurrentPath == null && files.Length > 0 && panel.List.Items.Count > 0)
                {
                    panel.List.Items[0].Selected = true; panel.List.Items[0].Focused = true;
                    open(files[0]);
                }
            };
            panel.Disposed += delegate { editor.Clear(); };
            panel.VisibleChanged += delegate { if (!panel.Visible) editor.Pause(); };
            return editor;
        }

        private readonly VideoView view = new VideoView();
        private readonly Timeline timeline = new Timeline();
        private readonly Label message, timeLbl, rangeLbl;
        private readonly Button play, playSel, setIn, setOut, back, fwd, needsEngine;
        private readonly LinkLabel resetLink;
        private readonly TableLayoutPanel body;
        private PreviewPlayer player;
        private ProbeInfo info;
        private bool playingSelection;
        private Action engineAction;
        private readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 100 };

        public TrimEditor()
        {
            Title = "Preview";
            body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            view.Dock = DockStyle.Fill; view.Margin = Padding.Empty;
            message = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.Muted, Tag = Theme.MutedTag,
                Text = "Add a video, then pick it in the list to preview and trim it." };
            needsEngine = Theme.SecondaryButton("Download video engine…"); needsEngine.Visible = false; needsEngine.Anchor = AnchorStyles.None;
            needsEngine.Click += delegate { if (engineAction != null) engineAction(); };
            var stage = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            stage.Controls.Add(view); stage.Controls.Add(message);
            stage.Controls.Add(needsEngine);
            stage.Resize += delegate { needsEngine.Location = new Point((stage.Width - needsEngine.Width) / 2, stage.Height / 2 + 24); };
            body.Controls.Add(stage, 0, 0);

            timeline.Dock = DockStyle.Fill; timeline.Margin = new Padding(0, 6, 0, 0);
            body.Controls.Add(timeline, 0, 1);

            var row = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 4, 0, 0) };
            play = Theme.PrimaryButton("▶ Play");
            playSel = Theme.SecondaryButton("Play selection");
            back = Theme.SecondaryButton("◀ 1s"); fwd = Theme.SecondaryButton("1s ▶");
            setIn = Theme.SecondaryButton("Set In [I]"); setOut = Theme.SecondaryButton("Set Out [O]");
            // Compact transport buttons, so the picture keeps its height in small windows.
            foreach (var b in new[] { play, playSel, back, fwd, setIn, setOut }) { b.Padding = new Padding(6, 1, 6, 1); b.Margin = new Padding(0, 2, 4, 2); }
            setIn.Margin = new Padding(10, 2, 4, 2);
            row.Controls.AddRange(new Control[] { play, playSel, back, fwd, setIn, setOut });
            body.Controls.Add(row, 0, 2);

            var labels = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 2, 0, 0) };
            timeLbl = new Label { AutoSize = true, Font = new Font("Consolas", Theme.Pt(10f)), Margin = new Padding(0, 3, 16, 0) };
            rangeLbl = new Label { AutoSize = true, ForeColor = Theme.Muted, Tag = Theme.MutedTag, Margin = new Padding(0, 4, 0, 0) };
            var resetLink = new LinkLabel { Text = "Reset", AutoSize = true, Margin = new Padding(10, 4, 0, 0), LinkBehavior = LinkBehavior.HoverUnderline,
                LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentHover, DisabledLinkColor = Theme.Muted };
            resetLink.LinkClicked += delegate { if (info == null) return; timeline.In = 0; timeline.Out = info.Duration; RangeUpdated(); };
            labels.Controls.Add(timeLbl); labels.Controls.Add(rangeLbl); labels.Controls.Add(resetLink);
            this.resetLink = resetLink;
            body.Controls.Add(labels, 0, 3);
            Controls.Add(body);
            Theme.Apply(this);

            play.Click += delegate { TogglePlay(false); };
            playSel.Click += delegate { TogglePlay(true); };
            back.Click += delegate { SeekBy(-1); };
            fwd.Click += delegate { SeekBy(1); };
            setIn.Click += delegate { SetIn(timeline.Position); };
            setOut.Click += delegate { SetOut(timeline.Position); };
            timeline.Seeking += t => { Pause(); timeline.Position = t; if (player != null) player.ShowFrameAt(t); UpdateLabels(); };
            timeline.RangeEdited += delegate { RangeUpdated(); };
            tick.Tick += delegate
            {
                if (player == null) return;
                if (player.Playing) { timeline.Position = player.Position; UpdateLabels(); }
            };
            // Keys work anywhere in the editor (and when the timeline has focus).
            var keyed = new Control[] { this, view, timeline, play, playSel, back, fwd, setIn, setOut };
            foreach (Control c in keyed)
                c.PreviewKeyDown += (s, e) => { if (IsEditorKey(e.KeyCode)) e.IsInputKey = true; };
            foreach (Control c in keyed)
                c.KeyDown += (s, e) => { if (HandleKey(e)) { e.Handled = true; e.SuppressKeyPress = true; } };
            view.Clicked += () => { view.Focus(); TogglePlay(false); };
            view.CropMoved += (cx, cy) => { if (CropChanged != null && CurrentPath != null) CropChanged(CurrentPath, cx, cy); };
            SetEnabled(false);
        }

        private static bool IsEditorKey(Keys k) { return k == Keys.Space || k == Keys.Left || k == Keys.Right || k == Keys.I || k == Keys.O || k == Keys.Home || k == Keys.End; }

        private bool HandleKey(KeyEventArgs e)
        {
            if (info == null) return false;
            switch (e.KeyCode)
            {
                case Keys.Space: TogglePlay(false); return true;
                case Keys.I: SetIn(timeline.Position); return true;
                case Keys.O: SetOut(timeline.Position); return true;
                case Keys.Left: SeekBy(e.Shift ? -1 : -1 / player.Fps); return true;
                case Keys.Right: SeekBy(e.Shift ? 1 : 1 / player.Fps); return true;
                case Keys.Home: Seek(timeline.In); return true;
                case Keys.End: Seek(timeline.Out); return true;
            }
            return false;
        }

        private void SetEnabled(bool on)
        {
            foreach (var b in new Control[] { play, playSel, back, fwd, setIn, setOut, resetLink, timeline }) b.Enabled = on;
            view.Visible = on; message.Visible = !on;
            if (!on) { timeLbl.Text = ""; rangeLbl.Text = ""; }
        }

        public void ShowMessage(string text)
        {
            DisposePlayer();
            CurrentPath = null; info = null;
            message.Text = text; needsEngine.Visible = false;
            SetEnabled(false);
        }

        public void ShowNeedsEngine(Action download)
        {
            ShowMessage("Previewing needs the video engine (ffmpeg), a free download of about 100 MB.");
            engineAction = download; needsEngine.Visible = true;
        }

        public void Clear() { ShowMessage("Add a video, then pick it in the list to preview and trim it."); }

        public void Load(string path, ProbeInfo info, double inPoint, double outPoint)
        {
            DisposePlayer();
            CurrentPath = path; this.info = info;
            player = new PreviewPlayer(path, info);
            var p = player;
            p.Frame += (buf, t) => view.SetFrame(buf, p.FrameWidth, p.FrameHeight);
            p.Ended += () => { if (IsHandleCreated) BeginInvoke((Action)delegate { if (player == p) OnEnded(); }); };
            timeline.Duration = info.Duration; timeline.In = inPoint; timeline.Out = outPoint; timeline.Position = inPoint;
            view.Clear(p.FrameWidth, p.FrameHeight);
            SetEnabled(true); needsEngine.Visible = false;
            play.Text = "▶ Play";
            p.ShowFrameAt(inPoint);
            UpdateLabels();
            tick.Start();
            if (Loaded != null) Loaded(path);
        }

        // ---- optional crop window (Vertical Reframe): drawn over the picture, dragged to position it ----
        /// <summary>Raised when the user drags the crop window: (file, centre x, centre y) in 0..1 of the frame.</summary>
        public event Action<string, double, double> CropChanged;
        /// <summary>Raised after a video has been opened in the editor.</summary>
        public event Action<string> Loaded;
        /// <summary>Shows a crop window of the given shape (e.g. 9:16); 0 hides it.</summary>
        public void SetCropAspect(int aw, int ah) { view.SetCrop(aw, ah); }
        public void SetCropCenter(double cx, double cy) { view.SetCropCenter(cx, cy); }
        public double CropX { get { return view.CropX; } }
        public double CropY { get { return view.CropY; } }

        private void DisposePlayer()
        {
            tick.Stop();
            if (player != null) { var p = player; player = null; p.Dispose(); }
            playingSelection = false;
        }

        public void Pause()
        {
            if (player == null || !player.Playing) return;
            player.Stop();
            play.Text = "▶ Play"; playSel.Text = "Play selection";
            timeline.Position = player.Position; UpdateLabels();
        }

        private void TogglePlay(bool selection)
        {
            if (player == null) return;
            if (player.Playing) { Pause(); return; }
            playingSelection = selection;
            double start = timeline.Position;
            if (selection || start >= info.Duration - 0.05 || (selection && (start < timeline.In || start >= timeline.Out))) start = selection ? timeline.In : 0;
            if (start >= info.Duration - 0.05) start = 0;
            player.Play(start, selection ? timeline.Out : info.Duration);
            if (selection) playSel.Text = "❚❚ Pause"; else play.Text = "❚❚ Pause";
            tick.Start();
        }

        private void OnEnded()
        {
            play.Text = "▶ Play"; playSel.Text = "Play selection";
            if (player != null) timeline.Position = playingSelection ? timeline.Out : Math.Min(info.Duration, player.Position);
            UpdateLabels();
        }

        private void Seek(double t)
        {
            if (info == null) return;
            bool was = player.Playing;
            Pause();
            t = Math.Max(0, Math.Min(info.Duration, t));
            timeline.Position = t; player.ShowFrameAt(t); UpdateLabels();
            if (was) player.Play(t, info.Duration);
            if (was) play.Text = "❚❚ Pause";
        }

        private void SeekBy(double d) { Seek(timeline.Position + d); }

        private void SetIn(double t)
        {
            if (info == null) return;
            timeline.In = Math.Min(t, Math.Max(0, timeline.Out - Trim.MinLength));
            RangeUpdated();
        }

        private void SetOut(double t)
        {
            if (info == null) return;
            timeline.Out = Math.Max(t, Math.Min(info.Duration, timeline.In + Trim.MinLength));
            RangeUpdated();
        }

        private void RangeUpdated()
        {
            UpdateLabels();
            if (RangeChanged != null && CurrentPath != null) RangeChanged(CurrentPath, timeline.In, timeline.Out);
        }

        private void UpdateLabels()
        {
            if (info == null) return;
            timeLbl.Text = Trim.Format(timeline.Position, true) + " / " + Trim.Format(info.Duration, true);
            rangeLbl.Text = "In " + Trim.Format(timeline.In) + "  ·  Out " + Trim.Format(timeline.Out) + "  ·  Keeps " + Trim.Format(timeline.Out - timeline.In);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { DisposePlayer(); tick.Dispose(); }
            base.Dispose(disposing);
        }

        // ---- the picture: the newest decoded frame, letterboxed ----
        private class VideoView : Control
        {
            private readonly object gate = new object();
            private byte[] pending; private bool hasPending; private int pw, ph;   // one frame buffer, reused; hasPending = a newer frame than the bitmap
            private Bitmap bmp;
            private int invalidatePosted;

            public VideoView()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
                BackColor = Color.Black; Cursor = Cursors.Hand;
            }

            /// <summary>A click that wasn't a drag.</summary>
            public event Action Clicked;
            public event Action<double, double> CropMoved;
            private int cropW, cropH;               // crop shape, 0 = no crop window
            private double cx = 0.5, cy = 0.5;      // crop centre in 0..1 of the frame
            public double CropX { get { return cx; } }
            public double CropY { get { return cy; } }
            private Point downAt; private bool down, dragged;
            private double downCx, downCy;

            public void SetCrop(int aw, int ah) { cropW = aw; cropH = ah; Cursor = aw > 0 ? Cursors.SizeAll : Cursors.Hand; Invalidate(); }
            public void SetCropCenter(double x, double y) { cx = Math.Max(0, Math.Min(1, x)); cy = Math.Max(0, Math.Min(1, y)); Invalidate(); }

            private RectangleF PictureRect()
            {
                int w = bmp != null ? bmp.Width : pw, h = bmp != null ? bmp.Height : ph;
                if (w <= 0 || h <= 0) return RectangleF.Empty;
                float k = Math.Min(ClientSize.Width / (float)w, ClientSize.Height / (float)h);
                return new RectangleF((ClientSize.Width - w * k) / 2, (ClientSize.Height - h * k) / 2, w * k, h * k);
            }

            // The crop window in client coordinates (same rule as Reframe.CropRect, in fractions of the picture).
            private RectangleF CropRectF(RectangleF r, out bool horizontal)
            {
                double src = r.Width / Math.Max(1f, r.Height), target = cropW / (double)cropH;
                horizontal = src > target;
                double fw = horizontal ? target / src : 1, fh = horizontal ? 1 : src / target;
                double x0 = Math.Max(0, Math.Min(1 - fw, cx - fw / 2)), y0 = Math.Max(0, Math.Min(1 - fh, cy - fh / 2));
                return new RectangleF(r.X + (float)(x0 * r.Width), r.Y + (float)(y0 * r.Height), (float)(fw * r.Width), (float)(fh * r.Height));
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                down = true; dragged = false; downAt = e.Location; downCx = cx; downCy = cy;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (!down || cropW <= 0) return;
                if (!dragged && Math.Abs(e.X - downAt.X) + Math.Abs(e.Y - downAt.Y) < 4) return;
                dragged = true;
                var r = PictureRect(); if (r.Width <= 0) return;
                bool horizontal; var c = CropRectF(r, out horizontal);
                // Keep the centre where the window can actually go, so it moves straight away when dragged back.
                double hw = c.Width / r.Width / 2, hh = c.Height / r.Height / 2;
                cx = Math.Max(hw, Math.Min(1 - hw, downCx + (e.X - downAt.X) / r.Width));
                cy = Math.Max(hh, Math.Min(1 - hh, downCy + (e.Y - downAt.Y) / r.Height));
                Invalidate();
                if (CropMoved != null) CropMoved(cx, cy);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (down && !dragged && Clicked != null) Clicked();
                down = false;
            }

            public void Clear(int w, int h)
            {
                lock (gate) { hasPending = false; pw = w; ph = h; }
                if (bmp != null) { bmp.Dispose(); bmp = null; }
                Invalidate();
            }

            // Called on player threads: keep a copy, then ask the UI to repaint once.
            public void SetFrame(byte[] buf, int w, int h)
            {
                lock (gate)
                {
                    if (pending == null || pending.Length != buf.Length) pending = new byte[buf.Length];
                    Buffer.BlockCopy(buf, 0, pending, 0, buf.Length); pw = w; ph = h; hasPending = true;
                }
                if (Interlocked.Exchange(ref invalidatePosted, 1) == 0 && IsHandleCreated)
                {
                    try { BeginInvoke((Action)delegate { invalidatePosted = 0; Invalidate(); }); }
                    catch (InvalidOperationException) { invalidatePosted = 0; }
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Color.Black);
                lock (gate)
                {
                    if (hasPending && pending != null)
                    {
                        if (bmp == null || bmp.Width != pw || bmp.Height != ph) { if (bmp != null) bmp.Dispose(); bmp = new Bitmap(pw, ph, PixelFormat.Format32bppRgb); }
                        var d = bmp.LockBits(new Rectangle(0, 0, pw, ph), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                        try { for (int y = 0; y < ph; y++) System.Runtime.InteropServices.Marshal.Copy(pending, y * pw * 4, d.Scan0 + y * d.Stride, pw * 4); }
                        finally { bmp.UnlockBits(d); }
                        hasPending = false;
                    }
                }
                if (bmp == null) return;
                float k = Math.Min(ClientSize.Width / (float)bmp.Width, ClientSize.Height / (float)bmp.Height);
                var r = new RectangleF((ClientSize.Width - bmp.Width * k) / 2, (ClientSize.Height - bmp.Height * k) / 2, bmp.Width * k, bmp.Height * k);
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(bmp, r);
                if (cropW > 0)
                {
                    bool horizontal; var c = CropRectF(r, out horizontal);
                    using (var shade = new SolidBrush(Color.FromArgb(170, 0, 0, 0)))
                    {
                        g.FillRectangle(shade, r.X, r.Y, c.X - r.X, r.Height);
                        g.FillRectangle(shade, c.Right, r.Y, r.Right - c.Right, r.Height);
                        g.FillRectangle(shade, c.X, r.Y, c.Width, c.Y - r.Y);
                        g.FillRectangle(shade, c.X, c.Bottom, c.Width, r.Bottom - c.Bottom);
                    }
                    using (var guide = new Pen(Color.FromArgb(90, 255, 255, 255), 1))
                        for (int i = 1; i <= 2; i++)
                        {
                            g.DrawLine(guide, c.X + c.Width * i / 3, c.Y, c.X + c.Width * i / 3, c.Bottom);
                            g.DrawLine(guide, c.X, c.Y + c.Height * i / 3, c.Right, c.Y + c.Height * i / 3);
                        }
                    using (var pen = new Pen(Color.White, 2)) g.DrawRectangle(pen, c.X, c.Y, c.Width, c.Height);
                    TextRenderer.DrawText(g, horizontal ? "◀  drag  ▶" : "▲ drag ▼", Font, Rectangle.Round(new RectangleF(c.X, c.Bottom - 24, c.Width, 20)),
                        Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && bmp != null) { bmp.Dispose(); bmp = null; }
                base.Dispose(disposing);
            }
        }

        // ---- timeline: track, kept range, In/Out handles and the playhead ----
        private class Timeline : Control
        {
            public event Action<double> Seeking;
            public event Action RangeEdited;
            private double duration = 1, inP, outP = 1, pos;
            private enum Drag { None, In, Out, Head }
            private Drag drag;
            private const int Pad = 8, Grab = 7;

            public Timeline()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
                Cursor = Cursors.Hand;
            }

            public double Duration { get { return duration; } set { duration = Math.Max(0.001, value); Invalidate(); } }
            public double In { get { return inP; } set { inP = Clamp(value); if (outP < inP) outP = inP; Invalidate(); } }
            public double Out { get { return outP; } set { outP = Clamp(value); if (inP > outP) inP = outP; Invalidate(); } }
            public double Position { get { return pos; } set { pos = Clamp(value); Invalidate(); } }

            private double Clamp(double v) { return v < 0 ? 0 : v > duration ? duration : v; }
            private float X(double t) { return Pad + (float)(t / duration) * Math.Max(1, Width - 2 * Pad); }
            private double T(int x) { return Clamp((x - Pad) / (double)Math.Max(1, Width - 2 * Pad) * duration); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
                int cy = Height / 2;
                var track = new RectangleF(Pad, cy - 5, Math.Max(1, Width - 2 * Pad), 10);
                using (var b = new SolidBrush(Theme.Border)) g.FillRectangle(b, track);
                float xi = X(inP), xo = X(outP), xp = X(pos);
                Color accent = Enabled ? Theme.Accent : Theme.Muted;
                using (var b = new SolidBrush(Color.FromArgb(150, accent))) g.FillRectangle(b, xi, track.Y, Math.Max(1, xo - xi), track.Height);
                using (var pen = new Pen(accent, 3))
                {
                    g.DrawLine(pen, xi, 3, xi, Height - 3); g.DrawLine(pen, xo, 3, xo, Height - 3);
                }
                using (var b = new SolidBrush(accent))
                {
                    g.FillPolygon(b, new[] { new PointF(xi, 3), new PointF(xi + 7, 3), new PointF(xi, 10) });
                    g.FillPolygon(b, new[] { new PointF(xo, 3), new PointF(xo - 7, 3), new PointF(xo, 10) });
                }
                Color head = Theme.IsDark ? Color.White : Color.Black;
                using (var pen = new Pen(head, 2)) g.DrawLine(pen, xp, 0, xp, Height);
                using (var b = new SolidBrush(head)) g.FillEllipse(b, xp - 5, cy - 5, 10, 10);
                if (Focused) ControlPaint.DrawFocusRectangle(g, new Rectangle(0, 0, Width, Height));
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                Focus();
                if (!Enabled || e.Button != MouseButtons.Left) return;
                float xi = X(inP), xo = X(outP);
                // When the handles overlap, pick the one on the side being dragged towards later; In wins by default.
                if (Math.Abs(e.X - xi) <= Grab && Math.Abs(e.X - xi) <= Math.Abs(e.X - xo)) drag = Drag.In;
                else if (Math.Abs(e.X - xo) <= Grab) drag = Drag.Out;
                else { drag = Drag.Head; Head(e.X); }
                Capture = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (drag == Drag.None)
                {
                    float xi = X(inP), xo = X(outP);
                    Cursor = Math.Abs(e.X - xi) <= Grab || Math.Abs(e.X - xo) <= Grab ? Cursors.SizeWE : Cursors.Hand;
                    return;
                }
                double t = T(e.X);
                if (drag == Drag.In) { inP = Math.Min(t, Math.Max(0, outP - Trim.MinLength)); pos = inP; Invalidate(); if (Seeking != null) Seeking(pos); if (RangeEdited != null) RangeEdited(); }
                else if (drag == Drag.Out) { outP = Math.Max(t, Math.Min(duration, inP + Trim.MinLength)); pos = outP; Invalidate(); if (Seeking != null) Seeking(pos); if (RangeEdited != null) RangeEdited(); }
                else Head(e.X);
            }

            protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = Drag.None; Capture = false; }

            private void Head(int x) { pos = T(x); Invalidate(); if (Seeking != null) Seeking(pos); }

            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        }
    }
}
