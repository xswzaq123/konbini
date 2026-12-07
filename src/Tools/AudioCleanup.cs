using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Konbini.Conversion;
using Konbini.Video;

namespace Konbini
{
    public class AudioCleanupTool : ITool
    {
        public string Name { get { return "Audio Cleanup"; } }
        public string Category { get { return "Audio"; } }
        public string Description { get { return "Fix the sound in recordings and videos: even loudness for YouTube or podcasts, less background noise, hum and rumble. Video is copied untouched."; } }

        private static readonly double[] Targets = { -14, -16, -23, 0 };
        private static readonly string[] PresetSlugs = { "voice", "video", "music", "" };

        private static bool IsMedia(string p)
        {
            try { var k = FileDetector.Detect(p); return k != null && (k.Category == Conversion.Category.Audio || k.Category == Conversion.Category.Video); }
            catch { return false; }
        }

        public Control CreateView()
        {
            Func<int, ComboBox> combo = w => new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = w };
            var preset = combo(220); preset.Items.AddRange(new object[] { "Voice / podcast", "Video with talking", "Music (level only)", "Custom" });
            var loud = combo(240); loud.Items.AddRange(new object[] { "YouTube & social (−14 LUFS)", "Podcast (−16 LUFS)", "Broadcast (−23 LUFS)", "Don't change the level" });
            var noise = combo(110); noise.Items.AddRange(new object[] { "Off", "Light", "Medium", "Strong" });
            var hum = combo(110); hum.Items.AddRange(new object[] { "Off", "50 Hz", "60 Hz" });
            var rumble = new CheckBox { Text = "Remove rumble", AutoSize = true };
            var clicks = new CheckBox { Text = "Remove clicks (slower)", AutoSize = true };
            var voice = new CheckBox { Text = "Voice polish", AutoSize = true };
            var checks = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = true };
            checks.Controls.AddRange(new Control[] { rumble, clicks, voice });
            var before = Theme.SecondaryButton("▶ Before");
            var after = Theme.SecondaryButton("▶ After");
            var stop = Theme.SecondaryButton("■ Stop");
            var previewRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = true };
            previewRow.Controls.AddRange(new Control[] { before, after, stop });
            var hint = Theme.MutedLabel("Plays 10 seconds of the selected file, so you can compare before running.");
            hint.MaximumSize = new Size(440, 0); hint.UseMnemonic = false;

            var noiseRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
            var humLabel = Ui.L("Hum:"); humLabel.Margin = new Padding(16, 7, 6, 0);
            noiseRow.Controls.AddRange(new Control[] { noise, humLabel, hum });
            var opts = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
            opts.Controls.Add(Ui.L("Preset:"), 0, 0); opts.Controls.Add(preset, 1, 0);
            opts.Controls.Add(Ui.L("Loudness:"), 0, 1); opts.Controls.Add(loud, 1, 1);
            opts.Controls.Add(Ui.L("Noise:"), 0, 2); opts.Controls.Add(noiseRow, 1, 2);
            opts.Controls.Add(checks, 1, 3);
            opts.Controls.Add(Ui.L("Preview:"), 0, 4); opts.Controls.Add(previewRow, 1, 4);
            opts.Controls.Add(hint, 1, 5);

            // Presets fill the controls; touching a control afterwards switches the preset to Custom.
            bool applying = false;
            Action<CleanupOptions> show = o =>
            {
                applying = true;
                rumble.Checked = o.Rumble; clicks.Checked = o.Clicks; voice.Checked = o.Voice;
                noise.SelectedIndex = o.Noise; hum.SelectedIndex = o.Hum == 50 ? 1 : o.Hum == 60 ? 2 : 0;
                int li = Array.IndexOf(Targets, o.Loudness); loud.SelectedIndex = li < 0 ? 0 : li;
                applying = false;
            };
            Func<CleanupOptions> read = () => new CleanupOptions
            {
                Rumble = rumble.Checked, Clicks = clicks.Checked, Voice = voice.Checked,
                Noise = Math.Max(0, noise.SelectedIndex), Hum = hum.SelectedIndex == 1 ? 50 : hum.SelectedIndex == 2 ? 60 : 0,
                Loudness = Targets[Math.Max(0, loud.SelectedIndex)]
            };
            preset.SelectedIndex = 1; show(CleanupOptions.Preset(1));
            preset.SelectedIndexChanged += delegate { if (!applying && preset.SelectedIndex < 3) show(CleanupOptions.Preset(preset.SelectedIndex)); };
            EventHandler custom = delegate { if (!applying && preset.SelectedIndex != 3) { applying = true; preset.SelectedIndex = 3; applying = false; } };
            foreach (var c in new[] { loud, noise, hum }) c.SelectedIndexChanged += custom;
            foreach (var c in new[] { rumble, clicks, voice }) c.CheckedChanged += custom;

            var panel = new BatchImagePanel("Clean up", opts) { Suffix = "_clean-video", MaxWorkers = 2, WarnOnEmptySuffix = false };
            panel.Noun = "file"; panel.DetailsHeader = "Details";
            panel.AutoSuffix = () => "_clean" + (preset.SelectedIndex >= 0 && PresetSlugs[preset.SelectedIndex].Length > 0 ? "-" + PresetSlugs[preset.SelectedIndex] : "");
            panel.Accept = IsMedia;
            var infos = new ConcurrentDictionary<string, ProbeInfo>(StringComparer.OrdinalIgnoreCase);
            panel.Describe = p =>
            {
                FileKind k = null; try { k = FileDetector.Detect(p); } catch { }
                string kind = k != null && k.Category == Conversion.Category.Video ? "Video" : "Audio";
                if (!Ffmpeg.Available) return kind;
                var info = Ffmpeg.Probe(p); infos[p] = info;
                return (info.HasVideo ? "Video" : "Audio") + " · " + Trim.Format(info.Duration) + (info.HasAudio ? "" : " · no sound");
            };
            panel.Thumbnail = (p, box) =>
            {
                ProbeInfo info;
                if (Ffmpeg.Available && infos.TryGetValue(p, out info) && info.HasVideo) return Ffmpeg.Frame(p, Math.Min(1.0, info.Duration / 3), box) ?? ImageUtil.IconThumb(p, box);
                return ImageUtil.IconThumb(p, box);
            };

            // ---- before/after preview ----
            int playId = 0;
            Action stopPlaying = () => { Interlocked.Increment(ref playId); };
            Action<bool> play = cleaned =>
            {
                if (panel.List.SelectedItems.Count == 0)
                {
                    if (panel.List.Items.Count == 0) { hint.Text = "Add a file first, then preview it."; return; }
                    panel.List.Items[0].Selected = true;
                }
                if (!Konbini.Deps.DepPrompt.Ensure(panel, Ffmpeg.Dep)) return;
                string path = (string)panel.List.SelectedItems[0].Tag;
                var o = read();
                int id = Interlocked.Increment(ref playId);
                hint.Text = "Preparing " + (cleaned ? "the cleaned" : "the original") + " sound…";
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    string msg = null;
                    try
                    {
                        ProbeInfo info;
                        if (!infos.TryGetValue(path, out info)) infos[path] = info = Ffmpeg.Probe(path);
                        if (!info.HasAudio) throw new InvalidDataException("This file has no sound.");
                        double start = info.Duration > 20 ? Math.Floor(info.Duration / 3) : 0, len = Math.Min(10, Math.Max(0.5, info.Duration - start));
                        byte[] pcm = AudioCleanup.PreviewPcm(path, start, len, o, cleaned);
                        if (id != playId) return;
                        string what = (cleaned ? "After" : "Before") + ": " + Trim.Format(start) + "–" + Trim.Format(start + len) + " of " + Path.GetFileName(path);
                        if (panel.IsHandleCreated) panel.BeginInvoke((Action)delegate { if (id == playId) hint.Text = "Playing. " + what; });
                        using (var w = new WaveOut(48000, 2))
                        {
                            Func<bool> stopNow = () => id != playId;
                            if (w.Write(pcm, pcm.Length, stopNow)) w.Drain(stopNow);
                            if (id != playId) w.Abort();
                        }
                        if (id == playId) msg = "Finished playing. " + what;
                    }
                    catch (Exception ex) { if (id == playId) msg = "Couldn't play the preview: " + BatchImagePanel.FriendlyError(ex); }
                    if (msg != null && panel.IsHandleCreated) panel.BeginInvoke((Action)delegate { if (id == playId) hint.Text = msg; });
                });
            };
            before.Click += delegate { play(false); };
            after.Click += delegate { play(true); };
            stop.Click += delegate { stopPlaying(); hint.Text = "Stopped."; };
            panel.HandleDestroyed += delegate { stopPlaying(); };
            panel.VisibleChanged += delegate { if (!panel.Visible) stopPlaying(); };

            CleanupOptions snap = null;
            panel.BeforeRun = delegate
            {
                if (!Konbini.Deps.DepPrompt.Ensure(panel, Ffmpeg.Dep)) throw new OperationCanceledException();
                stopPlaying();
                snap = read();
            };
            panel.Process = (src, baseOut) =>
            {
                var o = snap.Clone();
                ProbeInfo info;
                if (!infos.TryGetValue(src, out info)) infos[src] = info = Ffmpeg.Probe(src);
                string outPath = panel.ReservePath(baseOut + AudioCleanup.ExtensionFor(src, info));
                string tmp = Path.Combine(Path.GetDirectoryName(outPath), "." + Path.GetFileNameWithoutExtension(outPath) + ".konbini-" + Guid.NewGuid().ToString("N").Substring(0, 8) + Path.GetExtension(outPath));
                CleanupResult r;
                try
                {
                    panel.ReportProgress(src, "Cleaning…");
                    r = AudioCleanup.Run(src, tmp, o, info, pc => panel.ReportProgress(src, (o.Loudness < 0 && pc < 50 ? "Measuring " : "Cleaning ") + pc + "%"), () => panel.CancelRequested);
                    File.Move(tmp, outPath);
                }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                Func<double, string> lufs = v => v.ToString("0.0", CultureInfo.InvariantCulture).Replace("-", "−");
                string level = !double.IsNaN(r.Before) && !double.IsNaN(r.After) ? lufs(r.Before) + " → " + lufs(r.After) + " LUFS"
                             : !double.IsNaN(r.Before) ? "Too quiet to set the level (" + lufs(r.Before) + " LUFS)" : "Cleaned";
                return level + " · " + ImageUtil.FormatBytes(new FileInfo(outPath).Length);
            };
            return panel;
        }
    }
}
