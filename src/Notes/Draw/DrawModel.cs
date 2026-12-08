using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Konbini.Notes
{
    /// <summary>One thing on a drawing. Shapes and text use X,Y,W,H plus Rot; lines and arrows run from X,Y to X2,Y2 (or from/to a shape,
    /// which they then follow); strokes keep their smoothed points. Colours are "#rrggbb", "auto" (the note's text colour) or "" (none).</summary>
    public class DrawItem
    {
        public int Id;
        public string Type = "rect";   // stroke, rect, roundrect, ellipse, line, arrow, text
        public float X, Y, W, H, X2, Y2, Rot;
        public string Fill = "", Stroke = "auto";
        public float Sw = 2;
        public bool Hl;                // highlighter stroke
        public List<PointF> Pts = new List<PointF>();
        public string Text = "";
        public float Fs = 18;
        public int From, To;           // connector ends attached to shape ids (0 = free)

        public bool IsConnector { get { return Type == "line" || Type == "arrow"; } }
        public bool IsShape { get { return Type == "rect" || Type == "roundrect" || Type == "ellipse"; } }
        public bool IsStroke { get { return Type == "stroke"; } }
        public bool CanAttach { get { return IsShape || Type == "text"; } }
        public DrawItem Clone() { var c = (DrawItem)MemberwiseClone(); c.Pts = new List<PointF>(Pts); return c; }
    }

    /// <summary>A drawing: a canvas height and a list of items (list order = stacking order, last is on top).
    /// Stored as JSON in a konbini-drawing fence, and exported as SVG so other apps can show it.</summary>
    public class DrawModel
    {
        public string Id;
        public int Height = 320, Width = 780;
        public List<DrawItem> Items = new List<DrawItem>();

        public const int MinHeight = 120, MaxHeight = 2400;

        public DrawModel() { Id = Guid.NewGuid().ToString("N").Substring(0, 8); }

        public int NextId() { return Items.Count == 0 ? 1 : Items.Max(i => i.Id) + 1; }
        public DrawItem Find(int id) { return id == 0 ? null : Items.FirstOrDefault(i => i.Id == id); }

        public DrawModel Clone()
        {
            return new DrawModel { Id = Id, Height = Height, Width = Width, Items = Items.Select(i => i.Clone()).ToList() };
        }

        // ================= geometry =================

        public static PointF Centre(DrawItem s) { return new PointF(s.X + s.W / 2, s.Y + s.H / 2); }

        public static PointF RotateAround(PointF p, PointF c, double deg)
        {
            double a = deg * Math.PI / 180, cs = Math.Cos(a), sn = Math.Sin(a);
            double dx = p.X - c.X, dy = p.Y - c.Y;
            return new PointF((float)(c.X + dx * cs - dy * sn), (float)(c.Y + dx * sn + dy * cs));
        }

        /// <summary>Where a line from the shape's centre towards <paramref name="toward"/> leaves the shape's outline.</summary>
        public static PointF Anchor(DrawItem s, PointF toward)
        {
            var c = Centre(s);
            var q = RotateAround(toward, c, -s.Rot);
            double dx = q.X - c.X, dy = q.Y - c.Y;
            if (Math.Abs(dx) < 1e-6 && Math.Abs(dy) < 1e-6) return c;
            double hw = Math.Max(1, s.W / 2), hh = Math.Max(1, s.H / 2), t;
            if (s.Type == "ellipse") t = 1.0 / Math.Sqrt(dx * dx / (hw * hw) + dy * dy / (hh * hh));
            else t = Math.Min(Math.Abs(dx) < 1e-9 ? double.MaxValue : hw / Math.Abs(dx), Math.Abs(dy) < 1e-9 ? double.MaxValue : hh / Math.Abs(dy));
            return RotateAround(new PointF((float)(c.X + dx * t), (float)(c.Y + dy * t)), c, s.Rot);
        }

        /// <summary>The drawn end points of a line or arrow: attached ends sit on the outline of their shape, so they follow it.</summary>
        public void Ends(DrawItem c, out PointF a, out PointF b)
        {
            var pa = new PointF(c.X, c.Y); var pb = new PointF(c.X2, c.Y2);
            var f = c.From != 0 ? Find(c.From) : null; var t = c.To != 0 ? Find(c.To) : null;
            if (f != null && !f.CanAttach) f = null;
            if (t != null && !t.CanAttach) t = null;
            a = f != null ? Anchor(f, t != null ? Centre(t) : pb) : pa;
            b = t != null ? Anchor(t, f != null ? Centre(f) : pa) : pb;
        }

        public RectangleF Bounds(DrawItem it)
        {
            if (it.IsStroke)
            {
                if (it.Pts.Count == 0) return new RectangleF(it.X, it.Y, 1, 1);
                float x0 = it.Pts.Min(p => p.X), y0 = it.Pts.Min(p => p.Y), x1 = it.Pts.Max(p => p.X), y1 = it.Pts.Max(p => p.Y);
                return new RectangleF(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
            }
            if (it.IsConnector)
            {
                PointF a, b; Ends(it, out a, out b);
                float x0 = Math.Min(a.X, b.X), y0 = Math.Min(a.Y, b.Y);
                return new RectangleF(x0, y0, Math.Max(1, Math.Abs(a.X - b.X)), Math.Max(1, Math.Abs(a.Y - b.Y)));
            }
            return new RectangleF(it.X, it.Y, it.W, it.H);
        }

        static float DistToSegment(PointF p, PointF a, PointF b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
            double t = l2 < 1e-9 ? 0 : Math.Max(0, Math.Min(1, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2));
            double px = a.X + t * dx - p.X, py = a.Y + t * dy - p.Y;
            return (float)Math.Sqrt(px * px + py * py);
        }

        public bool Hit(DrawItem it, PointF p, float tol)
        {
            if (it.IsStroke)
            {
                float w = Math.Max(tol, (it.Hl ? HighlighterWidth(it.Sw) : it.Sw) / 2 + 3);
                if (it.Pts.Count == 1) return Math.Abs(it.Pts[0].X - p.X) <= w && Math.Abs(it.Pts[0].Y - p.Y) <= w;
                for (int i = 1; i < it.Pts.Count; i++) if (DistToSegment(p, it.Pts[i - 1], it.Pts[i]) <= w) return true;
                return false;
            }
            if (it.IsConnector)
            {
                PointF a, b; Ends(it, out a, out b);
                return DistToSegment(p, a, b) <= Math.Max(tol, it.Sw / 2 + 3);
            }
            var c = Centre(it);
            var q = RotateAround(p, c, -it.Rot);
            if (it.Type == "ellipse")
            {
                double hw = it.W / 2 + tol, hh = it.H / 2 + tol, dx = q.X - c.X, dy = q.Y - c.Y;
                return dx * dx / (hw * hw) + dy * dy / (hh * hh) <= 1;
            }
            return q.X >= it.X - tol && q.X <= it.X + it.W + tol && q.Y >= it.Y - tol && q.Y <= it.Y + it.H + tol;
        }

        /// <summary>The topmost item under the point.</summary>
        public DrawItem HitTest(PointF p, float tol, Func<DrawItem, bool> filter = null)
        {
            for (int i = Items.Count - 1; i >= 0; i--)
                if ((filter == null || filter(Items[i])) && Hit(Items[i], p, tol)) return Items[i];
            return null;
        }

        public static float HighlighterWidth(float sw) { return Math.Max(14, sw * 6); }

        /// <summary>Drops points closer than minDist, then rounds the corners with two passes of Chaikin's scheme.</summary>
        public static List<PointF> Smooth(List<PointF> raw, float minDist = 2f)
        {
            var pts = new List<PointF>();
            foreach (var p in raw)
                if (pts.Count == 0 || Math.Abs(p.X - pts[pts.Count - 1].X) + Math.Abs(p.Y - pts[pts.Count - 1].Y) >= minDist) pts.Add(p);
            if (pts.Count == 0 && raw.Count > 0) pts.Add(raw[0]);
            if (raw.Count > 1 && pts.Count > 0 && pts[pts.Count - 1] != raw[raw.Count - 1] && pts.Count > 1) pts[pts.Count - 1] = raw[raw.Count - 1];
            for (int pass = 0; pass < 2 && pts.Count > 2; pass++)
            {
                var o = new List<PointF> { pts[0] };
                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    var a = pts[i]; var b = pts[i + 1];
                    o.Add(new PointF(a.X * 0.75f + b.X * 0.25f, a.Y * 0.75f + b.Y * 0.25f));
                    o.Add(new PointF(a.X * 0.25f + b.X * 0.75f, a.Y * 0.25f + b.Y * 0.75f));
                }
                o.Add(pts[pts.Count - 1]);
                pts = o;
            }
            return pts.Select(p => new PointF((float)Math.Round(p.X, 1), (float)Math.Round(p.Y, 1))).ToList();
        }

        // ================= colours =================

        public static Color Col(string s, Color auto)
        {
            if (string.IsNullOrEmpty(s)) return Color.Transparent;
            if (s == "auto") return auto;
            if (s.Length == 7 && s[0] == '#')
            {
                int v;
                if (int.TryParse(s.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return Color.FromArgb(255, (v >> 16) & 255, (v >> 8) & 255, v & 255);
            }
            return auto;
        }

        public static string Hex(Color c) { return "#" + c.R.ToString("x2") + c.G.ToString("x2") + c.B.ToString("x2"); }

        // ================= JSON =================

        static string N(double v) { return Math.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture); }

        static string Q(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s ?? "")
            {
                if (c == '"') sb.Append("\\\""); else if (c == '\\') sb.Append("\\\\");
                else if (c == '\n') sb.Append("\\n"); else if (c == '\r') sb.Append("\\r"); else if (c == '\t') sb.Append("\\t");
                else if (c == '`' || c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));   // a backtick can't end the fence
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        public string ToJson()
        {
            var sb = new StringBuilder();
            sb.Append("{\"v\":1,\"id\":").Append(Q(Id)).Append(",\"width\":").Append(Width).Append(",\"height\":").Append(Height).Append(",\"items\":[");
            for (int k = 0; k < Items.Count; k++)
            {
                var it = Items[k];
                sb.Append(k == 0 ? "\n" : ",\n");
                sb.Append("{\"id\":").Append(it.Id).Append(",\"t\":").Append(Q(it.Type));
                if (it.IsStroke)
                {
                    sb.Append(",\"pts\":[").Append(string.Join(",", it.Pts.Select(p => N(p.X) + "," + N(p.Y)))).Append("]");
                    if (it.Hl) sb.Append(",\"hl\":true");
                }
                else if (it.IsConnector)
                {
                    sb.Append(",\"x\":").Append(N(it.X)).Append(",\"y\":").Append(N(it.Y)).Append(",\"x2\":").Append(N(it.X2)).Append(",\"y2\":").Append(N(it.Y2));
                    if (it.From != 0) sb.Append(",\"fromId\":").Append(it.From);
                    if (it.To != 0) sb.Append(",\"toId\":").Append(it.To);
                }
                else
                {
                    sb.Append(",\"x\":").Append(N(it.X)).Append(",\"y\":").Append(N(it.Y)).Append(",\"w\":").Append(N(it.W)).Append(",\"h\":").Append(N(it.H));
                    if (Math.Abs(it.Rot) > 0.05f) sb.Append(",\"rot\":").Append(N(it.Rot));
                    if (it.Type == "text") sb.Append(",\"text\":").Append(Q(it.Text)).Append(",\"fs\":").Append(N(it.Fs));
                }
                if (it.IsShape) sb.Append(",\"fill\":").Append(Q(it.Fill));
                sb.Append(",\"stroke\":").Append(Q(it.Stroke)).Append(",\"sw\":").Append(N(it.Sw));
                sb.Append("}");
            }
            sb.Append(Items.Count > 0 ? "\n]}" : "]}");
            return sb.ToString();
        }

        static double Num(object o, double def)
        {
            if (o == null) return def;
            try { return Convert.ToDouble(o, CultureInfo.InvariantCulture); } catch (Exception) { return def; }
        }

        /// <summary>Reads a drawing's JSON. Null if it isn't valid, so the editor can leave such a block alone instead of overwriting it.</summary>
        public static DrawModel Parse(string json)
        {
            try
            {
                var d = Konbini.Conversion.Json.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) as Dictionary<string, object>;
                if (d == null) return null;
                var m = new DrawModel();
                object v;
                if (d.TryGetValue("id", out v) && v != null && v.ToString().Length > 0) m.Id = v.ToString();
                d.TryGetValue("height", out v); m.Height = (int)Math.Max(MinHeight, Math.Min(MaxHeight, Num(v, 320)));
                d.TryGetValue("width", out v); m.Width = (int)Math.Max(100, Math.Min(4000, Num(v, 780)));
                var list = d.TryGetValue("items", out v) ? v as ArrayList : null;
                if (list != null)
                    foreach (var o in list)
                    {
                        var e = o as Dictionary<string, object>; if (e == null) continue;
                        var it = new DrawItem();
                        object x;
                        it.Id = (int)Num(e.TryGetValue("id", out x) ? x : null, m.NextId());
                        it.Type = e.TryGetValue("t", out x) && x != null ? x.ToString() : "rect";
                        if (!new[] { "stroke", "rect", "roundrect", "ellipse", "line", "arrow", "text" }.Contains(it.Type)) continue;
                        it.X = (float)Num(e.TryGetValue("x", out x) ? x : null, 0); it.Y = (float)Num(e.TryGetValue("y", out x) ? x : null, 0);
                        it.W = (float)Num(e.TryGetValue("w", out x) ? x : null, 0); it.H = (float)Num(e.TryGetValue("h", out x) ? x : null, 0);
                        it.X2 = (float)Num(e.TryGetValue("x2", out x) ? x : null, 0); it.Y2 = (float)Num(e.TryGetValue("y2", out x) ? x : null, 0);
                        it.Rot = (float)Num(e.TryGetValue("rot", out x) ? x : null, 0);
                        it.Fill = e.TryGetValue("fill", out x) && x != null ? x.ToString() : "";
                        it.Stroke = e.TryGetValue("stroke", out x) && x != null ? x.ToString() : "auto";
                        it.Sw = (float)Math.Max(0.5, Num(e.TryGetValue("sw", out x) ? x : null, 2));
                        it.Hl = e.TryGetValue("hl", out x) && x is bool && (bool)x;
                        it.Text = e.TryGetValue("text", out x) && x != null ? x.ToString() : "";
                        it.Fs = (float)Math.Max(6, Num(e.TryGetValue("fs", out x) ? x : null, 18));
                        it.From = (int)Num(e.TryGetValue("fromId", out x) ? x : null, 0); it.To = (int)Num(e.TryGetValue("toId", out x) ? x : null, 0);
                        var pts = e.TryGetValue("pts", out x) ? x as ArrayList : null;
                        if (pts != null) for (int i = 0; i + 1 < pts.Count; i += 2) it.Pts.Add(new PointF((float)Num(pts[i], 0), (float)Num(pts[i + 1], 0)));
                        if (it.IsStroke && it.Pts.Count == 0) continue;
                        m.Items.Add(it);
                    }
                return m;
            }
            catch (Exception) { return null; }
        }

        // ================= SVG =================

        static string Esc(string s) { return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;"); }

        static string SvgCol(string c, string auto) { return string.IsNullOrEmpty(c) ? "none" : c == "auto" ? auto : c; }

        /// <summary>The drawing as a standalone SVG picture (transparent background; "auto" colours become dark grey).</summary>
        public string ToSvg()
        {
            const string ink = "#1f2937";
            var sb = new StringBuilder();
            sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"").Append(Width).Append("\" height=\"").Append(Height).Append("\" viewBox=\"0 0 ").Append(Width).Append(' ').Append(Height).Append("\">\n");
            foreach (var it in Items)
            {
                string rot = Math.Abs(it.Rot) > 0.05f ? " transform=\"rotate(" + N(it.Rot) + " " + N(it.X + it.W / 2) + " " + N(it.Y + it.H / 2) + ")\"" : "";
                string stroke = SvgCol(it.Stroke, ink);
                switch (it.Type)
                {
                    case "stroke":
                        if (it.Pts.Count == 1)
                            sb.Append("<circle cx=\"").Append(N(it.Pts[0].X)).Append("\" cy=\"").Append(N(it.Pts[0].Y)).Append("\" r=\"").Append(N((it.Hl ? HighlighterWidth(it.Sw) : it.Sw) / 2)).Append("\" fill=\"").Append(stroke).Append("\"").Append(it.Hl ? " fill-opacity=\"0.4\"" : "").Append("/>\n");
                        else
                        {
                            sb.Append("<path d=\"M").Append(string.Join(" L", it.Pts.Select(p => N(p.X) + " " + N(p.Y)))).Append("\" fill=\"none\" stroke=\"").Append(stroke).Append("\" stroke-width=\"").Append(N(it.Hl ? HighlighterWidth(it.Sw) : it.Sw)).Append("\" stroke-linecap=\"").Append(it.Hl ? "butt" : "round").Append("\" stroke-linejoin=\"round\"");
                            if (it.Hl) sb.Append(" stroke-opacity=\"0.4\"");
                            sb.Append("/>\n");
                        }
                        break;
                    case "rect":
                    case "roundrect":
                        sb.Append("<rect x=\"").Append(N(it.X)).Append("\" y=\"").Append(N(it.Y)).Append("\" width=\"").Append(N(it.W)).Append("\" height=\"").Append(N(it.H)).Append("\"");
                        if (it.Type == "roundrect") sb.Append(" rx=\"").Append(N(Math.Min(16, Math.Min(it.W, it.H) / 4))).Append("\"");
                        sb.Append(" fill=\"").Append(SvgCol(it.Fill, ink)).Append("\" stroke=\"").Append(stroke).Append("\" stroke-width=\"").Append(N(it.Sw)).Append("\"").Append(rot).Append("/>\n");
                        break;
                    case "ellipse":
                        sb.Append("<ellipse cx=\"").Append(N(it.X + it.W / 2)).Append("\" cy=\"").Append(N(it.Y + it.H / 2)).Append("\" rx=\"").Append(N(it.W / 2)).Append("\" ry=\"").Append(N(it.H / 2))
                          .Append("\" fill=\"").Append(SvgCol(it.Fill, ink)).Append("\" stroke=\"").Append(stroke).Append("\" stroke-width=\"").Append(N(it.Sw)).Append("\"").Append(rot).Append("/>\n");
                        break;
                    case "line":
                    case "arrow":
                        {
                            PointF a, b; Ends(it, out a, out b);
                            sb.Append("<line x1=\"").Append(N(a.X)).Append("\" y1=\"").Append(N(a.Y)).Append("\" x2=\"").Append(N(b.X)).Append("\" y2=\"").Append(N(b.Y)).Append("\" stroke=\"").Append(stroke).Append("\" stroke-width=\"").Append(N(it.Sw)).Append("\" stroke-linecap=\"round\"/>\n");
                            if (it.Type == "arrow")
                            {
                                var h = ArrowHead(a, b, it.Sw);
                                sb.Append("<polygon points=\"").Append(string.Join(" ", h.Select(p => N(p.X) + "," + N(p.Y)))).Append("\" fill=\"").Append(stroke).Append("\"/>\n");
                            }
                            break;
                        }
                    case "text":
                        {
                            var lines = (it.Text ?? "").Split('\n');
                            sb.Append("<text x=\"").Append(N(it.X)).Append("\" y=\"").Append(N(it.Y + it.Fs)).Append("\" font-family=\"Segoe UI, Arial, sans-serif\" font-size=\"").Append(N(it.Fs)).Append("\" fill=\"").Append(stroke).Append("\" xml:space=\"preserve\"").Append(rot).Append(">");
                            for (int i = 0; i < lines.Length; i++)
                                sb.Append("<tspan x=\"").Append(N(it.X)).Append("\" dy=\"").Append(i == 0 ? "0" : N(it.Fs * 1.25)).Append("\">").Append(Esc(lines[i])).Append("</tspan>");
                            sb.Append("</text>\n");
                            break;
                        }
                }
            }
            return sb.Append("</svg>\n").ToString();
        }

        /// <summary>The three corners of an arrow head at the end (b) of a line from a.</summary>
        public static PointF[] ArrowHead(PointF a, PointF b, float sw)
        {
            double ang = Math.Atan2(b.Y - a.Y, b.X - a.X), len = 8 + sw * 2.5, spread = 0.45;
            return new[]
            {
                b,
                new PointF((float)(b.X - len * Math.Cos(ang - spread)), (float)(b.Y - len * Math.Sin(ang - spread))),
                new PointF((float)(b.X - len * Math.Cos(ang + spread)), (float)(b.Y - len * Math.Sin(ang + spread)))
            };
        }
    }
}
