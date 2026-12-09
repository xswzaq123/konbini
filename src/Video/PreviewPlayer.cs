using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Konbini.Video
{
    /// <summary>
    /// A small video preview player built only from what Konbini already has: ffmpeg decodes scaled-down BGRA frames and 16-bit PCM
    /// to pipes, and the sound plays through Windows' own waveOut API (winmm), whose play position is the clock the frames follow.
    /// Videos without sound (or PCs without an audio device) are timed with a stopwatch instead.
    /// Frame and Ended are raised on worker threads.
    /// </summary>
    public sealed class PreviewPlayer : IDisposable
    {
        public const int MaxW = 960, MaxH = 540;
        private const int Rate = 48000, BytesPerSec = Rate * 4;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private readonly string path;
        private readonly ProbeInfo info;
        public readonly int FrameWidth, FrameHeight;
        public readonly double Fps;          // preview frame rate (source rate, at most 30)

        /// <summary>A decoded frame (FrameWidth × FrameHeight BGRA) and its time in seconds. The buffer is reused: copy it.</summary>
        public event Action<byte[], double> Frame;
        /// <summary>Playback reached the stop time or the end of the video (not raised by Stop()).</summary>
        public event Action Ended;

        private readonly object gate = new object();
        private Thread videoThread, audioThread;
        private Ffmpeg.Pipe videoPipe, audioPipe;
        private WaveOut wave;
        private volatile bool stopping;
        private double from, until;
        private volatile bool audioDrained;
        private double drainClock;
        private readonly Stopwatch clockSw = new Stopwatch(), drainSw = new Stopwatch();
        private double position;

        public bool Playing { get; private set; }
        public double Position { get { return position; } }

        public PreviewPlayer(string path, ProbeInfo info)
        {
            this.path = Path.GetFullPath(path); this.info = info;
            int w = Math.Max(2, info.DisplayWidth), h = Math.Max(2, info.DisplayHeight);
            double k = Math.Min(1.0, Math.Min(MaxW / (double)w, MaxH / (double)h));
            FrameWidth = Math.Max(2, (int)(w * k) / 2 * 2); FrameHeight = Math.Max(2, (int)(h * k) / 2 * 2);
            Fps = info.Fps > 0 ? Math.Min(30, info.Fps) : 30;
            frameWorker = new Thread(FrameLoop) { IsBackground = true, Name = "Konbini preview frame" };
            frameWorker.Start();
        }

        private string Scale { get { return "scale=" + FrameWidth + ":" + FrameHeight; } }

        /// <summary>One frame at t as w×h BGRA bytes (upright), or null if it can't be read.</summary>
        public static byte[] DecodeFrame(string path, double t, int w, int h)
        {
            var buf = new byte[w * h * 4];
            var args = new List<string> { "-ss", Math.Max(0, t).ToString("0.###", Inv), "-i", Path.GetFullPath(path), "-map", "0:v:0", "-frames:v", "1",
                "-vf", "scale=" + w + ":" + h, "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" };
            using (var p = Ffmpeg.StartPipe(args, false, true))
                return ReadFull(p.Output, buf) ? buf : null;
        }

        // ---- single frames for scrubbing: the newest request wins ----
        private readonly Thread frameWorker;
        private readonly AutoResetEvent frameWake = new AutoResetEvent(false);
        private double pendingFrame = -1;
        private volatile bool disposed;

        /// <summary>Decodes and shows the frame at t (asynchronously; while scrubbing only the latest request is decoded).</summary>
        public void ShowFrameAt(double t)
        {
            lock (gate) pendingFrame = Math.Max(0, t);
            frameWake.Set();
        }

        private void FrameLoop()
        {
            var buf = new byte[FrameWidth * FrameHeight * 4];
            while (!disposed)
            {
                frameWake.WaitOne();
                double t;
                lock (gate) { t = pendingFrame; pendingFrame = -1; }
                if (disposed) break;
                if (t < 0) continue;
                try
                {
                    // Near the very end there may be no frame at t; step back a little so the last frame still shows.
                    double at = info.Duration > 0 ? Math.Min(t, Math.Max(0, info.Duration - 0.05)) : t;
                    var args = new List<string> { "-ss", at.ToString("0.###", Inv), "-i", path, "-map", "0:v:0", "-frames:v", "1",
                        "-vf", Scale, "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" };
                    using (var p = Ffmpeg.StartPipe(args, false, true))
                        if (ReadFull(p.Output, buf) && !Playing) { position = t; var f = Frame; if (f != null) f(buf, t); }
                }
                catch (Exception) { } // a frame that can't be decoded just isn't shown
            }
        }

        // ---- playback ----

        /// <summary>Plays from `start` until `stop` seconds (or the end of the video).</summary>
        public void Play(double start, double stop)
        {
            Stop();
            lock (gate)
            {
                stopping = false; audioDrained = false;
                from = Math.Max(0, start); until = stop > from ? stop : double.MaxValue;
                position = from;
                string ss = from.ToString("0.###", Inv);
                videoPipe = Ffmpeg.StartPipe(new List<string> { "-ss", ss, "-i", path, "-map", "0:v:0", "-an", "-sn",
                    "-vf", "fps=" + Fps.ToString("0.###", Inv) + "," + Scale, "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" }, false, true);
                if (info.HasAudio)
                {
                    try { wave = new WaveOut(Rate, 2); }
                    catch (Exception) { wave = null; }   // no audio device: play silently, timed by the stopwatch
                    if (wave != null)
                        audioPipe = Ffmpeg.StartPipe(new List<string> { "-ss", ss, "-i", path, "-map", "0:a:0", "-vn", "-sn",
                            "-f", "s16le", "-ac", "2", "-ar", Rate.ToString(Inv), "pipe:1" }, false, true);
                }
                clockSw.Restart();
                Playing = true;
                var vp = videoPipe; var ap = audioPipe; var wv = wave;
                videoThread = new Thread(() => VideoLoop(vp)) { IsBackground = true, Name = "Konbini preview video" };
                if (ap != null) { audioThread = new Thread(() => AudioLoop(ap, wv)) { IsBackground = true, Name = "Konbini preview audio" }; audioThread.Start(); }
                videoThread.Start();
            }
        }

        /// <summary>Pauses (stops decoding); Position keeps the last shown frame's time.</summary>
        public void Stop()
        {
            Thread vt, at;
            lock (gate)
            {
                if (!Playing && videoPipe == null) return;
                stopping = true; Playing = false;
                if (videoPipe != null) videoPipe.Kill();
                if (audioPipe != null) audioPipe.Kill();
                if (wave != null) wave.Abort();
                vt = videoThread; at = audioThread;
            }
            if (vt != null && vt != Thread.CurrentThread) vt.Join(3000);
            if (at != null && at != Thread.CurrentThread) at.Join(3000);
            lock (gate)
            {
                if (videoPipe != null) { videoPipe.Dispose(); videoPipe = null; }
                if (audioPipe != null) { audioPipe.Dispose(); audioPipe = null; }
                if (wave != null) { wave.Dispose(); wave = null; }
                videoThread = audioThread = null;
            }
        }

        // Seconds into the video that are being heard/seen now.
        private double Clock()
        {
            var w = wave;
            if (w != null && !audioDrained) return from + w.PlayedBytes / (double)BytesPerSec;
            if (w != null) return drainClock + drainSw.Elapsed.TotalSeconds;
            return from + clockSw.Elapsed.TotalSeconds;
        }

        private void VideoLoop(Ffmpeg.Pipe pipe)
        {
            var buf = new byte[FrameWidth * FrameHeight * 4];
            bool ended = false;
            try
            {
                var s = pipe.Output;
                for (long n = 0; !stopping; n++)
                {
                    if (!ReadFull(s, buf)) { ended = true; break; }
                    double t = from + n / Fps;
                    if (t >= until) { ended = true; break; }
                    while (!stopping && Clock() < t) Thread.Sleep(4);
                    if (stopping) break;
                    // Too late (more than a frame behind): skip showing it to catch up.
                    if (Clock() - t > 1.5 / Fps) continue;
                    position = t;
                    var f = Frame; if (f != null) f(buf, t);
                }
            }
            catch (Exception) { ended = !stopping; }
            if (ended && !stopping)
            {
                // Let the queued sound finish before reporting the end.
                var w = wave; if (w != null) w.Drain(() => stopping);
                Playing = false;
                Stop();   // release the pipes, sound device and ffmpeg lease now, not at the next Play/Dispose
                var e = Ended; if (e != null) e();
            }
        }

        private void AudioLoop(Ffmpeg.Pipe pipe, WaveOut w)
        {
            var buf = new byte[BytesPerSec / 10];
            long limit = until == double.MaxValue ? long.MaxValue : (long)((until - from) * BytesPerSec) / 4 * 4;
            long sent = 0;
            try
            {
                var s = pipe.Output;
                while (!stopping && sent < limit)
                {
                    int r = s.Read(buf, 0, (int)Math.Min(buf.Length, limit - sent));
                    if (r <= 0) break;
                    r = r / 4 * 4;
                    if (!w.Write(buf, r, () => stopping)) break;
                    sent += r;
                }
                if (!stopping) w.Drain(() => stopping);
            }
            catch (Exception) { }
            if (!stopping)
            {
                // The sound ended (shorter than the video): keep time with a stopwatch from here.
                drainClock = from + sent / (double)BytesPerSec; drainSw.Restart(); audioDrained = true;
            }
        }

        private static bool ReadFull(Stream s, byte[] b)
        {
            int got = 0;
            while (got < b.Length) { int r = s.Read(b, got, b.Length - got); if (r <= 0) return false; got += r; }
            return true;
        }

        public void Dispose()
        {
            if (disposed) return;
            Stop();
            disposed = true; frameWake.Set();
            frameWorker.Join(2000);
        }
    }

    /// <summary>Streams 16-bit PCM to the default sound device through winmm's waveOut (part of every Windows install).</summary>
    internal sealed class WaveOut : IDisposable
    {
        private const int Buffers = 6, WHDR_DONE = 1;
        private readonly int bufBytes;
        private IntPtr h;
        private readonly IntPtr[] hdrs = new IntPtr[Buffers], data = new IntPtr[Buffers];
        private readonly bool[] queued = new bool[Buffers];
        private static readonly int HdrSize = Marshal.SizeOf(typeof(WAVEHDR));
        private static readonly int FlagsOffset = (int)Marshal.OffsetOf(typeof(WAVEHDR), "dwFlags");
        private static readonly int LengthOffset = (int)Marshal.OffsetOf(typeof(WAVEHDR), "dwBufferLength");
        private volatile bool aborted;

        public WaveOut(int rate, int channels)
        {
            var fmt = new WAVEFORMATEX { wFormatTag = 1, nChannels = (ushort)channels, nSamplesPerSec = (uint)rate,
                wBitsPerSample = 16, nBlockAlign = (ushort)(channels * 2), nAvgBytesPerSec = (uint)(rate * channels * 2) };
            int err = waveOutOpen(out h, 0xFFFFFFFF, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
            if (err != 0) throw new InvalidOperationException("No sound device (waveOut error " + err + ").");
            bufBytes = rate * channels * 2 / 20;   // 50 ms per buffer, 300 ms queued at most
            for (int i = 0; i < Buffers; i++)
            {
                data[i] = Marshal.AllocHGlobal(bufBytes);
                hdrs[i] = Marshal.AllocHGlobal(HdrSize);
                var hd = new WAVEHDR { lpData = data[i], dwBufferLength = (uint)bufBytes };
                Marshal.StructureToPtr(hd, hdrs[i], false);
                waveOutPrepareHeader(h, hdrs[i], HdrSize);
            }
        }

        private bool Done(int i) { return !queued[i] || (Marshal.ReadInt32(hdrs[i], FlagsOffset) & WHDR_DONE) != 0; }

        /// <summary>Queues len bytes, waiting for free buffers. False if aborted.</summary>
        public bool Write(byte[] src, int len, Func<bool> stop)
        {
            int off = 0;
            while (off < len)
            {
                int i = -1;
                while (i < 0)
                {
                    if (aborted || stop()) return false;
                    for (int k = 0; k < Buffers; k++) if (Done(k)) { i = k; break; }
                    if (i < 0) Thread.Sleep(5);
                }
                int n = Math.Min(bufBytes, len - off);
                Marshal.Copy(src, off, data[i], n);
                waveOutUnprepareHeader(h, hdrs[i], HdrSize);
                Marshal.WriteInt32(hdrs[i], FlagsOffset, 0);
                Marshal.WriteInt32(hdrs[i], LengthOffset, n);
                waveOutPrepareHeader(h, hdrs[i], HdrSize);
                waveOutWrite(h, hdrs[i], HdrSize);
                queued[i] = true;
                off += n;
            }
            return true;
        }

        /// <summary>Waits until everything queued has been played.</summary>
        public void Drain(Func<bool> stop)
        {
            while (!aborted && !stop())
            {
                bool all = true;
                for (int k = 0; k < Buffers; k++) if (!Done(k)) { all = false; break; }
                if (all) return;
                Thread.Sleep(5);
            }
        }

        /// <summary>Bytes heard so far.</summary>
        public long PlayedBytes
        {
            get
            {
                var t = new MMTIME { wType = 4 }; // TIME_BYTES
                if (aborted || waveOutGetPosition(h, ref t, Marshal.SizeOf(typeof(MMTIME))) != 0) return 0;
                return t.u;
            }
        }

        public void Abort() { aborted = true; try { waveOutReset(h); } catch { } }

        public void Dispose()
        {
            if (h == IntPtr.Zero) return;
            aborted = true;
            waveOutReset(h);
            for (int i = 0; i < Buffers; i++)
            {
                waveOutUnprepareHeader(h, hdrs[i], HdrSize);
                Marshal.FreeHGlobal(hdrs[i]); Marshal.FreeHGlobal(data[i]);
            }
            waveOutClose(h); h = IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        struct WAVEFORMATEX { public ushort wFormatTag, nChannels; public uint nSamplesPerSec, nAvgBytesPerSec; public ushort nBlockAlign, wBitsPerSample, cbSize; }
        [StructLayout(LayoutKind.Sequential)]
        struct WAVEHDR { public IntPtr lpData; public uint dwBufferLength, dwBytesRecorded; public IntPtr dwUser; public uint dwFlags, dwLoops; public IntPtr lpNext, reserved; }
        [StructLayout(LayoutKind.Sequential)]
        struct MMTIME { public uint wType; public uint u; public uint pad; }

        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, uint dev, ref WAVEFORMATEX fmt, IntPtr cb, IntPtr inst, uint flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutGetPosition(IntPtr h, ref MMTIME t, int size);
    }
}
