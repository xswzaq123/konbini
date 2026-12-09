using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Konbini.Notes
{
    /// <summary>A vault is a folder of .md notes the user picked. Everything is plain files: notes can be opened by any
    /// Markdown editor, and a vault inside a Dropbox / Google Drive / OneDrive folder is synced by their own apps.
    /// Konbini's own files live in ".konbini\" (trash). Saves are atomic (temp file + replace), nothing is hard-deleted.</summary>
    public class Vault : IDisposable
    {
        public readonly string Root;
        public const string MetaDir = ".konbini";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { MetaDir, ".obsidian", ".git", ".trash", "node_modules" };
        FileSystemWatcher watcher;
        // our own writes, so the watcher doesn't report them as outside changes
        readonly Dictionary<string, DateTime> ownWrites = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A note or folder changed on disk by something else (Dropbox, Obsidian…). Raised on a worker thread.</summary>
        public event Action<string> ChangedOutside;

        public Vault(string root)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) throw new DirectoryNotFoundException("The notes folder doesn't exist. It may have been moved or deleted.");
            Root = Path.GetFullPath(root).TrimEnd('\\');
        }

        public string TrashDir { get { return Path.Combine(Root, MetaDir, "trash"); } }

        /// <summary>Every note, relative paths sorted folder-first like a file tree.</summary>
        public List<string> Notes()
        {
            var list = new List<string>();
            Walk(Root, list, true);
            return list;
        }

        /// <summary>Sub-folders (relative), including empty ones.</summary>
        public List<string> Folders()
        {
            var list = new List<string>();
            Walk(Root, list, false);
            return list;
        }

        void Walk(string dir, List<string> into, bool files)
        {
            string[] subs, mds;
            try { subs = Directory.GetDirectories(dir); mds = files ? Directory.GetFiles(dir, "*.md") : new string[0]; }
            catch (Exception) { return; }   // unreadable folder: skip it
            foreach (var d in subs.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
            {
                var name = Path.GetFileName(d);
                if (Skip.Contains(name) || name.StartsWith(".")) continue;
                try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }   // no junction loops
                if (!files) into.Add(Rel(d));
                Walk(d, into, files);
            }
            foreach (var f in mds.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase)) into.Add(Rel(f));
        }

        public string Rel(string full) { return full.Substring(Root.Length).TrimStart('\\'); }

        /// <summary>The full path of a relative one, refusing anything that would leave the vault.</summary>
        public string Full(string rel)
        {
            var p = Path.GetFullPath(Path.Combine(Root, rel ?? ""));
            if (!p.Equals(Root, StringComparison.OrdinalIgnoreCase) && !p.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("That path is outside the notes folder.");
            return p;
        }

        public string Read(string rel)
        {
            var bytes = File.ReadAllBytes(Full(rel));
            try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿'); }
            catch (DecoderFallbackException) { return Encoding.Default.GetString(bytes); }   // an old ANSI note keeps its accents
        }

        /// <summary>Atomic save: write a temp file next to it, then swap it in, so a crash or full disk never leaves half a note.</summary>
        public void Write(string rel, string text)
        {
            var path = Full(rel);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".konbini-tmp";
            try
            {
                File.WriteAllText(tmp, text, Utf8);
                lock (ownWrites) ownWrites[path] = DateTime.UtcNow;
                if (File.Exists(path))
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) throw new UnauthorizedAccessException("This note is read-only, so it can't be saved.");
                    File.Replace(tmp, path, null, true);
                }
                else File.Move(tmp, path);
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }

        static readonly Regex BadName = new Regex(@"[\\/:*?""<>|\x00-\x1f]");

        /// <summary>A file name made safe: no path characters, not empty, not a reserved device name.</summary>
        public static string SafeName(string name)
        {
            name = BadName.Replace((name ?? "").Trim(), " ").Trim().TrimEnd('.');
            if (name.Length == 0) name = "Untitled";
            if (Regex.IsMatch(name, @"^(con|prn|aux|nul|com\d|lpt\d)$", RegexOptions.IgnoreCase)) name += " note";
            return name.Length > 120 ? name.Substring(0, 120) : name;
        }

        /// <summary>A new, empty note named "name.md" (or "name 2.md"…) in the folder. Returns its relative path.</summary>
        public string Create(string folderRel, string name)
        {
            var dir = Full(folderRel ?? "");
            Directory.CreateDirectory(dir);
            var path = UniquePath(dir, SafeName(name), ".md");
            using (new FileStream(path, FileMode.CreateNew)) { }
            lock (ownWrites) ownWrites[path] = DateTime.UtcNow;
            return Rel(path);
        }

        public string CreateFolder(string parentRel, string name)
        {
            var dir = Full(parentRel ?? "");
            var path = UniquePath(dir, SafeName(name), "");
            Directory.CreateDirectory(path);
            return Rel(path);
        }

        static string UniquePath(string dir, string name, string ext)
        {
            var p = Path.Combine(dir, name + ext);
            for (int n = 2; File.Exists(p) || Directory.Exists(p); n++) p = Path.Combine(dir, name + " " + n + ext);
            return p;
        }

        /// <summary>Renames a note or folder in place. Never overwrites: a clash gives "name 2". Returns the new relative path.</summary>
        public string Rename(string rel, string newName)
        {
            var path = Full(rel);
            bool isDir = Directory.Exists(path);
            string ext = isDir ? "" : Path.GetExtension(path);
            string target = Path.Combine(Path.GetDirectoryName(path), SafeName(newName) + ext);
            if (target.Equals(path, StringComparison.OrdinalIgnoreCase) && !target.Equals(path, StringComparison.Ordinal))
            {   // only the letter case changes: go through a temp name (Windows ignores case-only moves)
                var tmp = path + ".konbini-rename";
                if (isDir) { Directory.Move(path, tmp); Directory.Move(tmp, target); } else { File.Move(path, tmp); File.Move(tmp, target); }
                return Rel(target);
            }
            if (target.Equals(path, StringComparison.Ordinal)) return rel;
            target = UniquePath(Path.GetDirectoryName(path), SafeName(newName), ext);
            if (isDir) Directory.Move(path, target); else File.Move(path, target);
            return Rel(target);
        }

        /// <summary>Moves a note or folder into another folder of the vault (never overwriting). Returns the new relative path.</summary>
        public string Move(string rel, string folderRel)
        {
            var path = Full(rel); var dir = Full(folderRel ?? "");
            if (Directory.Exists(path) && (dir + "\\").StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase)) throw new IOException("A folder can't be moved into itself.");
            bool isDir = Directory.Exists(path);
            var target = UniquePath(dir, isDir ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path), isDir ? "" : Path.GetExtension(path));
            if (isDir) Directory.Move(path, target); else File.Move(path, target);
            return Rel(target);
        }

        /// <summary>Moves a note or folder to .konbini\trash (with a time stamp), so it can be brought back. Nothing is deleted.</summary>
        public string Trash(string rel)
        {
            var path = Full(rel);
            Directory.CreateDirectory(TrashDir);
            bool isDir = Directory.Exists(path);
            string stamp = DateTime.Now.ToString("yyyy-MM-dd HHmmss");
            var target = UniquePath(TrashDir, (isDir ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path)) + " (" + stamp + ")", isDir ? "" : Path.GetExtension(path));
            if (isDir) Directory.Move(path, target); else File.Move(path, target);
            return target;
        }

        /// <summary>The note a [[wiki link]] points to: same name anywhere in the vault (the closest path wins), or null.</summary>
        public string Resolve(string target, IEnumerable<string> notes = null)
        {
            if (string.IsNullOrEmpty(target)) return null;
            target = target.Split('#')[0].Replace('/', '\\').Trim();
            if (!target.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) target += ".md";
            var all = (notes ?? Notes()).ToList();
            var exact = all.FirstOrDefault(n => n.Equals(target, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            string name = Path.GetFileName(target);
            return all.Where(n => Path.GetFileName(n).Equals(name, StringComparison.OrdinalIgnoreCase)).OrderBy(n => n.Length).FirstOrDefault();
        }

        static string ResolveIn(string target, HashSet<string> exactSet, Dictionary<string, string> byName)
        {
            if (string.IsNullOrEmpty(target)) return null;
            target = target.Split('#')[0].Replace('/', '\\').Trim();
            if (!target.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) target += ".md";
            string exact;
            if (exactSet.Contains(target)) return target;
            return byName.TryGetValue(Path.GetFileName(target), out exact) ? exact : null;
        }

        static readonly Regex WikiRx = new Regex(@"\[\[([^\]|#]+)(?:#[^\]|]*)?(?:\|[^\]]*)?\]\]");

        /// <summary>Notes that link to this one with [[Name]]. Reads files, so call it off the UI thread.</summary>
        public List<string> Backlinks(string rel, Func<bool> stale = null)
        {
            var result = new List<string>();
            var all = Notes();
            // Name index built once: exact paths, and for each file name the shortest path (what Resolve picks).
            var exactSet = new HashSet<string>(all, StringComparer.OrdinalIgnoreCase);
            var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in all)
            {
                var fn = Path.GetFileName(n); string cur;
                if (!byName.TryGetValue(fn, out cur) || n.Length < cur.Length) byName[fn] = n;
            }
            foreach (var n in all)
            {
                if (stale != null && stale()) return result;
                if (n.Equals(rel, StringComparison.OrdinalIgnoreCase)) continue;
                string text; try { text = Read(n); } catch { continue; }
                foreach (Match m in WikiRx.Matches(text))
                {
                    var hit = ResolveIn(m.Groups[1].Value, exactSet, byName);
                    if (hit != null && hit.Equals(rel, StringComparison.OrdinalIgnoreCase)) { result.Add(n); break; }
                }
            }
            return result;
        }

        public class Hit { public string Note; public int Line; public string Text; }

        /// <summary>Notes whose name or text contains the query (case ignored), up to max hits. Off the UI thread.</summary>
        public List<Hit> Search(string query, int max = 200, Func<bool> stale = null)
        {
            var hits = new List<Hit>();
            if (string.IsNullOrWhiteSpace(query)) return hits;
            foreach (var n in Notes())
            {
                if (stale != null && stale()) return hits;
                if (Path.GetFileNameWithoutExtension(n).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0) hits.Add(new Hit { Note = n, Line = -1, Text = "" });
                string text; try { text = Read(n); } catch { continue; }
                var lines = text.Split('\n');
                for (int i = 0; i < lines.Length && hits.Count < max; i++)
                    if (lines[i].IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0)
                    { var t = lines[i].Trim(); hits.Add(new Hit { Note = n, Line = i, Text = t.Length > 140 ? t.Substring(0, 140) + "…" : t }); }
                if (hits.Count >= max) break;
            }
            return hits;
        }

        /// <summary>Starts reporting changes made by other programs.</summary>
        public void Watch()
        {
            if (watcher != null) return;
            try
            {
                watcher = new FileSystemWatcher(Root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
                FileSystemEventHandler h = (s, e) => Report(e.FullPath);
                watcher.Changed += h; watcher.Created += h; watcher.Deleted += h;
                watcher.Renamed += (s, e) => Report(e.FullPath);
                watcher.Error += (s, e) => { var eh = ChangedOutside; if (eh != null) eh(null); };   // buffer overflow etc.: refresh the tree
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception) { watcher = null; }   // e.g. a network folder that can't be watched; manual refresh still works
        }

        void Report(string full)
        {
            if (full.IndexOf("\\" + MetaDir, StringComparison.OrdinalIgnoreCase) >= 0 || full.EndsWith(".konbini-tmp") || full.EndsWith(".konbini-rename")) return;
            lock (ownWrites)
            {
                DateTime t;
                if (ownWrites.TryGetValue(full, out t) && (DateTime.UtcNow - t).TotalSeconds < 3) return;
            }
            var h = ChangedOutside; if (h != null) h(full);
        }

        public void Dispose() { if (watcher != null) { watcher.EnableRaisingEvents = false; watcher.Dispose(); watcher = null; } }

        /// <summary>Cloud folders synced by their desktop apps, if present: the user can put a vault there. Name → path.</summary>
        public static List<KeyValuePair<string, string>> CloudFolders()
        {
            var r = new List<KeyValuePair<string, string>>();
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            try
            {   // Dropbox writes its folder into info.json
                foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) })
                {
                    var info = Path.Combine(dir, "Dropbox", "info.json");
                    if (!File.Exists(info)) continue;
                    foreach (Match m in Regex.Matches(File.ReadAllText(info), @"""path""\s*:\s*""((?:[^""\\]|\\.)*)"""))
                    { var p = Regex.Unescape(m.Groups[1].Value); if (Directory.Exists(p) && !r.Any(x => x.Value.Equals(p, StringComparison.OrdinalIgnoreCase))) r.Add(new KeyValuePair<string, string>("Dropbox", p)); }
                }
            }
            catch { }
            if (!r.Any(x => x.Key == "Dropbox") && Directory.Exists(Path.Combine(home, "Dropbox"))) r.Add(new KeyValuePair<string, string>("Dropbox", Path.Combine(home, "Dropbox")));
            // Google Drive for desktop: a virtual drive with "My Drive"
            foreach (var d in DriveInfo.GetDrives())
            {
                try { var p = Path.Combine(d.RootDirectory.FullName, "My Drive"); if (d.IsReady && Directory.Exists(p)) r.Add(new KeyValuePair<string, string>("Google Drive", p)); } catch { }
            }
            var od = Environment.GetEnvironmentVariable("OneDrive");
            if (!string.IsNullOrEmpty(od) && Directory.Exists(od)) r.Add(new KeyValuePair<string, string>("OneDrive", od));
            return r;
        }
    }
}
