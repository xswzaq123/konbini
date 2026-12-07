using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Konbini.Video
{
    public class GifOptions
    {
        public bool WebP;
        public int MaxWidth = 480;      // 0 = original width (never enlarged)
        public int Fps = 15;
        public long TargetBytes;        // 0 = no limit
        public int WebPQuality = 75;
        public GifOptions Clone() { return (GifOptions)MemberwiseClone(); }
    }

    public class GifResult
    {
        public int Width, Height, Fps, Attempts;
        public long Bytes;
        public bool MissedTarget;
    }

    /// <summary>Turns part of a video into an animated GIF (two-pass palette, so colours look right) or an animated WebP.</summary>
    public static class Gif
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private const int MaxAttempts = 6, MinWidth = 120, MinFps = 6;

        /// <summary>Output width for a source width and a max width (0 = original), never enlarged, always even.</summary>
        public static int WidthFor(int srcW, int maxW)
        {
            int w = maxW > 0 ? Math.Min(maxW, srcW) : srcW;
            return Math.Max(2, w / 2 * 2);
        }

        /// <summary>
        /// Writes dst from [start, end) of src. With a size target, each try that comes out too big is redone smaller (frame rate first,
        /// then width, for WebP quality too) until it fits or can't usefully shrink further; the closest try is kept.
        /// progress gets 0-100 per try, on ffmpeg's output thread.
        /// </summary>
        public static GifResult Run(string src, string dst, double start, double end, GifOptions opt, ProbeInfo info, Action<int, int> progress, Func<bool> cancelled)
        {
            if (info.Duration > 0) end = Math.Min(end, info.Duration);
            start = Math.Max(0, start);
            double len = end - start;
            if (len < Trim.MinLength) throw new InvalidOperationException("The part to convert is too short. Set the Out point after the In point.");
            var o = opt.Clone();
            int srcW = Math.Max(2, info.DisplayWidth), srcH = Math.Max(2, info.DisplayHeight);
            int w = WidthFor(srcW, o.MaxWidth);
            int fps = Math.Max(1, Math.Min(o.Fps, info.Fps > 0 ? (int)Math.Ceiling(info.Fps) : o.Fps));
            int q = o.WebPQuality;
            string tmp = dst + ".try" + Path.GetExtension(dst);
            var result = new GifResult();
            try
            {
                for (int attempt = 1; ; attempt++)
                {
                    int a = attempt;
                    Encode(src, tmp, start, len, w, fps, q, o.WebP, pc => { if (progress != null) progress(a, pc); }, cancelled);
                    long size = new FileInfo(tmp).Length;
                    bool fits = o.TargetBytes <= 0 || size <= o.TargetBytes;
                    // Keep this try if it fits, or if nothing smaller has been kept yet.
                    if (fits || result.Bytes == 0 || size < result.Bytes)
                    {
                        if (File.Exists(dst)) File.Delete(dst);
                        File.Move(tmp, dst);
                        result.Bytes = size; result.Width = w; result.Height = EvenHeight(srcW, srcH, w); result.Fps = fps;
                    }
                    result.Attempts = attempt;
                    if (fits) { result.MissedTarget = false; return result; }
                    result.MissedTarget = true;
                    if (attempt >= MaxAttempts || (w <= MinWidth && fps <= MinFps && (!o.WebP || q <= 30))) return result;

                    // Shrink for the next try. File size scales roughly with width² × fps.
                    double ratio = o.TargetBytes / (double)size * 0.92;
                    if (fps > 10 && ratio < 0.9) { fps = Math.Max(10, (int)(fps * Math.Max(0.6, ratio))); ratio /= Math.Max(0.6, ratio); }
                    if (o.WebP && q > 40 && ratio < 0.95) { q = Math.Max(40, q - 15); ratio /= 0.8; }
                    if (ratio < 0.98) w = Math.Max(MinWidth, (int)(w * Math.Sqrt(Math.Min(0.95, ratio))) / 2 * 2);
                    else if (fps > MinFps) fps = Math.Max(MinFps, fps - 2);
                }
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }

        private static int EvenHeight(int srcW, int srcH, int w) { return Math.Max(2, (int)Math.Round(srcH * (double)w / srcW / 2) * 2); }

        private static void Encode(string src, string dst, double start, double len, int w, int fps, int q, bool webp, Action<int> progress, Func<bool> cancelled)
        {
            var a = new List<string> { "-ss", start.ToString("0.###", Inv), "-t", len.ToString("0.###", Inv), "-i", Path.GetFullPath(src), "-an", "-sn" };
            string scale = "fps=" + fps + ",scale=" + w + ":-2:flags=lanczos";
            if (webp)
            {
                a.AddRange(new[] { "-map", "0:v:0", "-vf", scale, "-c:v", "libwebp_anim", "-lossless", "0", "-q:v", q.ToString(Inv), "-preset", "picture",
                    "-compression_level", "5", "-loop", "0", "-f", "webp", "-y", dst });
            }
            else
            {
                // One pass builds the palette from the clip, the second maps every frame to it. diff mode keeps unchanged areas static, which
                // makes files smaller; sierra2_4a dithering looks good without much noise.
                a.AddRange(new[] { "-filter_complex", "[0:v:0]" + scale + ",split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=sierra2_4a:diff_mode=rectangle",
                    "-loop", "0", "-f", "gif", "-y", dst });
            }
            Ffmpeg.Run(a, len, progress, cancelled);
            if (!File.Exists(dst) || new FileInfo(dst).Length == 0) throw new InvalidOperationException("ffmpeg didn't write the animation.");
        }
    }
}
