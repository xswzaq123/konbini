using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Threading;
using Konbini.Upscale;

namespace Konbini.Video
{
    public class UpscaleOptions
    {
        public bool Ai = true;
        public int Scale = 2;
        public VCodec Codec = VCodec.H264;
        public int Crf = 18;
        public UpscaleOptions Clone() { return (UpscaleOptions)MemberwiseClone(); }
    }

    public class UpscaleProgress
    {
        public long Done, Total;
        public double Fps, SecondsLeft;
    }

    /// <summary>
    /// Video upscaling. AI mode streams frames: ffmpeg decodes raw BGRA to a pipe → Real-ESRGAN upscales each frame (AiUpscaler.UpscaleFrame)
    /// → raw frames are piped into a second ffmpeg that encodes the MP4 and copies the source's audio. Decode, upscale and encode run on
    /// three threads joined by small bounded queues, so memory stays flat and nothing is written to disk except the output.
    /// Fast mode is a single ffmpeg Lanczos resize.
    /// </summary>
    public static class VideoUpscale
    {
        public const int MaxLong = 3840, MaxShort = 2160;   // never past 4K, in either orientation
        private const int QueueFrames = 3;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>The largest scale ≤ want that keeps the output within 4K, or 0 if even 2× wouldn't fit.</summary>
        public static int FitScale(int w, int h, int want)
        {
            for (int s = want; s >= 2; s--)
                if (Math.Max(w, h) * s <= MaxLong && Math.Min(w, h) * s <= MaxShort) return s;
            return 0;
        }

        public static double Fps(ProbeInfo i) { return i.Fps > 0 && i.Fps <= 240 ? i.Fps : 30; }
        public static long FrameCount(ProbeInfo i) { return Math.Max(1, (long)Math.Round(i.Duration * Fps(i))); }

        /// <summary>Upscales src into dst (an .mp4). Returns the scale actually used. Throws OperationCanceledException on cancel.</summary>
        public static int Run(string src, string dst, UpscaleOptions o, ProbeInfo info, Action<UpscaleProgress> progress, Func<bool> cancelled)
        {
            if (!info.HasVideo) throw new InvalidOperationException("This file has no video in it.");
            int w = info.DisplayWidth, h = info.DisplayHeight;
            int s = FitScale(w, h, o.Scale);
            if (s == 0) throw new InvalidOperationException("This video is already " + w + "×" + h + ". Doubling it would go past 4K, so there's nothing to upscale.");
            CheckDisk(dst);
            src = Path.GetFullPath(src);
            if (o.Ai) RunAi(src, dst, o, info, w, h, s, progress, cancelled);
            else RunFast(src, dst, o, info, w * s, h * s, progress, cancelled);
            return s;
        }

