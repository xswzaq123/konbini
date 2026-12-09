using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Konbini.Conversion;
using Konbini.Upscale;
using Konbini.Video;

namespace Konbini
{
    public class VideoUpscalerTool : ITool
    {
        public string Name { get { return "Video Upscaler"; } }
        public string Category { get { return "Video"; } }
        public string Description { get { return "Enlarge low-resolution videos 2×, 3× or 4× (up to 4K) with AI, or a fast classic mode. Saves as MP4 and keeps the sound."; } }

        /// <summary>Measured AI time per model run on this PC (from the last preview), for time estimates. 0 until measured.</summary>
        public static double MsPerTile;
        private const double WarnMinutes = 30;

        public Control CreateView()
        {
            var opts = new TableLayoutPanel { AutoSize = true, ColumnCount = 4 };
            Func<int, ComboBox> combo = w => new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = w };
            var mode = combo(170); mode.Items.AddRange(new object[] { "AI: best quality", "Fast (classic)" });
            var scale = combo(80); scale.Items.AddRange(new object[] { "2×", "3×", "4×" });
            var codec = combo(170); codec.Items.AddRange(new object[] { "H.264 (most compatible)", "H.265 (smaller files)" });
            var crf = Ui.Num(12, 30, 18, 60);
            var preview = Theme.SecondaryButton("Preview a frame…"); preview.Margin = new Padding(0, 6, 6, 0);
            var estimate = Theme.MutedLabel(""); estimate.MaximumSize = new Size(440, 0);

            // AI needs a graphics card to be practical; without one, start in Fast mode (the user can still pick AI).
            mode.SelectedIndex = WinMl.DedicatedVideoMemory > 0 ? 0 : 1;
            scale.SelectedIndex = 0; codec.SelectedIndex = 0;

            opts.Controls.Add(Ui.L("Mode:"), 0, 0); opts.Controls.Add(mode, 1, 0);
            opts.Controls.Add(Ui.L("Scale:"), 2, 0); opts.Controls.Add(scale, 3, 0);
            opts.Controls.Add(Ui.L("Codec:"), 0, 1); opts.Controls.Add(codec, 1, 1);
            opts.Controls.Add(Ui.L("Quality (CRF):"), 2, 1); opts.Controls.Add(crf, 3, 1);
            opts.Controls.Add(preview, 0, 2); opts.SetColumnSpan(preview, 2);
            opts.Controls.Add(estimate, 0, 3); opts.SetColumnSpan(estimate, 4);

            var panel = new BatchImagePanel("Upscale videos", opts) { Suffix = "_upscaled", MaxWorkers = 1 };
            panel.Noun = "video"; panel.DetailsHeader = "Details";
            // e.g. _upscaled-2x-ai, _upscaled-4x-fast
            panel.AutoSuffix = () => "_upscaled-" + (scale.SelectedIndex + 2) + "x-" + (mode.SelectedIndex == 0 ? "ai" : "fast");

            var infos = new System.Collections.Concurrent.ConcurrentDictionary<string, ProbeInfo>(StringComparer.OrdinalIgnoreCase);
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
                return info.DisplayWidth + " × " + info.DisplayHeight + " · " + VideoCompress.FormatDuration(info.Duration)
                    + " · " + VideoUpscale.FrameCount(info).ToString("N0") + " frames";
            };
            panel.Thumbnail = (p, box) =>
            {
                ProbeInfo info; infos.TryGetValue(p, out info);
                double at = info != null && info.Duration > 0 ? Math.Min(1.0, info.Duration / 3) : 0;
                return Ffmpeg.Frame(p, at, box) ?? ImageUtil.IconThumb(p, box);
            };

            Func<UpscaleOptions> read = () => new UpscaleOptions
            {
                Ai = mode.SelectedIndex == 0, Scale = scale.SelectedIndex + 2,
                Codec = codec.SelectedIndex == 1 ? VCodec.H265 : VCodec.H264, Crf = (int)crf.Value,
            };
            // Total AI time for the listed videos, or null if speed hasn't been measured yet.
            Func<double?> totalSeconds = () =>
            {
                if (MsPerTile <= 0) return null;
                double t = 0;
                foreach (var f in panel.Files) { ProbeInfo i; if (infos.TryGetValue(f, out i) && i.HasVideo) t += VideoUpscale.EstimateSeconds(i, MsPerTile); }
                return t;
            };
            Action updateEstimate = () =>
            {
                if (mode.SelectedIndex == 1) { estimate.Text = "Fast mode takes about as long as a normal re-encode and works on any PC."; return; }
                var t = totalSeconds();
                if (t == null) estimate.Text = "AI takes a while (often a second or more per frame). Preview a frame to see the result and how long it will take on this PC.";
                else if (t.Value <= 0) estimate.Text = "";
                else estimate.Text = "About " + VideoCompress.FormatDuration(Math.Max(60, t.Value)) + " for these videos on this PC" +
                    (t.Value > WarnMinutes * 60 ? ". Long clips are quicker in Fast mode." : ".");
            };
            mode.SelectedIndexChanged += delegate { updateEstimate(); };
            panel.ItemsChanged += delegate { updateEstimate(); };
            updateEstimate();

