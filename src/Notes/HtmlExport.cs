using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Konbini.Notes
{
    /// <summary>A whole note as one self-contained HTML file: styles inline, images as data URIs, drawings as inline SVG, no external
    /// resources. The output is well-formed XML so it can be checked and reused.</summary>
    public static class HtmlExport
    {
        const int MaxImageBytes = 12 * 1024 * 1024;

        /// <param name="imagePath">vault-relative image path to its full path, or null if it can't be found</param>
        /// <param name="noteHref">wiki-link target to a relative .html name, or null if the note doesn't exist</param>
        public static string Build(NoteDoc doc, string title, Func<string, string> imagePath, Func<string, string> noteHref)
        {
            var st = doc.Style;
            Color accent = st.Accent ?? Color.FromArgb(37, 99, 235);
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\"/>\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"/>\n");
            sb.Append("<title>").Append(BlockHtml.Esc(title)).Append("</title>\n<style>\n").Append(Css(st, accent)).Append("</style>\n</head>\n<body>\n<main>\n");
            sb.Append("<h1 class=\"note-title\">").Append(BlockHtml.Esc(title)).Append("</h1>\n");
            Func<string, string> img = delegate(string rel) { return DataUri(rel, imagePath); };

            var list = new Stack<string>(); var listKinds = new Stack<BlockKind>();
            Action closeLists = delegate { while (list.Count > 0) { sb.Append("</li></").Append(list.Pop()).Append(">\n"); listKinds.Pop(); } };
            int number = 0;
            for (int i = 0; i < doc.Blocks.Count; i++)
            {
                var b = doc.Blocks[i];
                if (b.IsList)
                {
                    string tag = b.Kind == BlockKind.Numbered ? "ol" : "ul";
                    int depth = Math.Min(b.Indent, list.Count);
                    while (list.Count > depth + 1) { sb.Append("</li></").Append(list.Pop()).Append(">\n"); listKinds.Pop(); }
                    if (list.Count == depth + 1 && list.Peek() == tag) sb.Append("</li>\n");
                    else
                    {
                        if (list.Count == depth + 1) { sb.Append("</li></").Append(list.Pop()).Append(">\n"); listKinds.Pop(); }
                        sb.Append('<').Append(tag).Append(">\n"); list.Push(tag); listKinds.Push(b.Kind);
                    }
                    sb.Append(b.Kind == BlockKind.Todo ? "<li class=\"todo\">" + (b.Checked ? "<span class=\"chk on\">&#9745;</span> " : "<span class=\"chk\">&#9744;</span> ") : "<li>");
                    sb.Append(Inline(b, noteHref));
                    continue;
                }
                closeLists();
                number++;
                switch (b.Kind)
                {
                    case BlockKind.Paragraph:
                        if (b.Text.Length == 0) sb.Append("<p class=\"gap\"><br/></p>\n");
                        else sb.Append("<p>").Append(Inline(b, noteHref)).Append("</p>\n");
                        break;
                    case BlockKind.Heading1: sb.Append("<h2>").Append(Inline(b, noteHref)).Append("</h2>\n"); break;
                    case BlockKind.Heading2: sb.Append("<h3>").Append(Inline(b, noteHref)).Append("</h3>\n"); break;
                    case BlockKind.Heading3: sb.Append("<h4>").Append(Inline(b, noteHref)).Append("</h4>\n"); break;
                    case BlockKind.Quote: sb.Append("<blockquote>").Append(Inline(b, noteHref)).Append("</blockquote>\n"); break;
                    case BlockKind.Divider: sb.Append("<hr/>\n"); break;
                    case BlockKind.Code:
                        sb.Append("<pre><code>").Append(BlockHtml.Esc(b.Text)).Append("</code></pre>\n"); break;
                    case BlockKind.Drawing: sb.Append(Drawing(b)); break;
                    case BlockKind.Kanban: sb.Append(Kanban(b)); break;
                    case BlockKind.Html: sb.Append(HtmlBlock(b, accent, img)); break;
                    default:
                        sb.Append("<pre class=\"raw\">").Append(BlockHtml.Esc(b.Text.Length > 0 ? b.Text : (b.Source ?? "").TrimEnd())).Append("</pre>\n"); break;
                }
            }
            closeLists();
            sb.Append("</main>\n</body>\n</html>\n");
            return sb.ToString();
        }

        // ---------- pieces ----------

        static string Css(DocStyle st, Color accent)
        {
            string font = string.IsNullOrEmpty(st.Font) ? "Segoe UI" : st.Font;
            float pt = st.Size > 0 ? st.Size : 11f;
            Color text = st.Text ?? Color.FromArgb(31, 41, 55), bg = st.Background ?? Color.White;
            var c = new StringBuilder();
            c.Append("html{background:").Append(Pal.Hex(bg)).Append("}\n");
            c.Append("body{margin:0;font-family:'").Append(font.Replace("'", "")).Append("',system-ui,-apple-system,'Segoe UI',sans-serif;font-size:")
             .Append((pt * 4f / 3f).ToString("0.##", CultureInfo.InvariantCulture)).Append("px;line-height:1.6;color:").Append(Pal.Hex(text)).Append(";background:").Append(Pal.Hex(bg)).Append("}\n");
            c.Append("main{max-width:760px;margin:0 auto;padding:32px 20px 64px}\n");
            c.Append(".note-title{font-size:2em;margin:0 0 .6em}\n");
            c.Append("h2{font-size:1.7em;margin:1.2em 0 .4em}h3{font-size:1.4em;margin:1.1em 0 .4em}h4{font-size:1.15em;margin:1em 0 .3em}\n");
            c.Append("p{margin:.5em 0}p.gap{margin:.3em 0}\n");
            c.Append("a{color:").Append(Pal.Hex(accent)).Append("}\n");
            c.Append("blockquote{margin:.8em 0;padding:.2em 1em;border-left:4px solid ").Append(Pal.Hex(accent)).Append(";opacity:.9}\n");
            c.Append("hr{border:0;border-top:1px solid rgba(128,128,128,.4);margin:1.4em 0}\n");
            c.Append("code{font-family:Consolas,'Cascadia Mono',monospace;font-size:.92em;background:rgba(128,128,128,.18);padding:.1em .3em;border-radius:4px}\n");
            c.Append("pre{background:rgba(128,128,128,.14);padding:12px 14px;border-radius:8px;overflow:auto;white-space:pre-wrap;word-wrap:break-word}\npre code{background:none;padding:0}\n");
            c.Append("ul,ol{padding-left:1.6em;margin:.4em 0}li.todo{list-style:none;margin-left:-1.4em}.chk{color:").Append(Pal.Hex(accent)).Append("}\n");
            c.Append("mark{background:#fde68a;color:inherit;border-radius:3px;padding:0 .1em}\n");
            c.Append("figure.drawing{margin:1em 0}figure.drawing > svg{max-width:100%;height:auto}\n");
            c.Append(".kanban{display:flex;flex-wrap:wrap;gap:12px;margin:1em 0}.kcol{flex:1 1 200px;min-width:200px;background:rgba(128,128,128,.12);border-radius:10px;padding:10px}\n");
            c.Append(".kcol h5{margin:0 0 8px;font-size:1em}.kcard{background:rgba(255,255,255,.55);border:1px solid rgba(128,128,128,.3);border-radius:8px;padding:8px 10px;margin:0 0 8px}\n");
            c.Append(".kcard.done .kt{text-decoration:line-through;opacity:.65}.klabel{display:inline-block;font-size:.75em;color:#fff;border-radius:999px;padding:0 .6em;margin-right:.4em}.kdue,.knote{font-size:.85em;opacity:.75;margin-top:2px}\n");
            c.Append(".unreadable{border:1px dashed rgba(128,128,128,.6);padding:12px;border-radius:8px;opacity:.7}\n");
            c.Append("@media print{html,body{background:#fff !important;color:#000 !important}main{max-width:none;padding:0}a{color:inherit}.kcol,.kcard,pre,figure{page-break-inside:avoid}}\n");
            return c.ToString();
        }

        static string Inline(Block b, Func<string, string> noteHref)
        {
            var sb = new StringBuilder();
            foreach (var run in b.Runs())
            {
                string s = BlockHtml.Esc(run.Key).Replace("\n", "<br/>");
                var st = run.Value;
                if (st.Code) s = "<code>" + s + "</code>";
                if (st.Bold) s = "<strong>" + s + "</strong>";
                if (st.Italic) s = "<em>" + s + "</em>";
                if (st.Strike) s = "<s>" + s + "</s>";
                if (st.Fore.HasValue) s = "<span style=\"color:" + Pal.Hex(st.Fore.Value) + "\">" + s + "</span>";
                if (st.Back.HasValue) s = "<mark style=\"background:" + Pal.Hex(st.Back.Value) + "\">" + s + "</mark>";
                if (st.Link != null)
                {
                    string href = null;
                    if (st.Link.StartsWith("[[") && st.Link.EndsWith("]]"))
                    {
                        var name = st.Link.Substring(2, st.Link.Length - 4); int bar = name.IndexOf('|'); if (bar >= 0) name = name.Substring(0, bar);
                        href = noteHref == null ? null : noteHref(name);
                    }
                    else href = BlockHtml.SafeHref(st.Link);
                    if (href != null) s = "<a href=\"" + BlockHtml.Esc(href) + "\">" + s + "</a>";
                }
                sb.Append(s);
            }
            return sb.ToString();
        }

        static string Drawing(Block b)
        {
            var m = b.GetModel();
            if (m == null) return "<div class=\"unreadable\">A drawing that Konbini couldn't read.</div>\n";
            string svg = m.ToSvg() ?? "";
            svg = Regex.Replace(svg, @"^\s*<\?xml[^>]*\?>\s*", "");
            svg = Regex.Replace(svg, @"<!DOCTYPE[^>]*>\s*", "");
            return "<figure class=\"drawing\">" + svg.Trim() + "</figure>\n";
        }

        static string Kanban(Block b)
        {
            var m = b.GetBoard();
            if (m == null) return "<pre class=\"raw\">" + BlockHtml.Esc(b.Data ?? "") + "</pre>\n";
            var sb = new StringBuilder("<div class=\"kanban\">\n");
            foreach (var col in m.Cols)
            {
                sb.Append("<div class=\"kcol\"><h5>").Append(BlockHtml.Esc(col.Name)).Append(" <span style=\"opacity:.6\">").Append(col.Cards.Count).Append("</span></h5>\n");
                foreach (var c in col.Cards)
                {
                    sb.Append("<div class=\"kcard").Append(c.Done ? " done" : "").Append("\">");
                    if (!string.IsNullOrEmpty(c.Label)) sb.Append("<span class=\"klabel\" style=\"background:").Append(Pal.Hex(KanbanModel.LabelColour(c.Label))).Append("\">").Append(BlockHtml.Esc(c.Label)).Append("</span>");
                    sb.Append("<span class=\"kt\">").Append(BlockHtml.Esc(c.Title)).Append("</span>");
                    if (!string.IsNullOrEmpty(c.Due)) sb.Append("<div class=\"kdue\">Due ").Append(BlockHtml.Esc(c.Due)).Append("</div>");
                    if (!string.IsNullOrEmpty(c.Notes)) sb.Append("<div class=\"knote\">").Append(BlockHtml.Esc(c.Notes).Replace("\n", "<br/>")).Append("</div>");
                    foreach (var it in c.Items) sb.Append("<div class=\"knote\">").Append(it.Done ? "&#9745; " : "&#9744; ").Append(BlockHtml.Esc(it.Text)).Append("</div>");
                    sb.Append("</div>\n");
                }
                sb.Append("</div>\n");
            }
            return sb.Append("</div>\n").ToString();
        }

        static string HtmlBlock(Block b, Color accent, Func<string, string> img)
        {
            var d = b.GetHtml();
            if (d == null) return "<div class=\"unreadable\">A block that Konbini couldn't read.</div>\n";
            return BlockHtml.Generate(d, accent, img) + "\n";
        }

        static string DataUri(string rel, Func<string, string> imagePath)
        {
            try
            {
                string safe = BlockHtml.SafeImage(rel); if (safe == null || imagePath == null) return null;
                string full = imagePath(safe);
                if (full == null || !File.Exists(full)) return null;
                var fi = new FileInfo(full); if (fi.Length > MaxImageBytes) return null;
                return "data:" + BlockHtml.MimeOf(full) + ";base64," + Convert.ToBase64String(File.ReadAllBytes(full));
            }
            catch (Exception) { return null; }
        }

        /// <summary>A file name for the note's export (no path characters).</summary>
        public static string FileName(string noteRel) { return Vault.SafeName(Path.GetFileNameWithoutExtension(noteRel ?? "Note")) + ".html"; }
    }
}
