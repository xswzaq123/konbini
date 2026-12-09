using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Konbini.Conversion;
using Konbini.Video;

namespace Konbini
{
    public class VerticalReframeTool : ITool
    {
        public string Name { get { return "Vertical Reframe"; } }
        public string Category { get { return "Video"; } }
        public string Description { get { return "Turn landscape videos into vertical 9:16 for Shorts, Reels and TikTok (or square / 4:5): drag the crop to follow the subject, or fit it over a blurred background."; } }

        private static readonly int[,] Shapes = { { 9, 16 }, { 1, 1 }, { 4, 5 }, { 16, 9 } };
        private static readonly string[] ShapeSlugs = { "9x16", "1x1", "4x5", "16x9" };

        public Control CreateView()
        {
            var opts = new TableLayoutPanel { AutoSize = true, ColumnCount = 4 };
            Func<int, ComboBox> combo = w => new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = w };
            var shape = combo(240); shape.Items.AddRange(new object[] { "9:16 vertical (Shorts, Reels, TikTok)", "1:1 square", "4:5 portrait (Instagram feed)", "16:9 landscape (YouTube)" });
            var fill = combo(240); fill.Items.AddRange(new object[] { "Crop (drag the frame in the preview)", "Fit on a blurred background", "Fit with black bars" });
            var res = combo(90); res.Items.AddRange(new object[] { "1080p", "720p" });
            shape.SelectedIndex = 0; fill.SelectedIndex = 0; res.SelectedIndex = 0;
            var find = Theme.SecondaryButton("Find subject");
            var centre = Theme.SecondaryButton("Centre");
            var cropRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
            cropRow.Controls.AddRange(new Control[] { find, centre });
            var hint = Theme.MutedLabel(""); hint.MaximumSize = new Size(360, 0);

            opts.Controls.Add(Ui.L("Shape:"), 0, 0); opts.Controls.Add(shape, 1, 0);
            opts.Controls.Add(Ui.L("Quality:"), 2, 0); opts.Controls.Add(res, 3, 0);
            opts.Controls.Add(Ui.L("Fill:"), 0, 1); opts.Controls.Add(fill, 1, 1);
            opts.Controls.Add(cropRow, 2, 1); opts.SetColumnSpan(cropRow, 2);
            opts.Controls.Add(hint, 0, 2); opts.SetColumnSpan(hint, 4);

            var panel = new BatchImagePanel("Reframe videos", opts) { Suffix = "_vertical", MaxWorkers = 1 };
            panel.Noun = "video"; panel.DetailsHeader = "Details";
            panel.AutoSuffix = () => "_" + ShapeSlugs[Math.Max(0, shape.SelectedIndex)] + (fill.SelectedIndex == 1 ? "-blur" : fill.SelectedIndex == 2 ? "-bars" : "");

            var infos = new ConcurrentDictionary<string, ProbeInfo>(StringComparer.OrdinalIgnoreCase);
            var ranges = new ConcurrentDictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
            var centres = new ConcurrentDictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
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

