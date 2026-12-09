using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Konbini.Notes
{
    /// <summary>Reads and writes notes as Markdown that Obsidian and other editors understand.
    /// Colour and highlight are inline HTML (&lt;span style="color:#…"&gt;, &lt;mark style="background:#…"&gt;), which they
    /// render too; ==text== is read as a highlight. Things the editor doesn't model (tables, HTML, konbini-* fences) are kept
    /// as raw blocks and written back exactly.</summary>
    public static class MarkdownIO
    {
        public static readonly Color DefaultHighlight = Color.FromArgb(255, 235, 59);

        // ---------------- reading ----------------

        public static NoteDoc Parse(string md)
        {
            var doc = new NoteDoc();
            md = (md ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            var lines = md.Split('\n').ToList();
            // a trailing newline gives an empty last element; it belongs to the last block's source
            int i = 0;
            if (lines.Count > 1 && lines[0] == "---")
            {
                int end = lines.FindIndex(1, l => l == "---" || l == "...");
                if (end > 0)
                {
                    var front = lines.GetRange(1, end - 1);
                    ReadFront(front, doc);
                    doc.FrontSource = string.Join("\n", lines.GetRange(0, end + 1)) + "\n";
                    i = end + 1;
                }
            }
            string pending = "";   // blank lines before the first block
            while (i < lines.Count)
            {
                int start = i;
                var b = ReadBlock(lines, ref i);
                if (b == null) { if (i < lines.Count) pending += lines[start] + "\n"; continue; }
                // blank lines after the block belong to its source, so the spacing is kept exactly
                while (i < lines.Count && lines[i].Trim() == "") i++;
                var src = string.Join("\n", lines.GetRange(start, i - start));
                b.Source = pending + src + (i < lines.Count ? "\n" : "");
                pending = "";
                doc.Blocks.Add(b);
            }
            if (doc.Blocks.Count == 0) doc.Blocks.Add(Block.Of(BlockKind.Paragraph, ""));
            return doc;
        }

        static readonly Regex Heading = new Regex(@"^(#{1,6})\s+(.*?)(?:\s+#+)?\s*$");
        static readonly Regex BulletRx = new Regex(@"^(\s*)[-*+]\s+(\[( |x|X)\]\s+)?(.*)$");
        static readonly Regex NumberRx = new Regex(@"^(\s*)\d{1,9}[.)]\s+(.*)$");
        static readonly Regex ImageRx = new Regex(@"^!\[[^\]]*\]\(assets/[^)\r\n]+\.svg\)\s*$");
        static readonly Regex BlockOpenRx = new Regex(@"^<!-- konbini-block (\{.*\}) -->\s*$");
        const string BlockClose = "<!-- /konbini-block -->";
        static readonly Regex FenceRx =new Regex(@"^(\s*)(```+|~~~+)\s*(.*)$");

        static Block ReadBlock(List<string> lines, ref int i)
        {
            string line = lines[i];
            if (line.Trim() == "") { i++; return null; }

            // building blocks: <!-- konbini-block {json} --> , the generated HTML, <!-- /konbini-block -->. Anything that doesn't read cleanly falls through to Raw.
            var bm0 = BlockOpenRx.Match(line);
            if (bm0.Success)
            {
                int j = i + 1;
                while (j < lines.Count && lines[j].Trim() != BlockClose) j++;
                if (j < lines.Count && BlockData.Parse(bm0.Groups[1].Value) != null)
                {
                    var hb = new Block { Kind = BlockKind.Html, Lang = "konbini-block", Data = bm0.Groups[1].Value, HtmlText = string.Join("\n", lines.GetRange(i + 1, j - i - 1)) };
                    i = j + 1;
                    return hb;
                }
            }

            var fm = FenceRx.Match(line);
            if (fm.Success)
            {
                string fence = fm.Groups[2].Value, info = fm.Groups[3].Value.Trim();
                int j = i + 1;
                var body = new List<string>();
                while (j < lines.Count && !lines[j].TrimStart().StartsWith(fence.Substring(0, 3))) { body.Add(lines[j]); j++; }
                bool closed = j < lines.Count;
                i = closed ? j + 1 : j;
                if (info.Equals("konbini-drawing", StringComparison.OrdinalIgnoreCase))
                {
                    var db = new Block { Kind = BlockKind.Drawing, Lang = info, Data = string.Join("\n", body) };
                    // the picture line Konbini writes after the fence (for Obsidian) belongs to the drawing
                    if (closed && i < lines.Count && ImageRx.IsMatch(lines[i])) { db.Image = lines[i].Trim(); i++; }
                    return db;
                }
                if (info.Equals("konbini-kanban", StringComparison.OrdinalIgnoreCase) && closed)
                {
                    string kb = string.Join("\n", body);
                    if (KanbanModel.Parse(kb) != null) return new Block { Kind = BlockKind.Kanban, Lang = info, Data = kb };
                }
                if (info.StartsWith("konbini-", StringComparison.OrdinalIgnoreCase))
                    return new Block { Kind = BlockKind.Raw, Lang = info, Text = string.Join("\n", body) };
                return new Block { Kind = BlockKind.Code, Lang = info, Text = string.Join("\n", body) };
            }

            var h = Heading.Match(line);
            if (h.Success)
            {
                i++;
                int lvl = h.Groups[1].Value.Length;
                var k = lvl == 1 ? BlockKind.Heading1 : lvl == 2 ? BlockKind.Heading2 : lvl == 3 ? BlockKind.Heading3 : BlockKind.Raw;
                if (k == BlockKind.Raw) return new Block { Kind = BlockKind.Raw, Text = line };
                return Inline(k, h.Groups[2].Value);
            }

            if (Regex.IsMatch(line, @"^\s{0,3}([-*_])(\s*\1){2,}\s*$")) { i++; return new Block { Kind = BlockKind.Divider }; }

            var bm = BulletRx.Match(line);
            if (bm.Success)
            {
                i++;
                var k = bm.Groups[2].Success ? BlockKind.Todo : BlockKind.Bullet;
                var b = Inline(k, bm.Groups[4].Value);
                b.Indent = IndentOf(bm.Groups[1].Value);
                if (k == BlockKind.Todo) b.Checked = bm.Groups[3].Value != " ";
                return b;
            }
            var nm = NumberRx.Match(line);
            if (nm.Success)
            {
                i++;
                var b = Inline(BlockKind.Numbered, nm.Groups[2].Value);
                b.Indent = IndentOf(nm.Groups[1].Value);
                return b;
            }

            if (line.TrimStart().StartsWith(">"))
            {
                var parts = new List<string>();
                while (i < lines.Count && lines[i].TrimStart().StartsWith(">"))
                {
                    var t = lines[i].TrimStart().Substring(1);
                    if (t.StartsWith(" ")) t = t.Substring(1);
                    parts.Add(t); i++;
                }
                // Obsidian callouts ("> [!note]") and multi-paragraph quotes stay raw
                if (parts.Count > 0 && parts[0].StartsWith("[!")) return new Block { Kind = BlockKind.Raw, Text = string.Join("\n", parts.Select(p => "> " + p)) };
                return Inline(BlockKind.Quote, string.Join("\n", parts));
            }

            // tables and HTML blocks: keep raw, line group until a blank line
            if (line.TrimStart().StartsWith("|") || line.TrimStart().StartsWith("<") && !line.TrimStart().StartsWith("<span") && !line.TrimStart().StartsWith("<mark"))
            {
                var raw = new List<string>();
                while (i < lines.Count && lines[i].Trim() != "") { raw.Add(lines[i]); i++; }
                return new Block { Kind = BlockKind.Raw, Text = string.Join("\n", raw) };
            }

            // paragraph: consecutive lines until a blank or another block starts (soft line breaks are kept)
            var para = new List<string>();
            while (i < lines.Count && lines[i].Trim() != "" && (para.Count == 0 || !StartsBlock(lines[i]))) { para.Add(lines[i]); i++; }
            return Inline(BlockKind.Paragraph, string.Join("\n", para));
        }

        static bool StartsBlock(string l)
        {
            return Heading.IsMatch(l) || BulletRx.IsMatch(l) || NumberRx.IsMatch(l) || FenceRx.IsMatch(l) || l.TrimStart().StartsWith(">")
                || l.TrimStart().StartsWith("|");
        }

        static int IndentOf(string ws)
        {
            int n = 0; foreach (var c in ws) n += c == '\t' ? 4 : 1;
            return Math.Min(6, n / 2);
        }

        static void ReadFront(List<string> front, NoteDoc doc)
        {
            foreach (var l in front)
            {
                int c = l.IndexOf(':');
                string k = c > 0 ? l.Substring(0, c).Trim() : "", v = c > 0 ? l.Substring(c + 1).Trim().Trim('"') : "";
                switch (k)
                {
                    case "konbini-font": doc.Style.Font = v; break;
                    case "konbini-size": float f; if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out f) && f >= 6 && f <= 48) doc.Style.Size = f; break;
                    case "konbini-text": doc.Style.Text = Hex(v); break;
                    case "konbini-background": doc.Style.Background = Hex(v); break;
                    case "konbini-accent": doc.Style.Accent = Hex(v); break;
                    default: doc.OtherFrontMatter.Add(l); break;
                }
            }
        }

        // ---- inline ----

        public static Block Inline(BlockKind k, string text)
        {
            var b = new Block { Kind = k };
            var sb = new StringBuilder();
            var styles = new List<TextStyle>();
            ParseInline(text ?? "", TextStyle.Plain, sb, styles);
            b.Text = sb.ToString(); b.Styles = styles;
            return b;
        }

        static readonly Regex SpanOpen = new Regex(@"^<span\s+style\s*=\s*""([^""]*)""\s*>", RegexOptions.IgnoreCase);
        static readonly Regex MarkOpen = new Regex(@"^<mark(?:\s+style\s*=\s*""([^""]*)"")?\s*>", RegexOptions.IgnoreCase);

        static void ParseInline(string s, TextStyle st, StringBuilder sb, List<TextStyle> styles)
        {
            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length && "\\`*_{}[]()#+-.!~=<>|".IndexOf(s[i + 1]) >= 0) { Add(sb, styles, s[i + 1].ToString(), st); i += 2; continue; }
                if (c == '`')
                {
                    int e = s.IndexOf('`', i + 1);
                    if (e > i) { Add(sb, styles, s.Substring(i + 1, e - i - 1), st.WithCode(true)); i = e + 1; continue; }
                }
                if (Starts(s, i, "**") || Starts(s, i, "__"))
                {
                    string m = s.Substring(i, 2); int e = Close(s, i + 2, m);
                    if (e > i + 2) { ParseInline(s.Substring(i + 2, e - i - 2), st.WithBold(true), sb, styles); i = e + 2; continue; }
                }
                if (Starts(s, i, "~~"))
                {
                    int e = Close(s, i + 2, "~~");
                    if (e > i + 2) { ParseInline(s.Substring(i + 2, e - i - 2), st.WithStrike(true), sb, styles); i = e + 2; continue; }
                }
                if (Starts(s, i, "=="))
                {
                    int e = Close(s, i + 2, "==");
                    if (e > i + 2) { ParseInline(s.Substring(i + 2, e - i - 2), st.WithBack(DefaultHighlight), sb, styles); i = e + 2; continue; }
                }
                if ((c == '*' || c == '_') && i + 1 < s.Length && s[i + 1] != ' ' && s[i + 1] != c && (c == '*' || i == 0 || !char.IsLetterOrDigit(s[i - 1])))
                {
                    int e = Close(s, i + 1, c.ToString());
                    if (e > i + 1 && (c == '*' || e + 1 >= s.Length || !char.IsLetterOrDigit(s[e + 1])))
                    { ParseInline(s.Substring(i + 1, e - i - 1), st.WithItalic(true), sb, styles); i = e + 1; continue; }
                }
                if (Starts(s, i, "[["))
                {
                    int e = s.IndexOf("]]", i + 2, StringComparison.Ordinal);
                    if (e > i + 2)
                    {
                        string inner = s.Substring(i + 2, e - i - 2), target = inner, label = inner;
                        int bar = inner.IndexOf('|'); if (bar > 0) { target = inner.Substring(0, bar); label = inner.Substring(bar + 1); }
                        Add(sb, styles, label, st.WithLink("[[" + target + "]]")); i = e + 2; continue;
                    }
                }
                if (c == '[')
                {
                    var m = Regex.Match(s.Substring(i), @"^\[([^\]]*)\]\(([^)\s]+)\)");
                    if (m.Success) { ParseInline(m.Groups[1].Value, st.WithLink(m.Groups[2].Value), sb, styles); i += m.Length; continue; }
                }
                if (c == '<')
                {
                    var rest = s.Substring(i);
                    var sm = SpanOpen.Match(rest);
                    if (sm.Success)
                    {
                        int e = Close(s, i + sm.Length, "</span>");
                        if (e >= 0) { var col = CssColor(sm.Groups[1].Value, "color"); ParseInline(s.Substring(i + sm.Length, e - i - sm.Length), col.HasValue ? st.WithFore(col) : st, sb, styles); i = e + 7; continue; }
                    }
                    var mm = MarkOpen.Match(rest);
                    if (mm.Success)
                    {
                        int e = Close(s, i + mm.Length, "</mark>");
                        if (e >= 0)
                        {
                            var col = mm.Groups[1].Success ? CssColor(mm.Groups[1].Value, "background") ?? CssColor(mm.Groups[1].Value, "background-color") : null;
                            ParseInline(s.Substring(i + mm.Length, e - i - mm.Length), st.WithBack(col ?? DefaultHighlight), sb, styles); i = e + 7; continue;
                        }
                    }
                }
                Add(sb, styles, c.ToString(), st); i++;
            }
        }

        static bool Starts(string s, int i, string m) { return string.CompareOrdinal(s, i, m, 0, m.Length) == 0; }

        // the closing marker, skipping nested spans and code
        static int Close(string s, int from, string m)
        {
            int depth = 0;
            for (int i = from; i <= s.Length - m.Length; i++)
            {
                if (s[i] == '\\') { i++; continue; }
                if (s[i] == '`') { int e = s.IndexOf('`', i + 1); if (e > 0) { i = e; continue; } }
                if (m == "</span>" && Starts(s, i, "<span")) { depth++; continue; }
                if (m == "</mark>" && Starts(s, i, "<mark")) { depth++; continue; }
                if (Starts(s, i, m)) { if (depth == 0) return i; depth--; i += m.Length - 1; }
            }
            return -1;
        }

        static void Add(StringBuilder sb, List<TextStyle> styles, string t, TextStyle st)
        {
            sb.Append(t); for (int k = 0; k < t.Length; k++) styles.Add(st);
        }

        static Color? CssColor(string css, string prop)
        {
            var m = Regex.Match(css, @"(?:^|;)\s*" + Regex.Escape(prop) + @"\s*:\s*([^;]+)", RegexOptions.IgnoreCase);
            return m.Success ? Hex(m.Groups[1].Value.Trim()) : null;
        }

        public static Color? Hex(string v)
        {
            v = (v ?? "").Trim();
            var m = Regex.Match(v, @"^#([0-9a-fA-F]{6}|[0-9a-fA-F]{3})$");
            if (!m.Success) return null;
            string h = m.Groups[1].Value;
            if (h.Length == 3) h = new string(new[] { h[0], h[0], h[1], h[1], h[2], h[2] });
            return Color.FromArgb(int.Parse(h.Substring(0, 2), NumberStyles.HexNumber), int.Parse(h.Substring(2, 2), NumberStyles.HexNumber), int.Parse(h.Substring(4, 2), NumberStyles.HexNumber));
        }

        public static string HexOf(Color c) { return "#" + c.R.ToString("x2") + c.G.ToString("x2") + c.B.ToString("x2"); }

        // ---------------- writing ----------------

        public static string Write(NoteDoc doc)
        {
            var sb = new StringBuilder();
            if (doc.StyleTouched || doc.FrontSource == null) WriteFront(doc, sb); else sb.Append(doc.FrontSource);
            int number = 0;
            for (int i = 0; i < doc.Blocks.Count; i++)
            {
                var b = doc.Blocks[i];
                number = b.Kind == BlockKind.Numbered ? (i > 0 && doc.Blocks[i - 1].Kind == BlockKind.Numbered && doc.Blocks[i - 1].Indent == b.Indent ? number + 1 : 1) : 0;
                if (b.Source != null) { sb.Append(b.Source); continue; }
                // a block before this one written verbatim may not end with a newline (last block of the old file)
                if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append("\n\n");
                else if (i == 0 && sb.Length > 0 && !sb.ToString().EndsWith("\n\n")) sb.Append("\n");   // a gap after the front matter
                else if (i > 0 && doc.Blocks[i - 1].Source != null && sb.Length > 1 && sb[sb.Length - 2] != '\n' && !(b.IsList && doc.Blocks[i - 1].IsList)) sb.Append("\n");   // the old last block had no blank line after it
                sb.Append(BlockMarkdown(b, number));
                var next = i + 1 < doc.Blocks.Count ? doc.Blocks[i + 1] : null;
                // list items stay together; everything else gets a blank line after it
                bool tight = next != null && b.IsList && next.IsList;
                sb.Append(next == null ? "\n" : tight ? "\n" : "\n\n");
            }
            return sb.ToString();
        }

        static void WriteFront(NoteDoc doc, StringBuilder sb)
        {
            var lines = new List<string>(doc.OtherFrontMatter);
            var s = doc.Style;
            if (s.Font != "") lines.Add("konbini-font: \"" + s.Font.Replace("\"", "") + "\"");
            if (s.Size > 0) lines.Add("konbini-size: " + s.Size.ToString(CultureInfo.InvariantCulture));
            if (s.Text.HasValue) lines.Add("konbini-text: \"" + HexOf(s.Text.Value) + "\"");
            if (s.Background.HasValue) lines.Add("konbini-background: \"" + HexOf(s.Background.Value) + "\"");
            if (s.Accent.HasValue) lines.Add("konbini-accent: \"" + HexOf(s.Accent.Value) + "\"");
            if (lines.Count == 0) return;
            sb.Append("---\n"); foreach (var l in lines) sb.Append(l).Append('\n'); sb.Append("---\n\n");
        }

        public static string BlockMarkdown(Block b, int number)
        {
            string ind = new string(' ', b.Indent * 2);
            switch (b.Kind)
            {
                case BlockKind.Heading1: return "# " + InlineMarkdown(b);
                case BlockKind.Heading2: return "## " + InlineMarkdown(b);
                case BlockKind.Heading3: return "### " + InlineMarkdown(b);
                case BlockKind.Bullet: return ind + "- " + InlineMarkdown(b);
                case BlockKind.Numbered: return ind + Math.Max(1, number) + ". " + InlineMarkdown(b);
                case BlockKind.Todo: return ind + "- [" + (b.Checked ? "x" : " ") + "] " + InlineMarkdown(b);
                case BlockKind.Quote: return string.Join("\n", InlineMarkdown(b).Split('\n').Select(l => "> " + l));
                case BlockKind.Divider: return "---";
                case BlockKind.Code:
                    { string f = b.Text.Contains("```") ? "~~~~" : "```"; return f + b.Lang + "\n" + b.Text + "\n" + f; }
                case BlockKind.Drawing:
                    return "```konbini-drawing\n" + b.Data + "\n```" + (b.Image != null ? "\n" + b.Image : "");
                case BlockKind.Kanban:
                    return "```konbini-kanban\n" + b.Data + "\n```";
                case BlockKind.Html:
                    return "<!-- konbini-block " + b.Data + " -->\n" + (b.HtmlText ?? "") + "\n" + BlockClose;
                case BlockKind.Raw:
                    return b.Lang.Length > 0 ? "```" + b.Lang + "\n" + b.Text + "\n```" : b.Text;
                default: return InlineMarkdown(b);
            }
        }

        /// <summary>The block's runs as Markdown with inline HTML for colour and highlight.</summary>
        public static string InlineMarkdown(Block b)
        {
            var sb = new StringBuilder();
            var runs = b.Runs().ToList();
            for (int r = 0; r < runs.Count; r++)
            {
                var st = runs[r].Value; string t = runs[r].Key;
                // a link spanning several runs is written once, around all of them
                if (st.Link != null && (r == 0 || runs[r - 1].Value.Link != st.Link))
                {
                    int e = r; var inner = new StringBuilder();
                    while (e < runs.Count && runs[e].Value.Link == st.Link) { inner.Append(Styled(runs[e].Key, runs[e].Value.WithLink(null))); e++; }
                    if (st.Link.StartsWith("[[")) { string target = st.Link.Substring(2, st.Link.Length - 4); string label = string.Concat(runs.Skip(r).Take(e - r).Select(x => x.Key)); sb.Append("[[").Append(target).Append(label == target ? "" : "|" + label).Append("]]"); }
                    else sb.Append("[").Append(inner).Append("](").Append(st.Link.Replace(" ", "%20").Replace(")", "%29")).Append(")");
                    r = e - 1; continue;
                }
                sb.Append(Styled(t, st));
            }
            return sb.ToString();
        }

        static string Styled(string t, TextStyle st)
        {
            if (t.Length == 0) return "";
            if (st.Code) { string tick = t.Contains("`") ? "``" : "`"; return tick + t + tick; }
            // markers can't hug spaces: move leading/trailing spaces outside
            string lead = t.Substring(0, t.Length - t.TrimStart().Length), trail = t.Substring(t.TrimEnd().Length), core = t.Trim();
            if (core.Length == 0) return t;
            string s = Escape(core);
            if (st.Italic) s = "*" + s + "*";
            if (st.Bold) s = "**" + s + "**";
            if (st.Strike) s = "~~" + s + "~~";
            if (st.Fore.HasValue) s = "<span style=\"color:" + HexOf(st.Fore.Value) + "\">" + s + "</span>";
            if (st.Back.HasValue) s = st.Back.Value.ToArgb() == DefaultHighlight.ToArgb() ? "==" + s + "==" : "<mark style=\"background:" + HexOf(st.Back.Value) + "\">" + s + "</mark>";
            return lead + s + trail;
        }

        static string Escape(string s)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool lineStart = i == 0 || s[i - 1] == '\n';
                if (c == '\\' || c == '*' || c == '`' || c == '[' || c == ']' || (c == '_' && (i == 0 || !char.IsLetterOrDigit(s[i - 1]))) ||
                    (c == '~' && i + 1 < s.Length && s[i + 1] == '~') || (c == '=' && i + 1 < s.Length && s[i + 1] == '=') ||
                    (c == '<' && i + 1 < s.Length && (char.IsLetter(s[i + 1]) || s[i + 1] == '/')) ||
                    (lineStart && (c == '#' || c == '>' || ((c == '-' || c == '+') && i + 1 < s.Length && s[i + 1] == ' '))))
                    sb.Append('\\');
                sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
