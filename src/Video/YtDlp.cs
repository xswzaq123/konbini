using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Konbini.Conversion;

namespace Konbini.Video
{
    public class YtQuality
    {
        public int Height;        // 0 = MP3 audio only
        public double Bytes;      // estimate, 0 when YouTube doesn't say
        public override string ToString()
        {
            string size = Bytes > 0 ? " · about " + ImageUtil.FormatBytes((long)Bytes) : "";
            return Height == 0 ? "MP3 audio only" + size : Height + "p MP4" + size;
        }
    }

    public class YtInfo
    {
        public string Id, Title, Channel, Duration;
        public List<YtQuality> Qualities = new List<YtQuality>();
    }

    /// <summary>Runs yt-dlp (a downloaded dependency) for one YouTube video. Only an 11-character video ID ever reaches the
    /// command line, after "--", so nothing the user types can become an option. Config files and plugins are ignored.</summary>
    public static class YtDlp
    {
        public static Konbini.Deps.Dependency Dep { get { return Konbini.Deps.Registry.YtDlp; } }

        static readonly Regex IdIn = new Regex(@"(?:youtu\.be/|[?&]v=|/shorts/|/embed/|/live/|/v/)([A-Za-z0-9_-]{11})(?![A-Za-z0-9_-])", RegexOptions.Compiled);
        static readonly Regex BareId = new Regex(@"^[A-Za-z0-9_-]{11}$", RegexOptions.Compiled);
        static readonly Regex Host = new Regex(@"^(?:https?://)?(?:(?:www|m|music)\.)?(?:youtube\.com|youtu\.be)/", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>The video ID in a YouTube link (or a bare ID), or null for anything else.</summary>
        public static string VideoId(string text)
        {
            text = (text ?? "").Trim();
            if (BareId.IsMatch(text)) return text;
            if (!Host.IsMatch(text)) return null;
            var m = IdIn.Match(text);
            return m.Success ? m.Groups[1].Value : null;
        }

        static string[] Base()
        {
            return new[] { "--ignore-config", "--no-plugin-dirs", "--no-cache-dir", "--no-playlist", "--no-warnings", "--encoding", "utf-8" };
        }

        public static YtInfo GetInfo(string id, Func<bool> cancelled)
        {
            var args = new List<string>(Base()) { "-J", "--", "https://www.youtube.com/watch?v=" + Check(id) };
            string json = Exec(args, null, cancelled);
            var v = Json.Parse(json) as Dictionary<string, object>;
            if (v == null) throw new InvalidDataException("yt-dlp returned no video details.");
            var info = new YtInfo { Id = id, Title = Str(v, "title"), Channel = Str(v, "uploader"), Duration = Str(v, "duration_string") };
            double audio = 0;
            var best = new Dictionary<int, double>();
            var formats = v.ContainsKey("formats") ? v["formats"] as ArrayList : null;
            if (formats != null)
                foreach (Dictionary<string, object> f in formats.OfType<Dictionary<string, object>>())
                {
                    double size = Num(f, "filesize"); if (size <= 0) size = Num(f, "filesize_approx");
                    if (Str(f, "vcodec") == "none") { if (Str(f, "acodec") != "none" && size > audio) audio = size; continue; }
                    int h = (int)Num(f, "height");
                    if (h < 144) continue;
                    double prev;
                    if (!best.TryGetValue(h, out prev) || size > prev) best[h] = size;
                }
            foreach (var h in best.Keys.OrderByDescending(x => x))
                info.Qualities.Add(new YtQuality { Height = h, Bytes = best[h] > 0 ? best[h] + audio : 0 });
            info.Qualities.Add(new YtQuality { Height = 0, Bytes = audio });
            return info;
        }

        /// <summary>Downloads into a fresh temp folder, then moves the result into <paramref name="folder"/> under a name that
        /// doesn't exist yet (never overwrites). progress gets percent, speed text and stage ("download" or "convert").
        /// Returns the saved file.</summary>
        public static string Download(string id, int height, string folder, Action<double, string, string> progress, Func<bool> cancelled)
        {
            string work = Path.Combine(Path.GetTempPath(), "Konbini-yt-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(work);
            try
            {
                using (Konbini.Deps.DepManager.Acquire(Ffmpeg.Dep))
                {
                    var args = new List<string>(Base())
                    {
                        "--ffmpeg-location", Ffmpeg.ExePath, "--windows-filenames", "--trim-filenames", "120",
                        "-P", work, "-o", "%(title)s.%(ext)s",
                        "--newline", "--progress-template", "download:P|%(progress._percent_str)s|%(progress._speed_str)s",
                        "--print", "after_move:F|%(filepath)s",
                    };
                    if (height == 0) args.AddRange(new[] { "-x", "--audio-format", "mp3", "--audio-quality", "0" });
                    else args.AddRange(new[] { "-f", "bv*[height<=" + height + "]+ba/b[height<=" + height + "]", "-S", "res,vcodec:h264,acodec:m4a", "--merge-output-format", "mp4" });
                    args.AddRange(new[] { "--", "https://www.youtube.com/watch?v=" + Check(id) });
                    string saved = null;
                    Exec(args, line =>
                    {
                        if (line.StartsWith("F|")) { saved = line.Substring(2).Trim(); return; }
                        if (progress == null) return;
                        if (line.StartsWith("P|"))
                        {
                            var p = line.Split('|');
                            double pc;
                            if (p.Length >= 3 && double.TryParse(p[1].Trim().TrimEnd('%'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pc))
                                progress(pc, p[2].Trim(), "download");
                        }
                        else if (line.StartsWith("[Merger]") || line.StartsWith("[ExtractAudio]") || line.StartsWith("[VideoConvertor]")) progress(100, "", "convert");
                    }, cancelled);
                    if (saved == null || !File.Exists(saved))
                        saved = Directory.GetFiles(work).Where(f => !Regex.IsMatch(Path.GetFileName(f), @"\.(part|ytdl|temp)$|\.f\d+\.")).FirstOrDefault();
                    if (saved == null) throw new IOException("yt-dlp finished but no file was saved.");
                    Directory.CreateDirectory(folder);
                    string dest = Unique(Path.Combine(folder, Path.GetFileName(saved)));
                    File.Move(saved, dest);
                    return dest;
                }
            }
            finally { try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        public static string Unique(string path)
        {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path), name = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
            for (int i = 2; ; i++) { string p = Path.Combine(dir, name + " (" + i + ")" + ext); if (!File.Exists(p)) return p; }
        }

        static string Check(string id) { if (id == null || !BareId.IsMatch(id)) throw new ArgumentException("Not a YouTube video ID."); return id; }
        static string Str(Dictionary<string, object> d, string k) { object o; return d.TryGetValue(k, out o) && o != null ? System.Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture) : ""; }
        static double Num(Dictionary<string, object> d, string k)
        {
            object o; if (!d.TryGetValue(k, out o) || o == null) return 0;
            try { return System.Convert.ToDouble(o, System.Globalization.CultureInfo.InvariantCulture); } catch (FormatException) { return 0; } catch (InvalidCastException) { return 0; }
        }

        // Runs yt-dlp with the dependency held, inside the kill-on-close job. Returns stdout when no line handler is given.
        static string Exec(IList<string> args, Action<string> onLine, Func<bool> cancelled)
        {
            var sb = new StringBuilder();
            foreach (var a in args) { if (sb.Length > 0) sb.Append(' '); sb.Append(Ffmpeg.Quote(a)); }
            using (Konbini.Deps.DepManager.Acquire(Dep))
            {
                var psi = new ProcessStartInfo(Konbini.Deps.DepManager.InstallPath(Dep), sb.ToString())
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = Path.GetTempPath(),
                };
                psi.EnvironmentVariables["PYTHONUTF8"] = "1";
                psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
                var outText = new StringBuilder();
                var err = new StringBuilder();
                using (var p = new Process { StartInfo = psi })
                {
                    p.OutputDataReceived += (s, e) =>
                    {
                        if (e.Data == null) return;
                        if (onLine != null) onLine(e.Data); else lock (outText) outText.AppendLine(e.Data);
                    };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (err) { err.AppendLine(e.Data); if (err.Length > 8192) err.Remove(0, err.Length - 8192); } };
                    p.Start();
                    Ffmpeg.AddToJob(p);
                    IntPtr ownJob = Ffmpeg.AddToOwnJob(p);   // closing it on cancel also kills yt-dlp's ffmpeg children
                    p.BeginOutputReadLine(); p.BeginErrorReadLine();
                    while (!p.WaitForExit(150))
                        if (cancelled != null && cancelled())
                        {
                            try { p.Kill(); } catch { }
                            Ffmpeg.CloseJob(ownJob); ownJob = IntPtr.Zero;
                            p.WaitForExit(5000);
                            throw new OperationCanceledException();
                        }
                    p.WaitForExit();
                    Ffmpeg.CloseJob(ownJob);
                    if (p.ExitCode != 0) throw new IOException(Friendly(err.ToString()));
                    lock (outText) return outText.ToString();
                }
            }
        }

        public static string Friendly(string err)
        {
            var line = err.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("ERROR:")) ?? err.Trim().Split('\n').LastOrDefault() ?? "";
            line = Regex.Replace(line, @"^ERROR:\s*(\[[^\]]+\]\s*[A-Za-z0-9_-]{11}:\s*)?", "");
            if (Regex.IsMatch(line, "getaddrinfo|Unable to connect|timed out|Failed to resolve", RegexOptions.IgnoreCase)) return "Couldn't reach YouTube. Check your internet connection.";
            if (Regex.IsMatch(err, @"not a bot|HTTP Error 429|Too Many Requests", RegexOptions.IgnoreCase))
                return "YouTube is limiting requests from this connection right now. Wait a while (often an hour or so) and try again.";
            if (Regex.IsMatch(line, @"Private video|Sign in|age-restricted|confirm your age|members-only|Join this channel", RegexOptions.IgnoreCase)) return "This video needs a signed-in account, so it can't be downloaded: " + line;
            if (Regex.IsMatch(line, "unavailable|removed|not available", RegexOptions.IgnoreCase)) return "This video isn't available: " + line;
            if (Regex.IsMatch(line, "Requested format is not available", RegexOptions.IgnoreCase)) return "That quality isn't available for this video. Pick another.";
            return line.Length > 0 ? line : "yt-dlp stopped with an error.";
        }
    }
}
