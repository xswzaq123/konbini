using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Konbini.Conversion
{
    // Minimal PDF object model: just enough to read pages out of a PDF and copy them, unchanged, into a new file.
    // Objects: null (PdfNull.Value), bool, long, double, PdfName, PdfString, List<object>, Dictionary<string, object>,
    // PdfStream and PdfRef. Stream data is kept encoded, exactly as stored.
    public sealed class PdfNull { public static readonly PdfNull Value = new PdfNull(); private PdfNull() { } }
    public sealed class PdfRef { public readonly int Num, Gen; public PdfRef(int n, int g) { Num = n; Gen = g; } }
    public sealed class PdfName { public readonly string Value; public PdfName(string v) { Value = v; } public override string ToString() { return Value; } }
    public sealed class PdfString { public byte[] Bytes; public bool Hex; }
    public sealed class PdfStream { public Dictionary<string, object> Dict; public byte[] Data; }

    internal sealed class PdfParser
    {
        private readonly byte[] b;
        public int Pos;
        private readonly Func<object, object> resolve; // resolves an indirect /Length

        public PdfParser(byte[] data, int pos, Func<object, object> resolveRef) { b = data; Pos = pos; resolve = resolveRef; }

        public static bool IsWhite(byte c) { return c == 0 || c == 9 || c == 10 || c == 12 || c == 13 || c == 32; }
        public static bool IsDelim(byte c) { return c == '(' || c == ')' || c == '<' || c == '>' || c == '[' || c == ']' || c == '{' || c == '}' || c == '/' || c == '%'; }

        public void SkipWhite()
        {
            while (Pos < b.Length)
            {
                if (IsWhite(b[Pos])) Pos++;
                else if (b[Pos] == '%') { while (Pos < b.Length && b[Pos] != 10 && b[Pos] != 13) Pos++; }
                else break;
            }
        }

        // A bare word (keyword or number), or "" at a delimiter.
        public string Word()
        {
            SkipWhite();
            int s = Pos;
            while (Pos < b.Length && !IsWhite(b[Pos]) && !IsDelim(b[Pos])) Pos++;
            return Encoding.ASCII.GetString(b, s, Pos - s);
        }

        public bool TryInt(out long v)
        {
            int save = Pos; string w = Word();
            if (w.Length > 0 && w.Length < 19 && long.TryParse(w, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v)) return true;
            Pos = save; v = 0; return false;
        }

        public object Parse()
        {
            SkipWhite();
            if (Pos >= b.Length) throw new InvalidDataException("unexpected end of file");
            byte c = b[Pos];
            if (c == '[')
            {
                Pos++;
                var list = new List<object>();
                while (true)
                {
                    SkipWhite();
                    if (Pos >= b.Length) throw new InvalidDataException("unterminated array");
                    if (b[Pos] == ']') { Pos++; return list; }
                    list.Add(Parse());
                }
            }
            if (c == '<' && Pos + 1 < b.Length && b[Pos + 1] == '<')
            {
                Pos += 2;
                var d = new Dictionary<string, object>();
                while (true)
                {
                    SkipWhite();
                    if (Pos >= b.Length) throw new InvalidDataException("unterminated dictionary");
                    if (b[Pos] == '>' && Pos + 1 < b.Length && b[Pos + 1] == '>') { Pos += 2; break; }
                    var key = Parse() as PdfName;
                    if (key == null) throw new InvalidDataException("bad dictionary key");
                    SkipWhite();
                    if (Pos < b.Length && b[Pos] == '>') { d[key.Value] = PdfNull.Value; continue; } // key with no value
                    d[key.Value] = Parse();
                }
                int save = Pos;
                if (Word() == "stream") return ReadStream(d);
                Pos = save;
                return d;
            }
            if (c == '<') return HexString();
            if (c == '(') return LiteralString();
            if (c == '/') return Name();
            if (c == ']' || c == '>' || c == ')' || c == '{' || c == '}') { Pos++; return PdfNull.Value; } // stray delimiter
            string w = Word();
            if (w == "true") return true;
            if (w == "false") return false;
            if (w == "null") return PdfNull.Value;
            long n;
            if (long.TryParse(w, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n))
            {
                if (n >= 0 && n <= int.MaxValue)
                {
                    int save = Pos; long g;
                    if (TryInt(out g) && g >= 0 && g <= 65535 && Word() == "R") return new PdfRef((int)n, (int)g);
                    Pos = save;
                }
                return n;
            }
            double dv;
            if (double.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out dv)) return dv;
            if (w.Length == 0) { Pos++; return PdfNull.Value; }
            return PdfNull.Value; // unknown keyword: treat as null rather than failing the whole file
        }

        private PdfName Name()
        {
            Pos++; // '/'
            var sb = new StringBuilder();
            while (Pos < b.Length && !IsWhite(b[Pos]) && !IsDelim(b[Pos]))
            {
                byte c = b[Pos++];
                int hi, lo;
                if (c == '#' && Pos + 1 < b.Length && (hi = Hex(b[Pos])) >= 0 && (lo = Hex(b[Pos + 1])) >= 0) { sb.Append((char)(hi * 16 + lo)); Pos += 2; }
                else sb.Append((char)c);
            }
            return new PdfName(sb.ToString());
        }

        private static int Hex(byte c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        private PdfString HexString()
        {
            Pos++;
            var ms = new MemoryStream(); int hi = -1;
            while (Pos < b.Length && b[Pos] != '>')
            {
                int h = Hex(b[Pos++]);
                if (h < 0) continue;
                if (hi < 0) hi = h; else { ms.WriteByte((byte)(hi * 16 + h)); hi = -1; }
            }
            if (hi >= 0) ms.WriteByte((byte)(hi * 16));
            Pos++;
            return new PdfString { Bytes = ms.ToArray(), Hex = true };
        }

        private PdfString LiteralString()
        {
            Pos++;
            var ms = new MemoryStream(); int depth = 1;
            while (Pos < b.Length)
            {
                byte c = b[Pos++];
                if (c == '(') depth++;
                else if (c == ')') { if (--depth == 0) break; }
                else if (c == '\\' && Pos < b.Length)
                {
                    byte e = b[Pos++];
                    switch (e)
                    {
                        case (byte)'n': ms.WriteByte(10); continue;
                        case (byte)'r': ms.WriteByte(13); continue;
                        case (byte)'t': ms.WriteByte(9); continue;
                        case (byte)'b': ms.WriteByte(8); continue;
                        case (byte)'f': ms.WriteByte(12); continue;
                        case 13: if (Pos < b.Length && b[Pos] == 10) Pos++; continue; // line continuation
                        case 10: continue;
                    }
                    if (e >= '0' && e <= '7')
                    {
                        int v = e - '0';
                        for (int k = 0; k < 2 && Pos < b.Length && b[Pos] >= '0' && b[Pos] <= '7'; k++) v = v * 8 + (b[Pos++] - '0');
                        ms.WriteByte((byte)v); continue;
                    }
                    ms.WriteByte(e); continue;
                }
                ms.WriteByte(c);
            }
            return new PdfString { Bytes = ms.ToArray() };
        }

        private PdfStream ReadStream(Dictionary<string, object> d)
        {
            if (Pos < b.Length && b[Pos] == 13) Pos++;
            if (Pos < b.Length && b[Pos] == 10) Pos++;
            int start = Pos, len = -1;
            object lo; d.TryGetValue("Length", out lo);
            try { lo = resolve(lo); } catch { lo = null; }
            if (lo is long && (long)lo >= 0 && start + (long)lo <= b.Length)
            {
                len = (int)(long)lo;
                var p = new PdfParser(b, start + len, null);
                if (p.Word() != "endstream") len = -1; // wrong /Length: fall back to searching
            }
            if (len < 0)
            {
                int end = IndexOf(b, "endstream", start);
                if (end < 0) throw new InvalidDataException("unterminated stream");
                len = end - start;
                if (len > 0 && b[start + len - 1] == 10) len--;
                if (len > 0 && b[start + len - 1] == 13) len--;
            }
            var data = new byte[len];
            Buffer.BlockCopy(b, start, data, 0, len);
            Pos = start + len;
            Word(); // endstream
            return new PdfStream { Dict = d, Data = data };
        }

        public static int IndexOf(byte[] hay, string needle, int from)
        {
            byte first = (byte)needle[0];
            for (int i = Math.Max(0, from); i <= hay.Length - needle.Length; i++)
            {
                if (hay[i] != first) continue;
                int k = 1;
                while (k < needle.Length && hay[i + k] == needle[k]) k++;
                if (k == needle.Length) return i;
            }
            return -1;
        }
    }

    /// <summary>Reads a PDF's cross-reference data, objects and page list. Rebuilds the object table by scanning the
    /// file when it's damaged. Encrypted PDFs are refused with a clear message.</summary>
    public sealed class PdfReader
    {
        private struct XEntry { public bool Compressed; public long Offset; public int Stream, Index; }

        private readonly byte[] data;
        private readonly Dictionary<int, XEntry> xref = new Dictionary<int, XEntry>();
        private readonly Dictionary<int, object> cache = new Dictionary<int, object>();
        private readonly Dictionary<int, int[]> objStreamOffsets = new Dictionary<int, int[]>(); // stream num -> [num, offset]... plus First
        private readonly Dictionary<int, byte[]> objStreamData = new Dictionary<int, byte[]>();
        private Dictionary<string, object> trailer;
        private bool rebuilt;

        public List<PdfRef> PageRefs { get; private set; }
        public List<Dictionary<string, object>> PageDicts { get; private set; } // with inherited attributes filled in

        public static PdfReader Open(string path) { return new PdfReader(File.ReadAllBytes(path)); }

        public PdfReader(byte[] bytes)
        {
            data = bytes;
            if (PdfParser.IndexOf(data, "%PDF-", 0) < 0 || PdfParser.IndexOf(data, "%PDF-", 0) > 1024) throw new InvalidDataException("This isn't a PDF file.");
            try { ReadXrefChain(); } catch (Exception) { xref.Clear(); trailer = null; }
            if (trailer == null || !trailer.ContainsKey("Root")) Rebuild();
            if (trailer.ContainsKey("Encrypt"))
                throw new InvalidDataException("This PDF is password-protected or encrypted. Open it, print it to \"Microsoft Print to PDF\" to make an unprotected copy, and use that instead.");
            try { LoadPages(); }
            catch (Exception) { if (rebuilt) throw; Rebuild(); LoadPages(); }
            if (PageRefs.Count == 0) throw new InvalidDataException("This PDF has no pages.");
        }

        public int PageCount { get { return PageRefs.Count; } }
        /// <summary>The trailer's /Root (catalog) and /Info entries, as stored (usually references).</summary>
        public object Root { get { return trailer["Root"]; } }
        public object Info { get { object o; return trailer.TryGetValue("Info", out o) ? o : null; } }

        public object Resolve(object o)
        {
            for (int guard = 0; o is PdfRef && guard < 32; guard++) o = Get(((PdfRef)o).Num);
            return o is PdfRef ? PdfNull.Value : o;
        }

        public object Get(int num)
        {
            object o;
            if (cache.TryGetValue(num, out o)) return o;
            cache[num] = PdfNull.Value; // guards against reference loops while loading
            try { o = Load(num); }
            catch (Exception) { o = null; }
            if (o == null && !rebuilt) { Rebuild(); cache.Clear(); cache[num] = PdfNull.Value; try { o = Load(num); } catch (Exception) { o = null; } }
            cache[num] = o ?? PdfNull.Value;
            return cache[num];
        }

        private object Load(int num)
        {
            XEntry e;
            if (!xref.TryGetValue(num, out e)) return PdfNull.Value; // missing objects are null by the spec
            if (e.Compressed) return LoadFromObjStream(e.Stream, e.Index, num);
            var p = new PdfParser(data, (int)e.Offset, Resolve);
            long n, g;
            if (e.Offset < 0 || e.Offset >= data.Length || !p.TryInt(out n) || n != num || !p.TryInt(out g) || p.Word() != "obj") return null;
            return p.Parse();
        }

        private object LoadFromObjStream(int streamNum, int index, int num)
        {
            byte[] sdata; int[] offs;
            if (!objStreamData.TryGetValue(streamNum, out sdata))
            {
                var s = Resolve(new PdfRef(streamNum, 0)) as PdfStream;
                if (s == null) return null;
                sdata = Decode(s);
                int count = (int)Num(s.Dict, "N"), first = (int)Num(s.Dict, "First");
                var hp = new PdfParser(sdata, 0, null);
                offs = new int[count * 2 + 1];
                offs[0] = first;
                for (int i = 0; i < count; i++) { long a, b2; if (!hp.TryInt(out a) || !hp.TryInt(out b2)) break; offs[1 + i * 2] = (int)a; offs[2 + i * 2] = (int)b2; }
                objStreamData[streamNum] = sdata; objStreamOffsets[streamNum] = offs;
            }
            offs = objStreamOffsets[streamNum];
            int pairs = (offs.Length - 1) / 2;
            // Use the index from the xref, but check the number matches (some writers get the index wrong).
            int at = -1;
            if (index >= 0 && index < pairs && offs[1 + index * 2] == num) at = index;
            else for (int i = 0; i < pairs; i++) if (offs[1 + i * 2] == num) { at = i; break; }
            if (at < 0) return null;
            return new PdfParser(sdata, offs[0] + offs[2 + at * 2], Resolve).Parse();
        }

        private static long Num(Dictionary<string, object> d, string key)
        {
            object o; if (!d.TryGetValue(key, out o)) return 0;
            if (o is long) return (long)o;
            if (o is double) return (long)(double)o;
            return 0;
        }

        // ---------- cross-reference ----------

        private void ReadXrefChain()
        {
            int sx = LastIndexOf("startxref");
            if (sx < 0) return;
            var p = new PdfParser(data, sx + 9, null);
            long off;
            if (!p.TryInt(out off)) return;
            var seen = new HashSet<long>();
            while (off >= 0 && off < data.Length && seen.Add(off))
            {
                var t = ReadXrefSection((int)off);
                if (t == null) break;
                if (trailer == null) trailer = t;
                else foreach (var kv in t) if (!trailer.ContainsKey(kv.Key)) trailer[kv.Key] = kv.Value;
                object xs;
                if (t.TryGetValue("XRefStm", out xs) && xs is long && seen.Add((long)xs)) ReadXrefSection((int)(long)xs);
                object prev;
                if (!t.TryGetValue("Prev", out prev) || !(prev is long)) break;
                off = (long)prev;
            }
        }

        // Reads one xref table or xref stream at the offset; returns its trailer dictionary. Newer entries win, so
        // entries already known are left alone. Free entries are skipped.
        private Dictionary<string, object> ReadXrefSection(int off)
        {
            var p = new PdfParser(data, off, null);
            int save = p.Pos;
            if (p.Word() == "xref")
            {
                while (true)
                {
                    int rowStart = p.Pos;
                    long start, count;
                    if (!p.TryInt(out start) || !p.TryInt(out count)) { p.Pos = rowStart; break; }
                    for (long i = 0; i < count; i++)
                    {
                        long o, g; string kind;
                        if (!p.TryInt(out o) || !p.TryInt(out g)) throw new InvalidDataException("bad xref row");
                        kind = p.Word();
                        int num = (int)(start + i);
                        if (kind == "n" && o > 0 && !xref.ContainsKey(num)) xref[num] = new XEntry { Offset = o };
                    }
                }
                if (p.Word() != "trailer") throw new InvalidDataException("missing trailer");
                return p.Parse() as Dictionary<string, object>;
            }
            p.Pos = save;
            long n, gen;
            if (!p.TryInt(out n) || !p.TryInt(out gen) || p.Word() != "obj") return null;
            var s = p.Parse() as PdfStream;
            if (s == null) return null;
            var w = s.Dict["W"] as List<object>;
            int w0 = (int)(long)w[0], w1 = (int)(long)w[1], w2 = (int)(long)w[2];
            var idx = new List<long>();
            object io;
            if (s.Dict.TryGetValue("Index", out io) && io is List<object>) foreach (var x in (List<object>)io) idx.Add((long)x);
            else { idx.Add(0); idx.Add(Num(s.Dict, "Size")); }
            byte[] rows = Decode(s);
            int rowLen = w0 + w1 + w2, pos = 0;
            for (int k = 0; k + 1 < idx.Count; k += 2)
                for (long i = 0; i < idx[k + 1] && pos + rowLen <= rows.Length; i++, pos += rowLen)
                {
                    long type = w0 == 0 ? 1 : Field(rows, pos, w0), f2 = Field(rows, pos + w0, w1), f3 = Field(rows, pos + w0 + w1, w2);
                    int num = (int)(idx[k] + i);
                    if (xref.ContainsKey(num)) continue;
                    if (type == 1) xref[num] = new XEntry { Offset = f2 };
                    else if (type == 2) xref[num] = new XEntry { Compressed = true, Stream = (int)f2, Index = (int)f3 };
                }
            return s.Dict;
        }

        private static long Field(byte[] r, int at, int width)
        {
            long v = 0;
            for (int i = 0; i < width; i++) v = (v << 8) | r[at + i];
            return v;
        }

        private int LastIndexOf(string needle)
        {
            for (int i = data.Length - needle.Length; i >= 0; i--)
            {
                int k = 0;
                while (k < needle.Length && data[i + k] == needle[k]) k++;
                if (k == needle.Length) return i;
            }
            return -1;
        }

        // Damaged file: find every "N G obj" by scanning, the last copy of each object wins. Objects inside object
        // streams are added from those streams. The trailer comes from the last "trailer" dictionary, or the catalog.
        private void Rebuild()
        {
            rebuilt = true;
            xref.Clear(); cache.Clear(); objStreamData.Clear(); objStreamOffsets.Clear();
            var newTrailer = new Dictionary<string, object>();
            for (int i = 0; i < data.Length - 4; i++)
            {
                if (data[i] != 'o' || data[i + 1] != 'b' || data[i + 2] != 'j') continue;
                if (i + 3 < data.Length && !PdfParser.IsWhite(data[i + 3]) && !PdfParser.IsDelim(data[i + 3])) continue;
                // Walk back over "<num> <gen> ".
                int j = i - 1;
                while (j >= 0 && PdfParser.IsWhite(data[j])) j--;
                int genEnd = j; while (j >= 0 && data[j] >= '0' && data[j] <= '9') j--;
                if (j == genEnd) continue;
                while (j >= 0 && PdfParser.IsWhite(data[j])) j--;
                int numEnd = j; while (j >= 0 && data[j] >= '0' && data[j] <= '9') j--;
                if (j == numEnd) continue;
                if (j >= 0 && !PdfParser.IsWhite(data[j]) && !PdfParser.IsDelim(data[j])) continue;
                int num;
                if (!int.TryParse(Encoding.ASCII.GetString(data, j + 1, numEnd - j), out num)) continue;
                xref[num] = new XEntry { Offset = j + 1 };
            }
            for (int at = 0; (at = PdfParser.IndexOf(data, "trailer", at)) >= 0; at += 7)
            {
                try
                {
                    var t = new PdfParser(data, at + 7, null).Parse() as Dictionary<string, object>;
                    if (t != null) foreach (var kv in t) newTrailer[kv.Key] = kv.Value;
                }
                catch (Exception) { }
            }
            trailer = newTrailer;
            // Objects packed in object streams, and the newest cross-reference stream's trailer keys.
            var nums = new List<int>(xref.Keys);
            foreach (int num in nums)
            {
                object o;
                try { o = Load(num); } catch (Exception) { continue; }
                var s = o as PdfStream;
                if (s == null) continue;
                object type; s.Dict.TryGetValue("Type", out type);
                string tn = type is PdfName ? ((PdfName)type).Value : null;
                if (tn == "XRef") { foreach (var k in new[] { "Root", "Encrypt", "Info" }) if (s.Dict.ContainsKey(k) && !trailer.ContainsKey(k)) trailer[k] = s.Dict[k]; }
                else if (tn == "ObjStm")
                {
                    try
                    {
                        byte[] sd = Decode(s);
                        int count = (int)Num(s.Dict, "N");
                        var hp = new PdfParser(sd, 0, null);
                        for (int i = 0; i < count; i++)
                        {
                            long a, b2; if (!hp.TryInt(out a) || !hp.TryInt(out b2)) break;
                            if (!xref.ContainsKey((int)a)) xref[(int)a] = new XEntry { Compressed = true, Stream = num, Index = i };
                        }
                    }
                    catch (Exception) { }
                }
            }
            cache.Clear();
            if (!trailer.ContainsKey("Root"))
                foreach (int num in xref.Keys)
                {
                    var d = Resolve(new PdfRef(num, 0)) as Dictionary<string, object>;
                    object t;
                    if (d != null && d.TryGetValue("Type", out t) && t is PdfName && ((PdfName)t).Value == "Catalog") { trailer["Root"] = new PdfRef(num, 0); break; }
                }
            cache.Clear();
            if (!trailer.ContainsKey("Root")) throw new InvalidDataException("This PDF is damaged and its pages can't be found.");
        }

        // ---------- pages ----------

        private static readonly string[] Inherited = { "Resources", "MediaBox", "CropBox", "Rotate" };

        private void LoadPages()
        {
            PageRefs = new List<PdfRef>(); PageDicts = new List<Dictionary<string, object>>();
            var root = Resolve(trailer["Root"]) as Dictionary<string, object>;
            if (root == null || !root.ContainsKey("Pages")) throw new InvalidDataException("This PDF is damaged and its pages can't be found.");
            var seen = new HashSet<int>();
            Walk(root["Pages"], new Dictionary<string, object>(), seen, 0);
        }

        private void Walk(object node, Dictionary<string, object> inherit, HashSet<int> seen, int depth)
        {
            var r = node as PdfRef;
            if (r == null || !seen.Add(r.Num) || depth > 64) return;
            var d = Resolve(r) as Dictionary<string, object>;
            if (d == null) return;
            object type; d.TryGetValue("Type", out type);
            object kids; d.TryGetValue("Kids", out kids);
            kids = Resolve(kids);
            bool isTree = (type is PdfName && ((PdfName)type).Value == "Pages") || (!(type is PdfName && ((PdfName)type).Value == "Page") && kids is List<object>);
            if (isTree)
            {
                var next = new Dictionary<string, object>(inherit);
                foreach (var k in Inherited) { object v; if (d.TryGetValue(k, out v)) next[k] = v; }
                var list = kids as List<object>;
                if (list != null) foreach (var kid in list) Walk(kid, next, seen, depth + 1);
                return;
            }
            var page = new Dictionary<string, object>(d);
            foreach (var kv in inherit) if (!page.ContainsKey(kv.Key)) page[kv.Key] = kv.Value;
            if (!page.ContainsKey("MediaBox")) page["MediaBox"] = new List<object> { 0L, 0L, 612L, 792L }; // US Letter, the spec's usual default
            PageRefs.Add(r); PageDicts.Add(page);
        }

        // ---------- stream decoding (only needed for xref and object streams) ----------

        public byte[] Decode(PdfStream s)
        {
            object f; s.Dict.TryGetValue("Filter", out f); f = Resolve(f);
            object parms; s.Dict.TryGetValue("DecodeParms", out parms); parms = Resolve(parms);
            if (f is List<object>) { var l = (List<object>)f; f = l.Count == 0 ? null : Resolve(l[0]); if (l.Count > 1) throw new InvalidDataException("unsupported filter chain"); }
            if (parms is List<object>) { var l = (List<object>)parms; parms = l.Count == 0 ? null : Resolve(l[0]); }
            if (f == null || f is PdfNull) return s.Data;
            var name = f as PdfName;
            if (name == null || (name.Value != "FlateDecode" && name.Value != "Fl")) throw new InvalidDataException("unsupported filter " + f);
            byte[] raw = Inflate(s.Data);
            var pd = parms as Dictionary<string, object>;
            long pred = pd == null ? 1 : Num(pd, "Predictor");
            if (pred < 10) return raw;
            long cols = Num(pd, "Columns"); if (cols <= 0) cols = 1;
            long colors = Num(pd, "Colors"); if (colors <= 0) colors = 1;
            long bpc = Num(pd, "BitsPerComponent"); if (bpc <= 0) bpc = 8;
            return Unpredict(raw, (int)((cols * colors * bpc + 7) / 8), (int)Math.Max(1, colors * bpc / 8));
        }

        private static byte[] Inflate(byte[] z)
        {
            int start = z.Length > 2 && (z[0] & 0x0F) == 8 && ((z[0] << 8) | z[1]) % 31 == 0 ? 2 : 0; // zlib header
            var outMs = new MemoryStream();
            try
            {
                using (var ds = new DeflateStream(new MemoryStream(z, start, z.Length - start), CompressionMode.Decompress))
                {
                    var buf = new byte[16384]; int n;
                    while ((n = ds.Read(buf, 0, buf.Length)) > 0) outMs.Write(buf, 0, n);
                }
            }
            catch (InvalidDataException) { if (outMs.Length == 0) throw; } // truncated: keep what decoded
            return outMs.ToArray();
        }

        private static byte[] Unpredict(byte[] src, int rowLen, int bpp)
        {
            var outMs = new MemoryStream();
            var prev = new byte[rowLen]; var row = new byte[rowLen];
            for (int pos = 0; pos + 1 + rowLen <= src.Length; pos += 1 + rowLen)
            {
                int type = src[pos];
                for (int i = 0; i < rowLen; i++)
                {
                    int x = src[pos + 1 + i], a = i >= bpp ? row[i - bpp] : 0, up = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                    switch (type)
                    {
                        case 1: x += a; break;
                        case 2: x += up; break;
                        case 3: x += (a + up) / 2; break;
                        case 4: { int p = a + up - c, pa = Math.Abs(p - a), pb = Math.Abs(p - up), pc = Math.Abs(p - c); x += pa <= pb && pa <= pc ? a : pb <= pc ? up : c; break; }
                    }
                    row[i] = (byte)x;
                }
                outMs.Write(row, 0, rowLen);
                var t = prev; prev = row; row = t;
            }
            return outMs.ToArray();
        }
    }

    public class PdfMergeInput
    {
        public string Path;
        public string Pages;  // "" = all, otherwise e.g. "1-3, 7, 10-"
        public string Title;  // bookmark title
    }

    /// <summary>Merges PDFs by copying the chosen pages' objects into a new file. Pages aren't re-rendered, so text
    /// stays selectable and images keep their quality. Bookmarks, forms and links to other files' pages are not kept.</summary>
    public static class PdfMerge
    {
        public static int PageCount(string path) { return PdfReader.Open(path).PageCount; }

        /// <summary>"1-3, 7, 10-" (1-based, inclusive, "10-" = to the end, "5-1" = backwards) → zero-based page indexes.
        /// Empty or "all" = every page. Throws FormatException with a readable message.</summary>
        public static List<int> ParseRanges(string text, int count)
        {
            var result = new List<int>();
            text = (text ?? "").Trim();
            if (text.Length == 0 || text.Equals("all", StringComparison.OrdinalIgnoreCase))
            { for (int i = 0; i < count; i++) result.Add(i); return result; }
            foreach (var raw in text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string part = raw.Trim().Replace('–', '-').Replace('—', '-');
                if (part.Length == 0) continue;
                int dash = part.IndexOf('-');
                int a, b;
                if (dash < 0) { a = b = Page(part, count); }
                else
                {
                    string l = part.Substring(0, dash).Trim(), r = part.Substring(dash + 1).Trim();
                    a = l.Length == 0 ? 1 : Page(l, count);
                    b = r.Length == 0 ? count : Page(r, count);
                }
                if (a <= b) for (int i = a; i <= b; i++) result.Add(i - 1);
                else for (int i = a; i >= b; i--) result.Add(i - 1);
            }
            if (result.Count == 0) throw new FormatException("No pages were chosen.");
            return result;
        }

        private static int Page(string s, int count)
        {
            int n;
            if (!int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out n)) throw new FormatException("\"" + s + "\" isn't a page number. Use numbers and ranges like 1-3, 7, 10-.");
            if (n < 1 || n > count) throw new FormatException("Page " + n + " doesn't exist (the file has " + count + " page" + (count == 1 ? "" : "s") + ").");
            return n;
        }

        /// <summary>Writes the merged PDF to outPath. progress(fileIndex) is called before each input; returns the page count.</summary>
        public static int Merge(IList<PdfMergeInput> inputs, string outPath, bool bookmarks, Func<bool> cancelled, Action<int> progress)
        {
            using (var w = new MergeWriter(outPath))
            {
                for (int i = 0; i < inputs.Count; i++)
                {
                    if (cancelled != null && cancelled()) throw new OperationCanceledException();
                    if (progress != null) progress(i);
                    PdfReader doc;
                    try { doc = PdfReader.Open(inputs[i].Path); }
                    catch (InvalidDataException ex) { throw new InvalidDataException(System.IO.Path.GetFileName(inputs[i].Path) + ": " + ex.Message); }
                    List<int> pages;
                    try { pages = ParseRanges(inputs[i].Pages, doc.PageCount); }
                    catch (FormatException ex) { throw new FormatException(System.IO.Path.GetFileName(inputs[i].Path) + ": " + ex.Message); }
                    w.AddPages(doc, pages, bookmarks ? inputs[i].Title : null, cancelled);
                }
                w.Finish();
                return w.PageCount;
            }
        }

        internal sealed class MergeWriter : IDisposable
        {
            private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
            private readonly FileStream fs;
            private readonly List<long> offsets = new List<long> { 0 }; // [num] = offset; 0 = not written yet
            private readonly List<int> pages = new List<int>();
            private readonly List<KeyValuePair<string, int>> marks = new List<KeyValuePair<string, int>>(); // title, page object
            private const int CatalogNum = 1, PagesNum = 2;

            public int PageCount { get { return pages.Count; } }
            /// <summary>Optional: replaces a stream as it's copied (Compress PDF recompresses images here).</summary>
            public Func<PdfStream, PdfStream> StreamTransform;
            /// <summary>Drop page thumbnails and application private data (/Thumb, /PieceInfo) while copying.</summary>
            public bool StripJunk;

            public MergeWriter(string path)
            {
                fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
                Raw("%PDF-1.7\n%âãÏÓ\n");
                Reserve(); Reserve(); // catalog, page tree
            }

            private int Reserve() { offsets.Add(0); return offsets.Count - 1; }

            private void Raw(string s) { var bytes = Latin1.GetBytes(s); fs.Write(bytes, 0, bytes.Length); }

            public void AddPages(PdfReader doc, List<int> indexes, string title, Func<bool> cancelled)
            {
                var allPages = new HashSet<int>();
                foreach (var r in doc.PageRefs) allPages.Add(r.Num);
                var map = new Dictionary<int, int>();     // source object -> new object
                var queue = new Queue<KeyValuePair<int, int>>();
                var newPageNums = new List<int>();
                foreach (int i in indexes)
                {
                    int n = Reserve(); newPageNums.Add(n);
                    if (!map.ContainsKey(doc.PageRefs[i].Num)) map[doc.PageRefs[i].Num] = n;
                }
                Func<object, object> copy = o => Copy(o, map, queue, allPages);
                for (int k = 0; k < indexes.Count; k++)
                {
                    if (cancelled != null && cancelled()) throw new OperationCanceledException();
                    var pd = new Dictionary<string, object>(doc.PageDicts[indexes[k]]);
                    pd.Remove("Parent");
                    var c = (Dictionary<string, object>)copy(pd);
                    c["Type"] = new PdfName("Page");
                    c["Parent"] = new PdfRef(PagesNum, 0);
                    WriteObject(newPageNums[k], c);
                    pages.Add(newPageNums[k]);
                    if (k == 0 && title != null) marks.Add(new KeyValuePair<string, int>(title, newPageNums[k]));
                    int written = 0;
                    while (queue.Count > 0)
                    {
                        var job = queue.Dequeue();
                        WriteObject(job.Value, copy(doc.Get(job.Key)));
                        if ((++written & 255) == 0 && cancelled != null && cancelled()) throw new OperationCanceledException();
                    }
                }
            }

            // Copies a value; indirect objects get a new number and are queued. Links to pages in nullPages (pages that
            // aren't included) become null, otherwise they'd drag the rest of the source file in.
            private object Copy(object o, Dictionary<int, int> map, Queue<KeyValuePair<int, int>> queue, HashSet<int> nullPages)
            {
                var r = o as PdfRef;
                if (r != null)
                {
                    int n;
                    if (map.TryGetValue(r.Num, out n)) return new PdfRef(n, 0);
                    if (nullPages != null && nullPages.Contains(r.Num)) return PdfNull.Value;
                    n = Reserve(); map[r.Num] = n; queue.Enqueue(new KeyValuePair<int, int>(r.Num, n));
                    return new PdfRef(n, 0);
                }
                var l = o as List<object>;
                if (l != null) { var c = new List<object>(l.Count); foreach (var x in l) c.Add(Copy(x, map, queue, nullPages)); return c; }
                var d = o as Dictionary<string, object>;
                if (d != null)
                {
                    var c = new Dictionary<string, object>(d.Count);
                    foreach (var kv in d)
                    {
                        if (StripJunk && (kv.Key == "Thumb" || kv.Key == "PieceInfo")) continue;
                        c[kv.Key] = Copy(kv.Value, map, queue, nullPages);
                    }
                    return c;
                }
                var s = o as PdfStream;
                if (s != null)
                {
                    if (StreamTransform != null) s = StreamTransform(s) ?? s;
                    var c = (Dictionary<string, object>)Copy(s.Dict, map, queue, nullPages);
                    c["Length"] = (long)s.Data.Length;
                    return new PdfStream { Dict = c, Data = s.Data };
                }
                return o;
            }

            /// <summary>Copies everything reachable from the catalog (and /Info), so bookmarks, forms and links are kept;
            /// unused objects are left behind. Then writes the cross-reference table.</summary>
            public void CopyWhole(PdfReader doc, Func<bool> cancelled)
            {
                var map = new Dictionary<int, int>();
                var queue = new Queue<KeyValuePair<int, int>>();
                var root = Copy(doc.Root, map, queue, null) as PdfRef;
                object infoCopy = doc.Info != null ? Copy(doc.Info, map, queue, null) : null;
                var info = infoCopy as PdfRef;
                if (info == null && infoCopy is Dictionary<string, object>) { info = new PdfRef(Reserve(), 0); WriteObject(info.Num, infoCopy); } // stored directly in the trailer
                if (root == null) throw new InvalidDataException("This PDF is damaged and its pages can't be found.");
                int written = 0;
                while (queue.Count > 0)
                {
                    var job = queue.Dequeue();
                    WriteObject(job.Value, Copy(doc.Get(job.Key), map, queue, null));
                    if ((++written & 15) == 0 && cancelled != null && cancelled()) throw new OperationCanceledException();
                }
                WriteXref(root.Num, info != null ? info.Num : 0);
                fs.Flush(true);
            }

            private void WriteObject(int num, object o)
            {
                offsets[num] = fs.Position;
                var sb = new StringBuilder();
                sb.Append(num).Append(" 0 obj\n");
                var s = o as PdfStream;
                if (s != null)
                {
                    Serialize(sb, s.Dict); sb.Append("\nstream\n");
                    Raw(sb.ToString());
                    fs.Write(s.Data, 0, s.Data.Length);
                    Raw("\nendstream\nendobj\n");
                    return;
                }
                Serialize(sb, o ?? PdfNull.Value);
                sb.Append("\nendobj\n");
                Raw(sb.ToString());
            }

            private static void Serialize(StringBuilder sb, object o)
            {
                if (o == null || o is PdfNull) sb.Append("null");
                else if (o is bool) sb.Append((bool)o ? "true" : "false");
                else if (o is long) sb.Append(((long)o).ToString(CultureInfo.InvariantCulture));
                else if (o is double)
                {
                    double v = (double)o;
                    if (double.IsNaN(v) || double.IsInfinity(v)) v = 0;
                    sb.Append(v.ToString("0.##########", CultureInfo.InvariantCulture));
                }
                else if (o is PdfRef) sb.Append(((PdfRef)o).Num).Append(" 0 R");
                else if (o is PdfName) AppendName(sb, ((PdfName)o).Value);
                else if (o is PdfString)
                {
                    var ps = (PdfString)o;
                    if (ps.Hex) { sb.Append('<'); foreach (byte c in ps.Bytes) sb.Append(c.ToString("x2")); sb.Append('>'); }
                    else
                    {
                        sb.Append('(');
                        foreach (byte c in ps.Bytes)
                        {
                            if (c == '(' || c == ')' || c == '\\') sb.Append('\\').Append((char)c);
                            else if (c == 13) sb.Append("\\r");
                            else sb.Append((char)c); // Latin-1 round trip keeps every byte
                        }
                        sb.Append(')');
                    }
                }
                else if (o is List<object>)
                {
                    sb.Append('[');
                    bool first = true;
                    foreach (var x in (List<object>)o) { if (!first) sb.Append(' '); first = false; Serialize(sb, x); }
                    sb.Append(']');
                }
                else if (o is Dictionary<string, object>)
                {
                    sb.Append("<<");
                    foreach (var kv in (Dictionary<string, object>)o) { AppendName(sb, kv.Key); sb.Append(' '); Serialize(sb, kv.Value); sb.Append(' '); }
                    sb.Append(">>");
                }
                else if (o is PdfStream) sb.Append("null"); // a stream can't be a direct value
                else sb.Append("null");
            }

            private static void AppendName(StringBuilder sb, string name)
            {
                sb.Append('/');
                foreach (char ch in name)
                {
                    int c = ch & 0xFF;
                    if (c < 0x21 || c > 0x7E || c == '#' || PdfParser.IsDelim((byte)c)) sb.Append('#').Append(c.ToString("X2"));
                    else sb.Append(ch);
                }
            }

            private static PdfString TextString(string s)
            {
                var bytes = new List<byte> { 0xFE, 0xFF };
                bytes.AddRange(Encoding.BigEndianUnicode.GetBytes(s));
                return new PdfString { Bytes = bytes.ToArray(), Hex = true };
            }

            public void Finish()
            {
                if (pages.Count == 0) throw new InvalidDataException("No pages to merge.");
                var catalog = new Dictionary<string, object> { { "Type", new PdfName("Catalog") }, { "Pages", new PdfRef(PagesNum, 0) } };
                if (marks.Count > 0)
                {
                    int outlines = Reserve();
                    var items = new List<int>();
                    foreach (var m in marks) items.Add(Reserve());
                    for (int i = 0; i < marks.Count; i++)
                    {
                        var it = new Dictionary<string, object>
                        {
                            { "Title", TextString(marks[i].Key) }, { "Parent", new PdfRef(outlines, 0) },
                            { "Dest", new List<object> { new PdfRef(marks[i].Value, 0), new PdfName("Fit") } }
                        };
                        if (i > 0) it["Prev"] = new PdfRef(items[i - 1], 0);
                        if (i < marks.Count - 1) it["Next"] = new PdfRef(items[i + 1], 0);
                        WriteObject(items[i], it);
                    }
                    WriteObject(outlines, new Dictionary<string, object>
                    {
                        { "Type", new PdfName("Outlines") }, { "First", new PdfRef(items[0], 0) },
                        { "Last", new PdfRef(items[items.Count - 1], 0) }, { "Count", (long)items.Count }
                    });
                    catalog["Outlines"] = new PdfRef(outlines, 0);
                    catalog["PageMode"] = new PdfName("UseOutlines");
                }
                var kids = new List<object>();
                foreach (int p in pages) kids.Add(new PdfRef(p, 0));
                WriteObject(PagesNum, new Dictionary<string, object> { { "Type", new PdfName("Pages") }, { "Kids", kids }, { "Count", (long)pages.Count } });
                WriteObject(CatalogNum, catalog);
                WriteXref(CatalogNum, 0);
            }

            private void WriteXref(int root, int info)
            {
                long xrefAt = fs.Position;
                var sb = new StringBuilder();
                sb.Append("xref\n0 ").Append(offsets.Count).Append("\n0000000000 65535 f \n");
                for (int i = 1; i < offsets.Count; i++)
                    sb.Append(offsets[i] > 0 ? offsets[i].ToString("D10") + " 00000 n \n" : "0000000000 00000 f \n");
                sb.Append("trailer\n<< /Size ").Append(offsets.Count).Append(" /Root ").Append(root).Append(" 0 R").Append(info > 0 ? " /Info " + info + " 0 R" : "").Append(" >>\nstartxref\n").Append(xrefAt).Append("\n%%EOF\n");
                Raw(sb.ToString());
                fs.Flush(true);
            }

            public void Dispose() { fs.Dispose(); }
        }
    }
}
