using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Konbini.Video
{
    public class CleanupOptions
    {
        public bool Rumble = true;          // high-pass at 80 Hz
        public int Noise = 2;               // 0 off, 1 light, 2 medium, 3 strong
        public int Hum;                     // 0 off, 50 or 60 (Hz)
        public bool Clicks;                 // adeclick (slow)
        public bool Voice;                  // compressor, de-esser, presence EQ
        public double Loudness = -14;       // target LUFS; 0 = leave the level alone

        public CleanupOptions Clone() { return (CleanupOptions)MemberwiseClone(); }

        public static CleanupOptions Preset(int i)
        {
            switch (i)
            {
                case 0: return new CleanupOptions { Rumble = true, Noise = 2, Clicks = true, Voice = true, Loudness = -16 };   // voice / podcast
                case 1: return new CleanupOptions { Rumble = true, Noise = 2, Loudness = -14 };                              // video with talking
                default: return new CleanupOptions { Rumble = false, Noise = 0, Loudness = -14 };                            // music: level only
            }
        }
    }

    public class CleanupResult { public double Before = double.NaN, After = double.NaN; }

    /// <summary>Audio Cleanup: one ffmpeg filter chain (rumble, hum, clicks, noise, voice polish) followed by
    /// two-pass EBU R128 loudness normalisation. Pass 1 measures, pass 2 applies the measured values in linear mode,
    /// which sounds natural (single-pass loudnorm "pumps"). Video is copied untouched; only the sound is re-encoded.</summary>
    public static class AudioCleanup
    {
        public const double TruePeak = -1.5, Range = 11;

        /// <summary>The filters before loudness normalisation, or "" if none.</summary>
        public static string Chain(CleanupOptions o)
        {
            var f = new List<string>();
            if (o.Rumble) f.Add("highpass=f=80:poles=2");
            if (o.Hum == 50 || o.Hum == 60)
                for (int k = 1; k <= 4; k++) f.Add("bandreject=f=" + (o.Hum * k) + ":width_type=q:w=" + (k == 1 ? 18 : 12));
            if (o.Clicks) f.Add("adeclick");
            if (o.Noise > 0)
            {
                // tn=1 tracks the noise floor as it changes, so no manual noise sample is needed.
                int nr = o.Noise == 1 ? 8 : o.Noise == 2 ? 14 : 22;
                f.Add("afftdn=nr=" + nr + ":nf=-50:tn=1");
            }
            if (o.Voice)
            {
                f.Add("acompressor=threshold=-21dB:ratio=3:attack=8:release=150:makeup=2");
                f.Add("deesser=i=0.35");
                f.Add("equalizer=f=3200:t=q:w=1.2:g=2");
            }
            return string.Join(",", f);
        }

        private static string Join(string a, string b) { return a.Length == 0 ? b : b.Length == 0 ? a : a + "," + b; }
        private static string N(double v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }

        /// <summary>Output extension for a source: videos keep MP4/MOV/MKV/M4V, other videos become MKV (copying their
        /// picture into MP4 can fail); audio keeps WAV/FLAC/MP3/M4A, everything else becomes M4A.</summary>
        public static string ExtensionFor(string src, ProbeInfo info)
        {
            string ext = Path.GetExtension(src).ToLowerInvariant();
            if (info.HasVideo) return ext == ".mp4" || ext == ".mov" || ext == ".m4v" || ext == ".mkv" ? ext : ".mkv";
            return ext == ".wav" || ext == ".flac" || ext == ".mp3" || ext == ".m4a" ? ext : ".m4a";
        }

        private static List<string> Encode(string ext, bool video)
        {
            var a = new List<string>();
            if (video) a.AddRange(new[] { "-map", "0:v?", "-map", "0:a:0", "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-ar", "48000" });
            else
            {
                a.AddRange(new[] { "-map", "0:a:0", "-vn" });
                switch (ext)
                {
                    case ".wav": a.AddRange(new[] { "-c:a", "pcm_s16le", "-ar", "48000" }); break;
                    case ".flac": a.AddRange(new[] { "-c:a", "flac", "-ar", "48000" }); break;
                    case ".mp3": a.AddRange(new[] { "-c:a", "libmp3lame", "-q:a", "2", "-ar", "44100" }); break;
                    default: a.AddRange(new[] { "-c:a", "aac", "-b:a", "192k", "-ar", "48000" }); break;
                }
            }
            a.AddRange(new[] { "-map_metadata", "0" });
            if (ext == ".mp4" || ext == ".m4a" || ext == ".mov" || ext == ".m4v") a.AddRange(new[] { "-movflags", "+faststart" });
            return a;
        }

        /// <summary>Cleans src into dst (which must not exist). progress gets 0–99.</summary>
        public static CleanupResult Run(string src, string dst, CleanupOptions o, ProbeInfo info, Action<int> progress, Func<bool> cancelled)
        {
            if (!info.HasAudio) throw new InvalidDataException("This file has no sound to clean up.");
            var result = new CleanupResult();
            string chain = Chain(o);
            bool twoPass = o.Loudness < 0;
            double dur = Math.Max(0.1, info.Duration);
            string loud = null;
            if (twoPass)
            {
                // Pass 1: measure the loudness after the other filters.
                string log = Ffmpeg.RunCapture(new List<string> { "-i", src, "-map", "0:a:0", "-vn", "-af",
                    Join(chain, "loudnorm=I=" + N(o.Loudness) + ":TP=" + N(TruePeak) + ":LRA=" + N(Range) + ":print_format=json"), "-f", "null", "-" },
                    dur, pc => { if (progress != null) progress(pc / 2); }, cancelled);
                var m = Measured(log);
                if (m == null) throw new InvalidOperationException("Couldn't measure the loudness of this file.");
                result.Before = m["input_i"];
                // Near-silent audio (or silence) can't be normalised: leave its level alone.
                if (m["input_i"] > -70)
                    loud = "loudnorm=I=" + N(o.Loudness) + ":TP=" + N(TruePeak) + ":LRA=" + N(Range) +
                           ":measured_I=" + N(m["input_i"]) + ":measured_TP=" + N(m["input_tp"]) + ":measured_LRA=" + N(m["input_lra"]) +
                           ":measured_thresh=" + N(m["input_thresh"]) + ":offset=" + N(m["target_offset"]) + ":linear=true:print_format=json";
            }
            string filters = Join(chain, loud ?? "");
            if (filters.Length == 0) filters = "anull";
            string ext = Path.GetExtension(dst).ToLowerInvariant();
            var args = new List<string> { "-i", src, "-af", filters };
            args.AddRange(Encode(ext, info.HasVideo));
            args.AddRange(new[] { "-y", dst });
            string log2 = Ffmpeg.RunCapture(args, dur, pc => { if (progress != null) progress(twoPass ? 50 + pc / 2 : pc); }, cancelled);
            var m2 = Measured(log2);
            if (m2 != null) result.After = m2["output_i"];
            return result;
        }

        // loudnorm prints a JSON block at the end of the log.
        internal static Dictionary<string, double> Measured(string log)
        {
            int at = log.LastIndexOf("\"input_i\"", StringComparison.Ordinal);
            if (at < 0) return null;
            var d = new Dictionary<string, double>();
            foreach (Match mm in Regex.Matches(log.Substring(Math.Max(0, at - 5)), "\"(\\w+)\"\\s*:\\s*\"(-?inf|[-0-9.]+)\""))
            {
                string v = mm.Groups[2].Value;
                d[mm.Groups[1].Value] = v == "-inf" ? -99 : v == "inf" ? 99 : double.Parse(v, CultureInfo.InvariantCulture);
            }
            foreach (var k in new[] { "input_i", "input_tp", "input_lra", "input_thresh", "target_offset" }) if (!d.ContainsKey(k)) return null;
            if (!d.ContainsKey("output_i")) d["output_i"] = double.NaN;
            return d;
        }

        /// <summary>Decodes a short stretch to 16-bit 48 kHz stereo PCM for the before/after preview. cleaned = with
        /// the filters and a single-pass loudness approximation.</summary>
        public static byte[] PreviewPcm(string src, double start, double seconds, CleanupOptions o, bool cleaned)
        {
            string filters = "anull";
            if (cleaned)
            {
                filters = Chain(o);
                if (o.Loudness < 0) filters = Join(filters, "loudnorm=I=" + N(o.Loudness) + ":TP=" + N(TruePeak) + ":LRA=" + N(Range));
                if (filters.Length == 0) filters = "anull";
            }
            // A little extra before the start lets the filters settle; it's cut off again by atrim.
            double pre = Math.Min(start, 1.0);
            var args = new List<string> { "-ss", N(start - pre), "-t", N(seconds + pre), "-i", src, "-map", "0:a:0", "-vn",
                "-af", filters + ",aresample=48000,atrim=start=" + N(pre), "-ac", "2", "-f", "s16le", "-acodec", "pcm_s16le", "pipe:1" };
            using (var p = Ffmpeg.StartPipe(args, false, true))
            using (var ms = new MemoryStream())
            {
                p.Output.CopyTo(ms);
                p.WaitOk("previewed");
                return ms.ToArray();
            }
        }
    }
}