        private static void CheckDisk(string dst)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(dst));
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return;
                if (new DriveInfo(root).AvailableFreeSpace < 1L << 30)
                    throw new InvalidOperationException("There isn't enough free disk space. Free up at least 1 GB on the drive you're saving to and try again.");
            }
            catch (InvalidOperationException) { throw; }
            catch (Exception) { } // unknown drive type: let ffmpeg report a full disk if it happens
        }

        // Output settings shared by both modes. Input 0 is the video; audioInput is the input holding the source's audio.
        private static void AddEncode(List<string> a, UpscaleOptions o, ProbeInfo info, int audioInput, string vf, string dst)
        {
            a.AddRange(new[] { "-map", "0:v:0" });
            if (info.HasAudio) a.AddRange(new[] { "-map", audioInput + ":a:0?" });
            // yuv420p needs even sizes; this only trims a pixel when the source had an odd size.
            a.AddRange(new[] { "-vf", (vf != null ? vf + "," : "") + "crop=trunc(iw/2)*2:trunc(ih/2)*2" });
            bool h265 = o.Codec == VCodec.H265;
            a.AddRange(new[] { "-c:v", h265 ? "libx265" : "libx264", "-crf", o.Crf.ToString(Inv), "-preset", "medium", "-pix_fmt", "yuv420p" });
            if (h265) a.AddRange(new[] { "-tag:v", "hvc1", "-x265-params", "log-level=error" });
            if (info.HasAudio)
            {
                if (info.AudioCodec == "aac" || info.AudioCodec == "mp3") a.AddRange(new[] { "-c:a", "copy" });
                else a.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" });
            }
            a.AddRange(new[] { "-movflags", "+faststart", "-y", dst });
        }

        private static void RunFast(string src, string dst, UpscaleOptions o, ProbeInfo info, int ow, int oh, Action<UpscaleProgress> progress, Func<bool> cancelled)
        {
            var a = new List<string> { "-i", src };
            AddEncode(a, o, info, 0, "scale=" + ow + ":" + oh + ":flags=lanczos", dst);
            long total = FrameCount(info);
            var sw = Stopwatch.StartNew();
            Ffmpeg.Run(a, info.Duration, pc =>
            {
                if (progress == null) return;
                long done = total * pc / 100; double t = sw.Elapsed.TotalSeconds;
                progress(new UpscaleProgress { Done = done, Total = total, Fps = t > 0 ? done / t : 0, SecondsLeft = pc > 0 ? t * (100 - pc) / pc : 0 });
            }, cancelled);
        }

        private static void RunAi(string src, string dst, UpscaleOptions o, ProbeInfo info, int w, int h, int s, Action<UpscaleProgress> progress, Func<bool> cancelled)
        {
            if (!AiUpscaler.Available) throw new InvalidOperationException(AiUpscaler.Error ?? "Windows ML couldn't load the AI model.");
            int ow = w * s, oh = h * s, inBytes = w * h * 4, outBytes = ow * oh * 4;
            string fps = Fps(info).ToString("0.###", Inv);

            // ffmpeg rotates the frames upright while decoding, so the pipe carries DisplayWidth × DisplayHeight frames.
            // The fps filter makes the frame rate constant, so frame n of the output lands at n / fps like in the source.
            var dec = new List<string> { "-i", src, "-map", "0:v:0", "-an", "-sn", "-dn", "-vf", "fps=" + fps,
                "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" };
            var enc = new List<string> { "-f", "rawvideo", "-pix_fmt", "bgra", "-s", ow + "x" + oh, "-framerate", fps, "-i", "pipe:0", "-i", src };
            AddEncode(enc, o, info, 1, null, dst);

            var inQ = new BlockingCollection<byte[]>(QueueFrames);
            var outQ = new BlockingCollection<byte[]>(QueueFrames);
            var freeIn = new ConcurrentBag<byte[]>();
            var freeOut = new ConcurrentBag<byte[]>();
            var cts = new CancellationTokenSource();
            Exception fail = null;
            Action<Exception> setFail = ex => { Interlocked.CompareExchange(ref fail, ex, null); try { cts.Cancel(); } catch (ObjectDisposedException) { } };
            Func<bool> stop = () => cts.IsCancellationRequested || (cancelled != null && cancelled());

            try
            {
            using (var decoder = Ffmpeg.StartPipe(dec, false, true))
            using (var encoder = Ffmpeg.StartPipe(enc, true, false))
            {
                var reader = new Thread(() =>
                {
                    try
                    {
                        var stream = decoder.Output;
                        while (true)
                        {
                            byte[] b;
                            if (!freeIn.TryTake(out b)) b = new byte[inBytes];
                            if (!ReadFull(stream, b, inBytes)) break;
                            inQ.Add(b, cts.Token);
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { setFail(ex); }
                    finally { inQ.CompleteAdding(); }
                }) { IsBackground = true, Name = "Konbini video decode" };
                var writer = new Thread(() =>
                {
                    try
                    {
                        var stream = encoder.Input;
                        foreach (var b in outQ.GetConsumingEnumerable(cts.Token)) { stream.Write(b, 0, outBytes); freeOut.Add(b); }
                        stream.Close();   // end of input: the encoder finishes the file
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { setFail(ex); }
                }) { IsBackground = true, Name = "Konbini video encode" };
                reader.Start(); writer.Start();

                long done = 0, total = FrameCount(info);
                var sw = Stopwatch.StartNew(); long lastReport = -1000;
                try
                {
                    foreach (var frame in inQ.GetConsumingEnumerable(cts.Token))
                    {
                        if (cancelled != null && cancelled()) throw new OperationCanceledException();
                        byte[] up;
                        if (!freeOut.TryTake(out up)) up = new byte[outBytes];
                        AiUpscaler.UpscaleFrame(frame, w, h, s, up, stop);
                        freeIn.Add(frame);
                        outQ.Add(up, cts.Token);
                        done++;
                        if (progress != null && sw.ElapsedMilliseconds - lastReport >= 500)
                        {
                            lastReport = sw.ElapsedMilliseconds;
                            double rate = done / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                            if (done > total) total = done;
                            progress(new UpscaleProgress { Done = done, Total = total, Fps = rate, SecondsLeft = (total - done) / rate });
                        }
                    }
                    outQ.CompleteAdding();
                    writer.Join(); reader.Join();
                    if (fail != null) throw fail;
                    decoder.WaitOk("upscaled");
                    encoder.WaitOk("upscaled");
                    if (done == 0) throw new InvalidOperationException("No frames could be read from this video.");
                }
                catch (Exception ex)
                {
                    cts.Cancel();
                    decoder.Kill(); encoder.Kill();
                    reader.Join(5000); writer.Join(5000);
                    if (cancelled != null && cancelled()) throw new OperationCanceledException();
                    // A broken pipe usually means one of the ffmpeg processes failed: report its message instead.
                    if (encoder.ErrorText.Length > 0) throw new InvalidOperationException(Ffmpeg.Friendly(encoder.ErrorText, "upscaled"));
                    if (decoder.ErrorText.Length > 0) throw new InvalidOperationException(Ffmpeg.Friendly(decoder.ErrorText, "upscaled"));
                    if (ex is OperationCanceledException && fail != null) throw fail;
                    throw;
                }
            }
            }
            finally { inQ.Dispose(); outQ.Dispose(); cts.Dispose(); }
        }

        private static bool ReadFull(Stream s, byte[] b, int n)
        {
            int got = 0;
            while (got < n)
            {
                int r = s.Read(b, got, n - got);
                if (r <= 0) return false;   // end of stream (a partial last frame is dropped)
                got += r;
            }
            return true;
        }

        /// <summary>One frame from a third of the way in, plus its upscaled version, for a before/after preview.
        /// msPerTile is the measured AI time per model run (0 in Fast mode), used for time estimates.</summary>
        public static Bitmap[] Preview(string src, ProbeInfo info, UpscaleOptions o, out double msPerTile, out int scaleUsed)
        {
            msPerTile = 0;
            int w = info.DisplayWidth, h = info.DisplayHeight;
            scaleUsed = FitScale(w, h, o.Scale);
            if (scaleUsed == 0) throw new InvalidOperationException("This video is already " + w + "×" + h + ". Doubling it would go past 4K.");
            double at = info.Duration > 0 ? info.Duration / 3 : 0;
            var raw = new byte[w * h * 4];
            var args = new List<string> { "-ss", at.ToString("0.###", Inv), "-i", Path.GetFullPath(src), "-map", "0:v:0", "-frames:v", "1",
                "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" };
            using (var p = Ffmpeg.StartPipe(args, false, true))
            {
                if (!ReadFull(p.Output, raw, raw.Length))
                {
                    p.WaitOk("read");   // throws ffmpeg's reason if it failed
                    throw new InvalidOperationException("Couldn't read a frame from this video.");
                }
            }
            var before = ToBitmap(raw, w, h);
            try
            {
                int ow = w * scaleUsed, oh = h * scaleUsed;
                Bitmap after;
                if (o.Ai)
                {
                    if (!AiUpscaler.Available) throw new InvalidOperationException(AiUpscaler.Error ?? "Windows ML couldn't load the AI model.");
                    var up = new byte[ow * oh * 4];
                    var sw = Stopwatch.StartNew();
                    AiUpscaler.UpscaleFrame(raw, w, h, scaleUsed, up, null);
                    msPerTile = sw.Elapsed.TotalMilliseconds / AiUpscaler.TilesFor(w, h);
                    after = ToBitmap(up, ow, oh);
                }
                else after = Lanczos.Resize(before, ow, oh, true);
                return new[] { before, after };
            }
            catch { before.Dispose(); throw; }
        }

        private static Bitmap ToBitmap(byte[] bgra, int w, int h)
        {
            var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(bgra, y * w * 4, d.Scan0 + y * d.Stride, w * 4); }
            finally { b.UnlockBits(d); }
            return b;
        }

        /// <summary>Estimated AI time in seconds for one video, from a measured time per model run.</summary>
        public static double EstimateSeconds(ProbeInfo info, double msPerTile)
        {
            return FrameCount(info) * AiUpscaler.TilesFor(info.DisplayWidth, info.DisplayHeight) * msPerTile / 1000.0;
        }
    }
}