            preview.Click += delegate
            {
                var sel = panel.List.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag).FirstOrDefault() ?? panel.Files.FirstOrDefault();
                if (sel == null) { Theme.Message(panel.FindForm(), "Add a video first.", "Video Upscaler", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                if (!Konbini.Deps.DepPrompt.Ensure(panel, Ffmpeg.Dep)) return;
                var o = read();
                preview.Enabled = false; preview.Text = "Preparing preview…";
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Bitmap[] pics = null; string error = null; double ms = 0; int used = 0;
                    try
                    {
                        ProbeInfo info;
                        if (!infos.TryGetValue(sel, out info)) infos[sel] = info = Ffmpeg.Probe(sel);
                        pics = VideoUpscale.Preview(sel, info, o, out ms, out used);
                    }
                    catch (Exception ex) { error = ex.Message; }
                    if (!panel.IsHandleCreated) { if (pics != null) foreach (var b in pics) b.Dispose(); return; }
                    panel.BeginInvoke((Action)delegate
                    {
                        preview.Enabled = true; preview.Text = "Preview a frame…";
                        if (error != null) { Theme.Message(panel.FindForm(), error, "Video Upscaler", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                        if (ms > 0) { MsPerTile = ms; updateEstimate(); }
                        using (var f = new UpscalePreviewForm(pics[0], pics[1], Path.GetFileName(sel), used, o.Ai)) f.ShowDialog(panel.FindForm());
                    });
                });
            };

            UpscaleOptions snap = null;
            panel.BeforeRun = delegate
            {
                if (!Konbini.Deps.DepPrompt.Ensure(panel, Ffmpeg.Dep)) throw new OperationCanceledException();
                snap = read();
                var t = snap.Ai ? totalSeconds() : null;
                if (t != null && t.Value > WarnMinutes * 60 &&
                    Theme.Message(panel.FindForm(), "AI upscaling these videos will take about " + VideoCompress.FormatDuration(t.Value) +
                        " on this PC. Fast mode is much quicker.\n\nContinue with AI?", "Video Upscaler", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    throw new OperationCanceledException();
            };
            panel.Process = (src, baseOut) =>
            {
                var o = snap.Clone();
                ProbeInfo info;
                if (!infos.TryGetValue(src, out info)) infos[src] = info = Ffmpeg.Probe(src);
                string note = "";
                if (o.Ai && !AiUpscaler.Available) { o.Ai = false; note = " · AI unavailable, used Fast"; }
                string outPath = panel.ReservePath(baseOut + ".mp4");
                // Encode to a hidden temp file next to the output, then move it into place; a failed or cancelled run leaves nothing behind.
                string tmp = Path.Combine(Path.GetDirectoryName(outPath), "." + Path.GetFileNameWithoutExtension(outPath) + ".konbini-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".mp4");
                int used;
                panel.ReportProgress(src, o.Ai ? "Starting AI… (first frame takes a few seconds)" : "Starting…");
                try
                {
                    used = VideoUpscale.Run(src, tmp, o, info, pr => panel.ReportProgress(src,
                        "Frame " + pr.Done.ToString("N0") + " / " + pr.Total.ToString("N0") +
                        (pr.Fps > 0 ? " · " + (pr.Fps < 10 ? pr.Fps.ToString("0.0") : pr.Fps.ToString("0")) + " fps · " + VideoCompress.FormatDuration(Math.Max(1, pr.SecondsLeft)) + " left" : "")),
                        () => panel.CancelRequested);
                    if (File.Exists(outPath)) File.Replace(tmp, outPath, null); else // overwrite only after the user confirmed; Replace keeps the original if it fails
                    File.Move(tmp, outPath);
                }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                if (used < o.Scale) note += " · " + used + "× (kept within 4K)";
                int w = info.DisplayWidth, h = info.DisplayHeight;
                return "Done · " + w + "×" + h + " → " + (w * used / 2 * 2) + "×" + (h * used / 2 * 2) + " (" + ImageUtil.FormatBytes(new FileInfo(outPath).Length) + ")" + note;
            };
            return panel;
        }
    }

    /// <summary>Before/after comparison of one frame: drag the divider; "Actual pixels" shows 1:1 detail (drag elsewhere to pan).</summary>
    public class UpscalePreviewForm : ThemedForm
    {
        private readonly Bitmap before, after;
        private readonly CompareView view;

        public UpscalePreviewForm(Bitmap before, Bitmap after, string name, int scale, bool ai)
        {
            this.before = before; this.after = after;
            Text = "Preview · " + name;
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; MinimizeBox = false;
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            Size = new Size(Math.Min(1200, wa.Width * 9 / 10), Math.Min(800, wa.Height * 9 / 10));
            MinimumSize = new Size(480, 360);

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10, 8, 10, 4), WrapContents = true };
            var info = Theme.MutedLabel("Left: original (" + before.Width + "×" + before.Height + ", enlarged normally)   ·   Right: " +
                (ai ? "AI" : "Fast") + " " + scale + "× (" + after.Width + "×" + after.Height + ")");
            info.Margin = new Padding(0, 6, 16, 0);
            var actual = new CheckBox { Text = "Actual pixels", AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
            top.Controls.Add(info); top.Controls.Add(actual);
            view = new CompareView(before, after) { Dock = DockStyle.Fill };
            actual.CheckedChanged += delegate { view.ActualPixels = actual.Checked; };
            Controls.Add(view); Controls.Add(top);
            Theme.Apply(this);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { before.Dispose(); after.Dispose(); }
            base.Dispose(disposing);
        }

        private class CompareView : Control
        {
            private readonly Bitmap before, after;
            private float split = 0.5f;
            private bool actual, draggingSplit, panning;
            private PointF center = new PointF(0.5f, 0.5f);   // view centre in image fractions (Actual pixels mode)
            private Point last;

            public CompareView(Bitmap before, Bitmap after)
            {
                this.before = before; this.after = after;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.SizeWE;
            }

            public bool ActualPixels { set { actual = value; Invalidate(); } }

            // Where the after-image (output size) is drawn, in client coordinates.
            private RectangleF ImageRect()
            {
                float iw = after.Width, ih = after.Height;
                if (actual)
                    return new RectangleF(ClientSize.Width / 2f - center.X * iw, ClientSize.Height / 2f - center.Y * ih, iw, ih);
                float k = Math.Min(ClientSize.Width / iw, ClientSize.Height / ih);
                return new RectangleF((ClientSize.Width - iw * k) / 2, (ClientSize.Height - ih * k) / 2, iw * k, ih * k);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(BackColor);
                var r = ImageRect();
                float sx = r.X + r.Width * split;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                var state = g.Save();
                g.SetClip(new RectangleF(r.X, r.Y, sx - r.X, r.Height));
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(before, r);
                g.Restore(state);
                state = g.Save();
                g.SetClip(new RectangleF(sx, r.Y, r.Right - sx, r.Height));
                g.InterpolationMode = actual ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
                g.DrawImage(after, r);
                g.Restore(state);
                using (var pen = new Pen(Color.White, 2)) g.DrawLine(pen, sx, Math.Max(0, r.Y), sx, Math.Min(ClientSize.Height, r.Bottom));
                using (var f = new Font(Font.FontFamily, 9f))
                {
                    TextRenderer.DrawText(g, "Before", f, new Point((int)Math.Max(r.X, 0) + 8, (int)Math.Max(r.Y, 0) + 8), Color.White, Color.FromArgb(0, 0, 0));
                    var sz = TextRenderer.MeasureText("After", f);
                    TextRenderer.DrawText(g, "After", f, new Point((int)Math.Min(r.Right, ClientSize.Width) - sz.Width - 8, (int)Math.Max(r.Y, 0) + 8), Color.White, Color.FromArgb(0, 0, 0));
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                var r = ImageRect();
                float sx = r.X + r.Width * split;
                if (!actual || Math.Abs(e.X - sx) <= 10) { draggingSplit = true; MoveSplit(e.X); }
                else { panning = true; last = e.Location; Cursor = Cursors.SizeAll; }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (draggingSplit) MoveSplit(e.X);
                else if (panning)
                {
                    center = new PointF(Clamp(center.X - (e.X - last.X) / (float)after.Width), Clamp(center.Y - (e.Y - last.Y) / (float)after.Height));
                    last = e.Location; Invalidate();
                }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                draggingSplit = panning = false; Cursor = Cursors.SizeWE;
            }

            private void MoveSplit(int x)
            {
                var r = ImageRect();
                split = Clamp((x - r.X) / Math.Max(1f, r.Width));
                Invalidate();
            }

            private static float Clamp(float v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
        }
    }
}