            Func<ReframeOptions> read = () =>
            {
                int si = Math.Max(0, shape.SelectedIndex), aw = Shapes[si, 0], ah = Shapes[si, 1];
                int shortSide = res.SelectedIndex == 1 ? 720 : 1080;
                int w = aw <= ah ? shortSide : shortSide * aw / ah, h = aw <= ah ? shortSide * ah / aw : shortSide;
                return new ReframeOptions { AspectW = aw, AspectH = ah, OutW = w / 2 * 2, OutH = h / 2 * 2,
                    Fill = fill.SelectedIndex == 1 ? ReframeFill.Blur : fill.SelectedIndex == 2 ? ReframeFill.Bars : ReframeFill.Crop };
            };
            Func<string, double[]> centreOf = p => { double[] c; return centres.TryGetValue(p, out c) ? c : new[] { 0.5, 0.5 }; };
            Action<string> showState = p =>
            {
                double[] r; ProbeInfo i;
                if (!ranges.TryGetValue(p, out r) || !infos.TryGetValue(p, out i)) return;
                bool whole = r[0] <= 0.001 && r[1] >= i.Duration - 0.001;
                string s = whole ? "Whole video" : Trim.Format(r[0]) + " – " + Trim.Format(r[1]);
                if (read().Fill == ReframeFill.Crop)
                {
                    var o = read(); var c = centreOf(p);
                    var rect = Reframe.CropRect(i.DisplayWidth, i.DisplayHeight, o.AspectW, o.AspectH, c[0], c[1]);
                    bool horizontal = rect.Height == i.DisplayHeight / 2 * 2 && rect.Width < i.DisplayWidth / 2 * 2;
                    int slack = horizontal ? i.DisplayWidth - rect.Width : i.DisplayHeight - rect.Height;
                    int at = horizontal ? rect.X : rect.Y;
                    s += slack <= 2 ? " · no crop needed" : " · crop " + (int)Math.Round(100.0 * at / slack) + "% from " + (horizontal ? "left" : "top");
                }
                panel.ReportProgress(p, s);
            };
            var editor = TrimEditor.Attach(panel, infos, ranges, i => new[] { 0.0, i.Duration }, showState);
            Action syncCrop = () =>
            {
                var o = read();
                editor.SetCropAspect(o.Fill == ReframeFill.Crop ? o.AspectW : 0, o.AspectH);
                if (editor.CurrentPath != null) { var c = centreOf(editor.CurrentPath); editor.SetCropCenter(c[0], c[1]); }
                find.Enabled = centre.Enabled = o.Fill == ReframeFill.Crop;
                hint.Text = o.Fill == ReframeFill.Crop ? "Drag the bright frame in the preview to choose what stays in the picture, or let Find subject place it. Each video keeps its own position."
                          : o.Fill == ReframeFill.Blur ? "The whole picture is kept, over a blurred, slightly darker copy that fills the empty space."
                          : "The whole picture is kept, with black bars filling the empty space.";
                foreach (var f in panel.Files) showState(f);
            };
            editor.Loaded += p => syncCrop();
            editor.CropChanged += (p, x, y) => { centres[p] = new[] { x, y }; showState(p); };
            foreach (var c in new[] { shape, fill }) c.SelectedIndexChanged += delegate { syncCrop(); };
            panel.ItemsChanged += delegate { foreach (var k in centres.Keys) if (Array.IndexOf(panel.Files, k) < 0) { double[] x; centres.TryRemove(k, out x); } };
            syncCrop();

            centre.Click += delegate
            {
                var p = editor.CurrentPath; if (p == null) return;
                centres[p] = new[] { 0.5, 0.5 }; editor.SetCropCenter(0.5, 0.5); showState(p);
            };
            find.Click += delegate
            {
                var p = editor.CurrentPath; ProbeInfo info;
                if (p == null || !infos.TryGetValue(p, out info)) return;
                double[] r; if (!ranges.TryGetValue(p, out r)) r = new[] { 0.0, info.Duration };
                find.Enabled = false; find.Text = "Finding…";
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    double[] c = null; string error = null;
                    try { c = Reframe.FindSubject(p, info, r[0], r[1], null); }
                    catch (Exception ex) { error = ex.Message; }
                    if (!panel.IsHandleCreated) return;
                    panel.BeginInvoke((Action)delegate
                    {
                        find.Text = "Find subject"; find.Enabled = read().Fill == ReframeFill.Crop;
                        if (error != null) { Theme.Message(panel.FindForm(), "Couldn't find the subject: " + error, "Vertical Reframe", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                        if (c == null) { Theme.Message(panel.FindForm(), "No clear subject was found, so the crop wasn't moved. Drag it in the preview instead.", "Vertical Reframe", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                        centres[p] = c;
                        if (p == editor.CurrentPath) editor.SetCropCenter(c[0], c[1]);
                        showState(p);
                    });
                });
            };

            ReframeOptions snap = null;
            panel.BeforeRun = delegate
            {
                if (!Konbini.Deps.DepPrompt.Ensure(panel, Ffmpeg.Dep)) throw new OperationCanceledException();
                editor.Pause();
                snap = read();
            };
            panel.Process = (src, baseOut) =>
            {
                var o = snap.Clone();
                ProbeInfo info;
                if (!infos.TryGetValue(src, out info)) infos[src] = info = Ffmpeg.Probe(src);
                double[] r; if (!ranges.TryGetValue(src, out r)) r = new[] { 0.0, info.Duration };
                var c = centreOf(src);
                string outPath = panel.ReservePath(baseOut + ".mp4");
                string tmp = Path.Combine(Path.GetDirectoryName(outPath), "." + Path.GetFileNameWithoutExtension(outPath) + ".konbini-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".mp4");
                try
                {
                    panel.ReportProgress(src, "Reframing…");
                    Reframe.Run(src, tmp, r[0], r[1], o, c[0], c[1], info, pc => panel.ReportProgress(src, "Reframing " + pc + "%"), () => panel.CancelRequested);
                    if (File.Exists(outPath)) File.Replace(tmp, outPath, null); else // overwrite only after the user confirmed; Replace keeps the original if it fails
                    File.Move(tmp, outPath);
                }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                return "Done · " + info.DisplayWidth + "×" + info.DisplayHeight + " → " + o.OutW + "×" + o.OutH + " · " + ImageUtil.FormatBytes(new FileInfo(outPath).Length);
            };
            return panel;
        }
    }
}
