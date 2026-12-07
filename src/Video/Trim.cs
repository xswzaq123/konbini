using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Konbini.Video
{
    /// <summary>Cuts the part of a video between In and Out.</summary>
    public static class Trim
    {
        public const double MinLength = 0.1;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        // Containers a stream copy can be written back into unchanged.
        private static readonly string[] CopyExts = { ".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi", ".ts", ".mts", ".m2ts", ".flv", ".3gp", ".wmv", ".mpg", ".mpeg" };

        /// <summary>Output extension: lossless keeps the source's container; precise always writes MP4.</summary>
        public static string ExtensionFor(string src, bool precise)
        {
            string ext = Path.GetExtension(src).ToLowerInvariant();
            return !precise && Array.IndexOf(CopyExts, ext) >= 0 ? ext : ".mp4";
        }

        /// <summary>
        /// Lossless: copies the streams without re-encoding (seconds, no quality loss); the cut starts at the keyframe at or before In,
        /// so it can begin slightly early. Precise: re-encodes (H.264 + AAC) so the cut lands exactly on In and Out.
        /// progress gets 0-100 on ffmpeg's output thread.
        /// </summary>
        public static void Run(string src, string dst, double start, double end, bool precise, ProbeInfo info, Action<int> progress, Func<bool> cancelled)
        {
            if (info.Duration > 0) end = Math.Min(end, info.Duration);
            start = Math.Max(0, start);
            double len = end - start;
            if (len < MinLength) throw new InvalidOperationException("The part to keep is too short. Set the Out point after the In point.");
            var a = new List<string> { "-ss", start.ToString("0.###", Inv), "-i", Path.GetFullPath(src), "-t", len.ToString("0.###", Inv) };
            string ext = Path.GetExtension(dst).ToLowerInvariant();
            if (precise)
            {
                a.AddRange(new[] { "-map", "0:v:0", "-map", "0:a:0?", "-c:v", "libx264", "-crf", "18", "-preset", "fast", "-pix_fmt", "yuv420p",
                    "-c:a", "aac", "-b:a", "192k" });
            }
            else
            {
                // All video/audio/subtitle streams, copied as they are.
                a.AddRange(new[] { "-map", "0:v?", "-map", "0:a?", "-map", "0:s?", "-c", "copy", "-avoid_negative_ts", "make_zero" });
                if (ext == ".mp4" || ext == ".m4v" || ext == ".mov") a.AddRange(new[] { "-c:s", "mov_text" });
            }
            if (ext == ".mp4" || ext == ".m4v" || ext == ".mov") a.AddRange(new[] { "-movflags", "+faststart" });
            a.AddRange(new[] { "-y", dst });
            Ffmpeg.Run(a, len, progress, cancelled);
            if (!File.Exists(dst) || new FileInfo(dst).Length == 0) throw new InvalidOperationException("ffmpeg didn't write the trimmed video.");
        }

        /// <summary>"1:02.5" style time with tenths (or hundredths when asked).</summary>
        public static string Format(double s, bool hundredths = false)
        {
            if (s < 0) s = 0;
            int h = (int)(s / 3600), m = (int)(s / 60) % 60;
            double sec = s - h * 3600 - m * 60;
            string fs = hundredths ? sec.ToString("00.00", Inv) : sec.ToString("00.0", Inv);
            if (fs.StartsWith("60")) fs = hundredths ? "59.99" : "59.9";
            return (h > 0 ? h + ":" + m.ToString("00") : m.ToString()) + ":" + fs;
        }
    }
}
