using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Konbini.Conversion;
using Konbini.Video;

namespace Konbini
{
    public class VideoToGifTool : ITool
    {
        public string Name { get { return "Video to GIF"; } }
        public string Category { get { return "Video"; } }
        public string Description { get { return "Turn a part of a video into a looping GIF or animated WebP — pick the moment in the preview, choose a size, and optionally keep it under a file-size limit."; } }

        private static readonly int[] Widths = { 320, 480, 640, 800, 0 };
        private static readonly int[] FpsList = { 10, 12, 15, 20, 25 };
        private static readonly long[] Targets = { 0, 25L << 20, 10L << 20, 8L << 20, 5L << 20, 2L << 20 };
        // A new video starts with its first few seconds selected: GIFs are short, and a whole video would make a huge file.
        private const double DefaultLength = 5, LongWarning = 20;

        public Control CreateView()
        {
            var opts = new TableLayoutPanel { AutoSize = true, ColumnCount = 4 };
            Func<int, ComboBox> combo = w => new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = w };
            var format = combo(190); format.Items.AddRange(new object[] { "GIF (plays everywhere)", "WebP (smaller, sharper)" });
            var width = combo(150); width.Items.AddRange(new object[] { "320 px wide", "480 px wide", "640 px wide", "800 px wide", "Original size" });
            var fps = combo(90); fps.Items.AddRange(new object[] { "10 fps", "12 fps", "15 fps", "20 fps", "25 fps" });
            var target = combo(150); target.Items.AddRange(new object[] { "No limit", "Under 25 MB", "Under 10 MB", "Under 8 MB (Discord)", "Under 5 MB", "Under 2 MB" });
            format.SelectedIndex = 0; width.SelectedIndex = 1; fps.SelectedIndex = 2; target.SelectedIndex = 0;
            var hint = Theme.MutedLabel(""); hint.MaximumSize = new Size(320, 0);

            opts.Controls.Add(Ui.L("Format:"), 0, 0); opts.Controls.Add(format, 1, 0);
            opts.Controls.Add(Ui.L("Size:"), 2, 0); opts.Controls.Add(width, 3, 0);
            opts.Controls.Add(Ui.L("Frame rate:"), 0, 1); opts.Controls.Add(fps, 1, 1);
            opts.Controls.Add(Ui.L("File size:"), 2, 1); opts.Controls.Add(target, 3, 1);
            opts.Controls.Add(hint, 0, 2); opts.SetColumnSpan(hint, 4);

            var panel = new BatchImagePanel("Make GIFs", opts) { Suffix = "", WarnOnEmptySuffix = false, MaxWorkers = 1 };
            panel.Noun = "video"; panel.DetailsHeader = "Details";
            panel.AutoSuffix = () => "";

            var infos = new ConcurrentDictionary<string, ProbeInfo>(StringComparer.OrdinalIgnoreCase);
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

            Func<GifOptions> read = () => new GifOptions
            {
                WebP = format.SelectedIndex == 1,
                MaxWidth = Widths[Math.Max(0, width.SelectedIndex)],
                Fps = FpsList[Math.Max(0, fps.SelectedIndex)],
                TargetBytes = Targets[Math.Max(0, target.SelectedIndex)],
            };
            Action<string> showRange = p =>
            {
                double[] r; if (!ranges.TryGetValue(p, out r)) return;
                double len = r[1] - r[0];
                panel.ReportProgress(p, Trim.Format(r[0]) + " – " + Trim.Format(r[1]) + " (" + Trim.Format(len) + ")" + (len > LongWarning ? " · long clip, big file" : ""));
            };
            var editor = TrimEditor.Attach(panel, infos, ranges, i => new[] { 0.0, i.Duration > DefaultLength * 1.6 ? DefaultLength : i.Duration }, showRange);

            Action syncHint = () =>
            {
                var o = read();
                hint.Text = (o.WebP ? "WebP is about a third of a GIF's size and keeps full colour; it plays in browsers, Discord, WhatsApp and most apps."
                                    : "GIFs play everywhere but use only 256 colours, so keep them short and small.")
                    + (o.TargetBytes > 0 ? " If a clip comes out too big, it's redone smaller automatically." : "");
            };
            foreach (var c in new[] { format, width, fps, target }) c.SelectedIndexChanged += delegate { syncHint(); };
            syncHint();

            GifOptions snap = null;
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
                if (!info.HasVideo) throw new InvalidOperationException("This file has no video in it.");
                double[] r;
                if (!ranges.TryGetValue(src, out r)) r = new[] { 0.0, info.Duration > DefaultLength * 1.6 ? DefaultLength : info.Duration };
                string outPath = panel.ReservePath(baseOut + (o.WebP ? ".webp" : ".gif"));
                panel.ReportProgress(src, "Making " + (o.WebP ? "WebP" : "GIF") + "…");
                var res = Gif.Run(src, outPath, r[0], r[1], o, info,
                    (attempt, pc) => panel.ReportProgress(src, (attempt > 1 ? "Too big, retrying smaller (try " + attempt + ") " : "Making " + (o.WebP ? "WebP " : "GIF ")) + pc + "%"),
                    () => panel.CancelRequested);
                string s = "Done · " + res.Width + "×" + res.Height + " · " + res.Fps + " fps · " + Trim.Format(r[1] - r[0]) + " · " + ImageUtil.FormatBytes(res.Bytes);
                if (res.MissedTarget) s += " · ⚠ couldn't get under " + ImageUtil.FormatBytes(o.TargetBytes) + ", choose a shorter part";
                else if (res.Attempts > 1) s += " (made smaller to fit)";
                return s;
            };
            return panel;
        }
    }
}
