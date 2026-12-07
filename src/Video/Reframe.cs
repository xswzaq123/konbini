using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using Konbini.BgRemove;

namespace Konbini.Video
{
    public enum ReframeFill { Crop, Blur, Bars }

    public class ReframeOptions
    {
        public int AspectW = 9, AspectH = 16;
        public int OutW = 1080, OutH = 1920;
        public ReframeFill Fill = ReframeFill.Crop;
        public ReframeOptions Clone() { return (ReframeOptions)MemberwiseClone(); }
    }

    /// <summary>Turns a video into another shape (9:16, 1:1, 4:5): crop a window you position, or fit it over a blurred copy or bars.</summary>
    public static class Reframe
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>
        /// The crop window (in source pixels, even sizes) for a target aspect, centred at (cx, cy) in 0..1 of the frame and kept inside it.
        /// A wide source is cropped left/right (cy is ignored); a tall one top/bottom (cx is ignored).
        /// </summary>
        public static Rectangle CropRect(int sw, int sh, int aw, int ah, double cx, double cy)
        {
            double target = aw / (double)ah;
            int cw, ch;
            if (sw / (double)sh > target) { ch = sh / 2 * 2; cw = Math.Max(2, (int)(sh * target) / 2 * 2); }
            else { cw = sw / 2 * 2; ch = Math.Max(2, (int)(sw / target) / 2 * 2); }
            int x = (int)Math.Round(cx * sw - cw / 2.0), y = (int)Math.Round(cy * sh - ch / 2.0);
            x = Math.Max(0, Math.Min(sw - cw, x)) / 2 * 2; y = Math.Max(0, Math.Min(sh - ch, y)) / 2 * 2;
            return new Rectangle(x, y, cw, ch);
        }

        /// <summary>The ffmpeg filter that produces an OutW×OutH frame.</summary>
        public static string Filter(ReframeOptions o, int sw, int sh, double cx, double cy)
        {
            int W = o.OutW, H = o.OutH;
            switch (o.Fill)
            {
                case ReframeFill.Crop:
                    var r = CropRect(sw, sh, o.AspectW, o.AspectH, cx, cy);
                    return "crop=" + r.Width + ":" + r.Height + ":" + r.X + ":" + r.Y + ",scale=" + W + ":" + H + ":flags=lanczos,setsar=1";
                case ReframeFill.Blur:
                    // The background is blurred at quarter size (much faster, and just as smooth once scaled back up) and slightly darkened.
                    int bw = W / 4 / 2 * 2, bh = H / 4 / 2 * 2;
                    return "split[a][b];[a]scale=" + bw + ":" + bh + ":force_original_aspect_ratio=increase,crop=" + bw + ":" + bh +
                           ",boxblur=12:2,eq=brightness=-0.06,scale=" + W + ":" + H + "[bg];[b]scale=" + W + ":" + H +
                           ":force_original_aspect_ratio=decrease:flags=lanczos[fg];[bg][fg]overlay=(W-w)/2:(H-h)/2,setsar=1";
                default:
                    return "scale=" + W + ":" + H + ":force_original_aspect_ratio=decrease:flags=lanczos,pad=" + W + ":" + H + ":(ow-iw)/2:(oh-ih)/2:black,setsar=1";
            }
        }

        /// <summary>Writes dst (MP4, H.264) from [start, end) of src. progress gets 0-100 on ffmpeg's output thread.</summary>
        public static void Run(string src, string dst, double start, double end, ReframeOptions o, double cx, double cy, ProbeInfo info, Action<int> progress, Func<bool> cancelled)
        {
            if (!info.HasVideo) throw new InvalidOperationException("This file has no video in it.");
            if (info.Duration > 0) end = Math.Min(end, info.Duration);
            start = Math.Max(0, start);
            double len = end - start;
            if (len < Trim.MinLength) throw new InvalidOperationException("The part to keep is too short. Set the Out point after the In point.");
            bool whole = start <= 0.001 && (info.Duration <= 0 || end >= info.Duration - 0.001);
            var a = new List<string>();
            if (!whole) a.AddRange(new[] { "-ss", start.ToString("0.###", Inv), "-t", len.ToString("0.###", Inv) });
            a.AddRange(new[] { "-i", Path.GetFullPath(src), "-filter_complex",
                "[0:v:0]" + Filter(o, info.DisplayWidth, info.DisplayHeight, cx, cy) + "[v]", "-map", "[v]" });
            if (info.HasAudio) a.AddRange(new[] { "-map", "0:a:0?" });
            a.AddRange(new[] { "-c:v", "libx264", "-crf", "20", "-preset", "medium", "-pix_fmt", "yuv420p" });
            if (info.HasAudio)
            {
                if (info.AudioCodec == "aac" || info.AudioCodec == "mp3") a.AddRange(new[] { "-c:a", "copy" });
                else a.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" });
            }
            a.AddRange(new[] { "-movflags", "+faststart", "-y", dst });
            Ffmpeg.Run(a, len, progress, cancelled);
            if (!File.Exists(dst) || new FileInfo(dst).Length == 0) throw new InvalidOperationException("ffmpeg didn't write the video.");
        }

        /// <summary>
        /// Where the main subject is, as (cx, cy) in 0..1: the embedded Lite background model finds the foreground in a few frames
        /// across [start, end], and the result is the centre of its weight. Returns null if nothing stands out.
        /// </summary>
        public static double[] FindSubject(string src, ProbeInfo info, double start, double end, Func<bool> cancelled)
        {
            int w = Math.Max(2, info.DisplayWidth), h = Math.Max(2, info.DisplayHeight);
            double k = Math.Min(1.0, 640.0 / Math.Max(w, h));
            int fw = Math.Max(2, (int)(w * k) / 2 * 2), fh = Math.Max(2, (int)(h * k) / 2 * 2);
            if (info.Duration > 0) end = Math.Min(end, info.Duration);
            double sx = 0, sy = 0, sum = 0;
            const int Samples = 3;
            for (int i = 0; i < Samples; i++)
            {
                if (cancelled != null && cancelled()) throw new OperationCanceledException();
                double t = start + (end - start) * (i + 0.5) / Samples;
                var px = PreviewPlayer.DecodeFrame(src, t, fw, fh);
                if (px == null) continue;
                using (var bmp = new Bitmap(fw, fh, PixelFormat.Format32bppArgb))
                {
                    var d = bmp.LockBits(new Rectangle(0, 0, fw, fh), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    try { for (int y = 0; y < fh; y++) System.Runtime.InteropServices.Marshal.Copy(px, y * fw * 4, d.Scan0 + y * d.Stride, fw * 4); }
                    finally { bmp.UnlockBits(d); }
                    var alpha = BackgroundRemover.Alpha(bmp, BgModels.Lite, BgPrecision.Automatic, false, cancelled, null);
                    for (int y = 0; y < fh; y++)
                        for (int x = 0; x < fw; x++)
                        {
                            // Only confident foreground counts, so faint background guesses don't pull the centre around.
                            float v = alpha[y * fw + x]; if (v < 0.5f) continue;
                            sx += v * (x + 0.5) / fw; sy += v * (y + 0.5) / fh; sum += v;
                        }
                }
            }
            if (sum < fw * fh * Samples * 0.002) return null;   // under 0.2% of the picture: no clear subject
            return new[] { sx / sum, sy / sum };
        }
    }
}
