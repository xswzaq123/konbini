using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace Konbini.Notes
{
    public enum DrawTool { Select, Pen, Highlighter, Eraser, Rect, RoundRect, Ellipse, Line, Arrow, Text }

    /// <summary>Colours the canvas is painted with (they follow the note's own colours).</summary>
    public struct DrawLook
    {
        public Color Ink, Page, Accent;
        public DrawLook(Color ink, Color page, Color accent) { Ink = ink; Page = page; Accent = accent; }
        public Color Mix(float t) { return Color.FromArgb((int)(Ink.R * (1 - t) + Page.R * t), (int)(Ink.G * (1 - t) + Page.G * t), (int)(Ink.B * (1 - t) + Page.B * t)); }
    }

    /// <summary>Painting of a drawing's items, shared by the editor and the read-only view.</summary>
    public static class DrawPainter
    {
        static readonly Bitmap measureBmp = new Bitmap(1, 1);

        public static float LineHeight(float fs) { return fs * 1.25f; }

        /// <summary>Size of a text item's text (px), without padding.</summary>
        static readonly System.Collections.Generic.Dictionary<float, Font> textFonts = new System.Collections.Generic.Dictionary<float, Font>();
        /// <summary>One shared font per pixel size (text items repaint often).</summary>
        static Font TextFont(float fs)
        {
            lock (textFonts)
            {
                Font f;
                if (!textFonts.TryGetValue(fs, out f)) textFonts[fs] = f = new Font("Segoe UI", fs, FontStyle.Regular, GraphicsUnit.Pixel);
                return f;
            }
        }

        public static SizeF MeasureText(string text, float fs)
        {
            var f = TextFont(fs);
            using (var g = Graphics.FromImage(measureBmp))
            using (var sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap })
            {
                float w = 0; var lines = (text ?? "").Split('\n');
                foreach (var l in lines) w = Math.Max(w, g.MeasureString(l.Length == 0 ? " " : l, f, 100000, sf).Width);
                return new SizeF(w, lines.Length * LineHeight(fs));
            }
        }

        public static void PaintItems(Graphics g, DrawModel m, DrawLook look, IEnumerable<DrawItem> items)
        {
            foreach (var it in items) PaintItem(g, m, it, look);
        }

        static Pen MakePen(Color c, float w) { return new Pen(c, w) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round }; }

        public static void PaintItem(Graphics g, DrawModel m, DrawItem it, DrawLook look)
        {
            var stroke = DrawModel.Col(it.Stroke, look.Ink);
            if (stroke.A == 0) stroke = look.Ink;
            var saved = g.Transform;
            try
            {
                switch (it.Type)
                {
                    case "stroke":
                        {
                            float w = it.Hl ? DrawModel.HighlighterWidth(it.Sw) : it.Sw;
                            var c = it.Hl ? Color.FromArgb(105, stroke) : stroke;
                            if (it.Pts.Count == 1)
                            {
                                using (var br = new SolidBrush(c)) g.FillEllipse(br, it.Pts[0].X - w / 2, it.Pts[0].Y - w / 2, w, w);
                                break;
                            }
                            using (var pen = MakePen(c, w))
                            using (var path = new GraphicsPath())
                            {
                                if (it.Hl) { pen.StartCap = LineCap.Flat; pen.EndCap = LineCap.Flat; }
                                path.AddLines(it.Pts.ToArray());
                                g.DrawPath(pen, path);
                            }
                            break;
                        }
                    case "rect":
                    case "roundrect":
                    case "ellipse":
                        {
                            var r = new RectangleF(it.X, it.Y, Math.Max(1, it.W), Math.Max(1, it.H));
                            var cen = DrawModel.Centre(it);
                            if (Math.Abs(it.Rot) > 0.05f) { g.TranslateTransform(cen.X, cen.Y); g.RotateTransform(it.Rot); g.TranslateTransform(-cen.X, -cen.Y); }
                            var fill = DrawModel.Col(it.Fill, look.Ink);
                            using (var pen = MakePen(stroke, it.Sw))
                            {
                                if (it.Type == "ellipse")
                                {
                                    if (fill.A > 0) using (var br = new SolidBrush(fill)) g.FillEllipse(br, r);
                                    g.DrawEllipse(pen, r);
                                }
                                else if (it.Type == "roundrect")
                                {
                                    using (var path = Theme.RoundRect(r, Math.Min(16, Math.Min(r.Width, r.Height) / 4)))
                                    {
                                        if (fill.A > 0) using (var br = new SolidBrush(fill)) g.FillPath(br, path);
                                        g.DrawPath(pen, path);
                                    }
                                }
                                else
                                {
                                    if (fill.A > 0) using (var br = new SolidBrush(fill)) g.FillRectangle(br, r);
                                    g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                                }
                            }
                            break;
                        }
                    case "line":
                    case "arrow":
                        {
                            PointF a, b; m.Ends(it, out a, out b);
                            var end = b;
                            PointF[] head = null;
                            if (it.Type == "arrow")
                            {
                                head = DrawModel.ArrowHead(a, b, it.Sw);
                                double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)), cut = Math.Min(len, 4 + it.Sw * 1.5);
                                if (len > 0.1) end = new PointF((float)(b.X - (b.X - a.X) / len * cut), (float)(b.Y - (b.Y - a.Y) / len * cut));
                            }
                            using (var pen = MakePen(stroke, it.Sw)) g.DrawLine(pen, a, end);
                            if (head != null) using (var br = new SolidBrush(stroke)) g.FillPolygon(br, head);
                            break;
                        }
                    case "text":
                        {
                            var cen = DrawModel.Centre(it);
                            if (Math.Abs(it.Rot) > 0.05f) { g.TranslateTransform(cen.X, cen.Y); g.RotateTransform(it.Rot); g.TranslateTransform(-cen.X, -cen.Y); }
                            var hint = g.TextRenderingHint; g.TextRenderingHint = TextRenderingHint.AntiAlias;
                            var f = TextFont(it.Fs);
                            using (var br = new SolidBrush(stroke))
                            using (var sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap })
                            {
                                var lines = (it.Text ?? "").Split('\n');
                                for (int i = 0; i < lines.Length; i++) g.DrawString(lines[i], f, br, it.X, it.Y + i * LineHeight(it.Fs), sf);
                            }
                            g.TextRenderingHint = hint;
                            break;
                        }
                }
            }
            finally { g.Transform = saved; saved.Dispose(); }
        }

        /// <summary>The card a drawing sits on: a faint panel with a border (accent while being edited).</summary>
        public static void PaintFrame(Graphics g, Rectangle area, DrawLook look, bool active)
        {
            using (var path = Theme.RoundRect(new RectangleF(area.X + 0.5f, area.Y + 0.5f, area.Width - 1, area.Height - 1), 6))
            {
                using (var br = new SolidBrush(look.Mix(0.965f))) g.FillPath(br, path);
                using (var p = new Pen(active ? look.Accent : look.Mix(0.8f), active ? 1.6f : 1f)) g.DrawPath(p, path);
            }
        }

        public static void PaintStatic(Graphics g, Rectangle area, DrawModel m, DrawLook look)
        {
            var sm = g.SmoothingMode; var clip = g.Clip;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PaintFrame(g, area, look, false);
            g.SetClip(area, CombineMode.Intersect);
            g.TranslateTransform(area.X, area.Y);
            PaintItems(g, m, look, m.Items);
            g.ResetTransform();
            g.Clip = clip; clip.Dispose(); g.SmoothingMode = sm;
        }
    }

    /// <summary>The editor for the drawing that is open for editing: tools, selection, a floating toolbar. It works on the model
    /// directly and tells its host (the note editor) when to snapshot for undo (BeginEdit) and when a step is done (Commit).</summary>
    public class DrawCanvas
    {
        public readonly Block Block;
        public readonly DrawModel M;
        public DrawTool Tool = DrawTool.Select;
        public int Selected;
        public static string Colour = "auto", FillColour = "";
        public static float Width = 2;

        public Action<string> BeginEdit;
        public Action Commit, Redraw, Resized;
        public Action<ContextMenuStrip, Point> ShowMenu;
        /// <summary>Shows a colour grid under the toolbar button (the host opens it as a popup).</summary>
        public Action<ColourGrid, Point> ShowGrid;
        public Func<Color?> PickColour;
        public Action<string> Tip;
        public Rectangle Area;           // the canvas in the host's client coordinates; the host sets it before each call
        DrawLook look;

        enum Drag { None, Create, Move, Resize, Rotate, EndPoint, Pen, Erase, Height }
        Drag drag;
        PointF down, last;
        DrawItem start;                  // the selected item as it was when the drag began
        DrawItem temp;                   // item being created (not in the model yet)
        string handle;
        int endIndex, snapId, startFrom, startTo, startHeight;
        bool began, moved;
        int editId;                      // text item being typed into
        bool editTemp;                   // ... which isn't in the model until the first character

        public DrawCanvas(Block b, DrawModel m) { Block = b; M = m; }

        public bool Gesturing { get { return drag != Drag.None; } }
        public bool Editing { get { return editId != 0 || editTemp; } }
        public DrawItem SelectedItem { get { return M.Find(Selected); } }

        // ----- steps -----

        void Begin(string kind = null) { if (!began) { began = true; if (BeginEdit != null) BeginEdit(kind); } }
        void End() { if (began) { began = false; M.Width = Math.Max(100, Area.Width); if (Commit != null) Commit(); } else if (Redraw != null) Redraw(); }

        PointF ToCanvas(Point client) { return new PointF(client.X - Area.X, client.Y - Area.Y); }

        // ================= toolbar =================

        class Btn { public string Id, Tip; public Rectangle R; }
        List<Btn> bar = new List<Btn>(); Rectangle barRect; int barWidth = -1;
        string hoverBtn;

        static readonly string[][] ToolButtons =
        {
            new[] { "tool:Select", "Select and move (V)" }, new[] { "tool:Pen", "Pen" }, new[] { "tool:Highlighter", "Highlighter" }, new[] { "tool:Eraser", "Eraser" },
            new[] { "tool:Rect", "Rectangle" }, new[] { "tool:RoundRect", "Rounded rectangle" }, new[] { "tool:Ellipse", "Circle / ellipse" },
            new[] { "tool:Line", "Line" }, new[] { "tool:Arrow", "Arrow (snaps to shapes and follows them)" }, new[] { "tool:Text", "Text" }
        };

        void LayoutBar()
        {
            if (barWidth == Area.Width && bar.Count > 0) return;
            barWidth = Area.Width;
            bar = new List<Btn>();
            int pad = 6, x = pad, y = pad, rowH = 28, maxX = Math.Max(120, Area.Width - 16 - pad), right = 0;
            Action<string, string, int> add = (id, tip, w) =>
            {
                if (x + w > maxX && x > pad) { x = pad; y += rowH + 2; }
                bar.Add(new Btn { Id = id, Tip = tip, R = new Rectangle(x, y, w, rowH) });
                x += w + 2; right = Math.Max(right, x);
            };
            foreach (var t in ToolButtons) add(t[0], t[1], 28);
            x += 6;
            add("colour", "Line and text colour", 28); add("fill", "Fill colour", 28); add("width", "Line width and text size", 40);
            x += 6;
            add("front", "Bring to front", 50); add("back", "Send to back", 44); add("delete", "Delete the selected item (Delete)", 56);
            int h = bar.Max(b => b.R.Bottom) + pad;
            barRect = new Rectangle(8, 8, right + pad - 2, h);
            foreach (var b in bar) b.R.Offset(barRect.X, barRect.Y);
        }

        Btn BarAt(PointF p)
        {
            LayoutBar();
            foreach (var b in bar) if (b.R.Contains((int)p.X, (int)p.Y)) return b;
            return null;
        }

        bool OverBar(PointF p) { LayoutBar(); return barRect.Contains((int)p.X, (int)p.Y); }

        Rectangle GripRect() { return new Rectangle(Area.Width / 2 - 24, Area.Height - 10, 48, 10); }

        // ================= painting =================

        public void Paint(Graphics g, Rectangle area, DrawLook lk)
        {
            Area = area; look = lk;
            var sm = g.SmoothingMode; var clip = g.Clip;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            DrawPainter.PaintFrame(g, area, lk, true);
            g.SetClip(area, CombineMode.Intersect);
            g.TranslateTransform(area.X, area.Y);
            DrawPainter.PaintItems(g, M, lk, M.Items);
            if (temp != null) DrawPainter.PaintItem(g, M, temp, lk);
            // the snap target of a connector being drawn or dragged
            if (snapId != 0)
            {
                var s = M.Find(snapId);
                if (s != null) using (var p = new Pen(lk.Accent, 2) { DashStyle = DashStyle.Dash }) { var r = M.Bounds(s); r.Inflate(5, 5); g.DrawRectangle(p, r.X, r.Y, r.Width, r.Height); }
            }
            PaintSelection(g);
            PaintEditCaret(g);
            PaintGrip(g);
            PaintBar(g);
            g.ResetTransform();
            g.Clip = clip; clip.Dispose(); g.SmoothingMode = sm;
        }

        void PaintEditCaret(Graphics g)
        {
            if (!Editing) return;
            var t = editTemp ? temp : M.Find(editId);
            if (t == null) return;
            var lines = (t.Text ?? "").Split('\n');
            float lh = DrawPainter.LineHeight(t.Fs), w = DrawPainter.MeasureText(lines[lines.Length - 1], t.Fs).Width;
            float x = t.X + (lines[lines.Length - 1].Length == 0 ? 0 : w), y = t.Y + (lines.Length - 1) * lh;
            using (var p = new Pen(look.Accent, 1.5f)) g.DrawLine(p, x + 1, y + 1, x + 1, y + lh - 1);
            using (var p = new Pen(look.Accent, 1) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, t.X - 3, t.Y - 2, Math.Max(24, t.W) + 6, Math.Max(lh, t.H) + 4);
        }

        void PaintGrip(Graphics g)
        {
            var r = GripRect();
            g.FillRoundedGrip(r);
        }

        void PaintBar(Graphics g)
        {
            LayoutBar();
            using (var path = Theme.RoundRect(barRect, 8))
            {
                using (var br = new SolidBrush(Color.FromArgb(240, look.Page))) g.FillPath(br, path);
                using (var p = new Pen(look.Mix(0.75f))) g.DrawPath(p, path);
            }
            foreach (var b in bar)
            {
                bool on = b.Id == "tool:" + Tool, hover = b.Id == hoverBtn;
                if (on || hover)
                    using (var path = Theme.RoundRect(b.R, 5))
                    using (var br = new SolidBrush(on ? Color.FromArgb(on ? 60 : 30, look.Accent) : look.Mix(0.9f))) g.FillPath(br, path);
                var ink = on ? look.Accent : look.Ink;
                bool enabled = !(b.Id == "front" || b.Id == "back" || b.Id == "delete") || SelectedItem != null;
                if (!enabled) ink = look.Mix(0.6f);
                PaintButton(g, b, ink);
            }
        }

        static readonly Font TFont = new Font("Georgia", 12.5f, FontStyle.Bold);

        // TextRenderer ignores the canvas's translate transform, so the toolbar's labels use DrawString
        static void Label(Graphics g, string text, Font f, Rectangle r, Color c)
        {
            var hint = g.TextRenderingHint; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var br = new SolidBrush(c))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(text, f, br, new RectangleF(r.X, r.Y, r.Width, r.Height), sf);
            g.TextRenderingHint = hint;
        }

        void PaintButton(Graphics g, Btn b, Color ink)
        {
            var r = b.R; float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            using (var pen = new Pen(ink, 1.6f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var br = new SolidBrush(ink))
            {
                switch (b.Id)
                {
                    case "tool:Select":
                        g.FillPolygon(br, new[] { new PointF(cx - 5, cy - 7), new PointF(cx - 5, cy + 6), new PointF(cx - 1.5f, cy + 2.5f), new PointF(cx + 1.5f, cy + 8), new PointF(cx + 3.5f, cy + 7), new PointF(cx + 0.5f, cy + 1.5f), new PointF(cx + 5, cy + 1) });
                        break;
                    case "tool:Pen":
                        g.DrawBezier(pen, cx - 8, cy + 5, cx - 4, cy - 9, cx + 2, cy + 9, cx + 8, cy - 5); break;
                    case "tool:Highlighter":
                        using (var hp = new Pen(Color.FromArgb(150, 250, 204, 21), 7) { StartCap = LineCap.Flat, EndCap = LineCap.Flat }) g.DrawLine(hp, cx - 8, cy + 3, cx + 8, cy - 3);
                        g.DrawLine(pen, cx - 8, cy + 8, cx + 8, cy + 8); break;
                    case "tool:Eraser":
                        {
                            var rr = new[] { new PointF(cx - 8, cy + 1), new PointF(cx - 1, cy - 6), new PointF(cx + 8, cy + 3), new PointF(cx + 1, cy + 10) };
                            g.DrawPolygon(pen, rr); g.DrawLine(pen, cx - 4, cy + 5, cx + 4.5f, cy - 2.5f); break;
                        }
                    case "tool:Rect": g.DrawRectangle(pen, cx - 8, cy - 6, 16, 12); break;
                    case "tool:RoundRect": using (var p = Theme.RoundRect(new RectangleF(cx - 8, cy - 6, 16, 12), 4)) g.DrawPath(pen, p); break;
                    case "tool:Ellipse": g.DrawEllipse(pen, cx - 8, cy - 7, 16, 14); break;
                    case "tool:Line": g.DrawLine(pen, cx - 8, cy + 7, cx + 8, cy - 7); break;
                    case "tool:Arrow":
                        g.DrawLine(pen, cx - 8, cy + 7, cx + 6, cy - 6);
                        g.FillPolygon(br, DrawModel.ArrowHead(new PointF(cx - 8, cy + 7), new PointF(cx + 8, cy - 8), 1.5f)); break;
                    case "tool:Text":
                        Label(g, "T", TFont, r, ink); break;
                    case "colour":
                        {
                            var c = DrawModel.Col(SelectedItem != null && SelectedItem.Stroke != null ? SelectedItem.Stroke : Colour, look.Ink); if (c.A == 0) c = look.Ink;
                            using (var cb = new SolidBrush(c)) g.FillEllipse(cb, cx - 8, cy - 8, 16, 16);
                            using (var p = new Pen(look.Mix(0.5f))) g.DrawEllipse(p, cx - 8, cy - 8, 16, 16);
                            break;
                        }
                    case "fill":
                        {
                            var it = SelectedItem; string f = it != null && it.IsShape ? it.Fill : FillColour;
                            var c = DrawModel.Col(f, look.Ink);
                            if (c.A > 0) using (var cb = new SolidBrush(c)) g.FillRectangle(cb, cx - 7, cy - 7, 14, 14);
                            using (var p = new Pen(look.Mix(0.5f))) g.DrawRectangle(p, cx - 7, cy - 7, 14, 14);
                            if (c.A == 0) using (var p = new Pen(Color.FromArgb(220, 38, 38), 1.4f)) g.DrawLine(p, cx - 7, cy + 7, cx + 7, cy - 7);
                            break;
                        }
                    case "width":
                        {
                            float w = SelectedItem != null ? SelectedItem.Sw : Width;
                            using (var p = new Pen(ink, Math.Max(1, Math.Min(8, w))) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(p, cx - 12, cy, cx + 6, cy);
                            g.FillPolygon(br, new[] { new PointF(cx + 11, cy - 2), new PointF(cx + 16, cy - 2), new PointF(cx + 13.5f, cy + 2) });
                            break;
                        }
                    case "front": Label(g, "Front", Theme.Small, r, ink); break;
                    case "back": Label(g, "Back", Theme.Small, r, ink); break;
                    case "delete": Label(g, "Delete", Theme.Small, r, SelectedItem != null ? Theme.Danger : ink); break;
                }
            }
        }

        // ----- selection frame and handles -----

        /// <summary>The frame handles are placed on, in the item's own (unrotated) space, and its rotation.</summary>
        bool Frame(DrawItem it, out RectangleF r, out float rot)
        {
            rot = 0;
            if (it.IsConnector) { r = M.Bounds(it); return false; }
            r = M.Bounds(it);
            if (it.IsStroke) { r.Inflate(4, 4); return true; }
            rot = it.Rot; r.Inflate(it.Type == "text" ? 4 : 2, it.Type == "text" ? 3 : 2); return true;
        }

        static readonly string[] Handles = { "nw", "n", "ne", "e", "se", "s", "sw", "w" };

        static void HandleDir(string h, out int hx, out int hy)
        {
            hx = h.Contains("e") ? 1 : h.Contains("w") ? -1 : 0;
            hy = h.Contains("s") ? 1 : h.Contains("n") ? -1 : 0;
        }

        PointF HandlePos(RectangleF r, float rot, string h)
        {
            int hx, hy;
            if (h == "rot") { hx = 0; hy = -1; }
            else HandleDir(h, out hx, out hy);
            var c = new PointF(r.X + r.Width / 2, r.Y + r.Height / 2);
            var p = new PointF(c.X + hx * r.Width / 2, c.Y + hy * r.Height / 2 - (h == "rot" ? 22 : 0));
            return DrawModel.RotateAround(p, c, rot);
        }

        void PaintSelection(Graphics g)
        {
            var it = SelectedItem; if (it == null || Editing) return;
            using (var accent = new Pen(look.Accent, 1.4f))
            using (var fillB = new SolidBrush(look.Page))
            {
                if (it.IsConnector)
                {
                    PointF a, b; M.Ends(it, out a, out b);
                    foreach (var pt in new[] { a, b }) { g.FillEllipse(fillB, pt.X - 5, pt.Y - 5, 10, 10); g.DrawEllipse(accent, pt.X - 5, pt.Y - 5, 10, 10); }
                    return;
                }
                RectangleF r; float rot; Frame(it, out r, out rot);
                var c = new PointF(r.X + r.Width / 2, r.Y + r.Height / 2);
                var saved = g.Transform;
                g.TranslateTransform(c.X, c.Y); g.RotateTransform(rot); g.TranslateTransform(-c.X, -c.Y);
                using (var dp = new Pen(look.Accent, 1) { DashStyle = DashStyle.Dash }) g.DrawRectangle(dp, r.X, r.Y, r.Width, r.Height);
                g.Transform = saved; saved.Dispose();
                if (!it.IsStroke) { var tp = HandlePos(r, rot, "n"); var rp = HandlePos(r, rot, "rot"); g.DrawLine(accent, tp, rp); g.FillEllipse(fillB, rp.X - 5, rp.Y - 5, 10, 10); g.DrawEllipse(accent, rp.X - 5, rp.Y - 5, 10, 10); }
                foreach (var h in Handles)
                {
                    var p = HandlePos(r, rot, h);
                    g.FillRectangle(fillB, p.X - 4, p.Y - 4, 8, 8); g.DrawRectangle(accent, p.X - 4, p.Y - 4, 8, 8);
                }
            }
        }

        string HandleAt(DrawItem it, PointF p, out int endIdx)
        {
            endIdx = -1;
            if (it.IsConnector)
            {
                PointF a, b; M.Ends(it, out a, out b);
                if (Dist(p, b) <= 8) { endIdx = 1; return "end"; }
                if (Dist(p, a) <= 8) { endIdx = 0; return "end"; }
                return null;
            }
            RectangleF r; float rot; Frame(it, out r, out rot);
            if (!it.IsStroke && Dist(p, HandlePos(r, rot, "rot")) <= 8) return "rot";
            foreach (var h in Handles) if (Dist(p, HandlePos(r, rot, h)) <= 7) return h;
            return null;
        }

        static float Dist(PointF a, PointF b) { return (float)Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)); }

        // ================= mouse =================

        public Cursor CursorAt(Point client)
        {
            var p = ToCanvas(client);
            if (OverBar(p)) return Cursors.Default;
            if (GripRect().Contains((int)p.X, (int)p.Y)) return Cursors.SizeNS;
            if (Editing) return Cursors.IBeam;
            if (Tool == DrawTool.Select)
            {
                var sel = SelectedItem;
                int ei;
                if (sel != null && HandleAt(sel, p, out ei) != null) return Cursors.Cross;
                return M.HitTest(p, 3) != null ? Cursors.SizeAll : Cursors.Default;
            }
            return Tool == DrawTool.Text ? Cursors.IBeam : Cursors.Cross;
        }

        public void Hover(Point client)
        {
            var p = ToCanvas(client);
            var b = BarAt(p);
            string id = b == null ? null : b.Id;
            if (id != hoverBtn) { hoverBtn = id; if (Tip != null) Tip(b == null ? "" : b.Tip); if (Redraw != null) Redraw(); }
        }

        DrawItem ShapeAt(PointF p, int exclude) { return M.HitTest(p, 3, i => i.CanAttach && i.Id != exclude); }

        public bool MouseDown(Point client, Keys mods, bool dbl)
        {
            var p = ToCanvas(client);
            hoverBtn = null;
            var btn = BarAt(p);
            if (btn != null) { FinishText(); BarClick(btn); return true; }
            if (OverBar(p)) return true;
            if (GripRect().Contains((int)p.X, (int)p.Y)) { FinishText(); drag = Drag.Height; down = p; startHeight = M.Height; return true; }
            // clicking away from the text being typed ends it
            if (Editing)
            {
                var cur = editTemp ? temp : M.Find(editId);
                if (cur != null && M.Hit(cur, p, 4)) return true;
                FinishText();
            }
            down = last = p; moved = false; snapId = 0; began = false;
            switch (Tool)
            {
                case DrawTool.Select:
                    {
                        var sel = SelectedItem;
                        if (sel != null)
                        {
                            int ei; var h = HandleAt(sel, p, out ei);
                            if (h != null)
                            {
                                start = sel.Clone(); handle = h; endIndex = ei;
                                if (h == "rot") drag = Drag.Rotate; else if (h == "end") { drag = Drag.EndPoint; } else drag = Drag.Resize;
                                return true;
                            }
                        }
                        var hit = M.HitTest(p, 3);
                        Selected = hit == null ? 0 : hit.Id;
                        if (hit != null)
                        {
                            if (dbl && hit.Type == "text") { StartTextEdit(hit); return true; }
                            start = hit.Clone(); startFrom = hit.From; startTo = hit.To;
                            if (hit.IsConnector) { PointF a, b; M.Ends(hit, out a, out b); start.X = a.X; start.Y = a.Y; start.X2 = b.X; start.Y2 = b.Y; start.From = start.To = 0; }
                            drag = Drag.Move;
                        }
                        if (Redraw != null) Redraw();
                        return true;
                    }
                case DrawTool.Pen:
                case DrawTool.Highlighter:
                    temp = new DrawItem { Type = "stroke", Stroke = Colour, Sw = Width, Hl = Tool == DrawTool.Highlighter };
                    temp.Pts.Add(p); drag = Drag.Pen; Selected = 0; return true;
                case DrawTool.Eraser:
                    drag = Drag.Erase; Selected = 0; EraseAt(p); return true;
                case DrawTool.Text:
                    {
                        var hit = M.HitTest(p, 3, i => i.Type == "text");
                        if (hit != null) { Selected = hit.Id; StartTextEdit(hit); return true; }
                        temp = new DrawItem { Type = "text", X = p.X, Y = p.Y, Stroke = Colour, Fs = TextSize(Width), Text = "" };
                        temp.W = 24; temp.H = DrawPainter.LineHeight(temp.Fs);
                        editTemp = true; Selected = 0; if (Redraw != null) Redraw();
                        return true;
                    }
                default:
                    {
                        string type = Tool == DrawTool.Rect ? "rect" : Tool == DrawTool.RoundRect ? "roundrect" : Tool == DrawTool.Ellipse ? "ellipse" : Tool == DrawTool.Line ? "line" : "arrow";
                        temp = new DrawItem { Type = type, X = p.X, Y = p.Y, X2 = p.X, Y2 = p.Y, Stroke = Colour, Fill = FillColour, Sw = Width };
                        if (temp.IsConnector) { var s = ShapeAt(p, 0); if (s != null) temp.From = s.Id; }
                        drag = Drag.Create; Selected = 0; return true;
                    }
            }
        }

        public static float TextSize(float sw) { return 12 + sw * 3; }

        public void MouseMove(Point client, MouseButtons buttons, Keys mods)
        {
            if (drag == Drag.None) return;
            var p = ToCanvas(client);
            bool shift = (mods & Keys.Shift) != 0;
            if (!moved && Dist(p, down) < 3 && drag != Drag.Pen && drag != Drag.Height) return;
            moved = true;
            switch (drag)
            {
                case Drag.Pen: temp.Pts.Add(p); break;
                case Drag.Erase: EraseAt(p); break;
                case Drag.Height:
                    {
                        int h = (int)Math.Max(DrawModel.MinHeight, Math.Min(DrawModel.MaxHeight, startHeight + (p.Y - down.Y)));
                        if (h != M.Height) { Begin(); M.Height = h; if (Resized != null) Resized(); }
                        break;
                    }
                case Drag.Create:
                    {
                        if (temp.IsConnector)
                        {
                            float x2 = p.X, y2 = p.Y;
                            if (shift) SnapAngle(temp.X, temp.Y, ref x2, ref y2);
                            temp.X2 = x2; temp.Y2 = y2;
                            var s = ShapeAt(new PointF(x2, y2), temp.From);
                            temp.To = s == null ? 0 : s.Id; snapId = temp.To != 0 ? temp.To : temp.From;
                        }
                        else
                        {
                            float dx = p.X - down.X, dy = p.Y - down.Y;
                            if (shift) { float s = Math.Max(Math.Abs(dx), Math.Abs(dy)); dx = dx < 0 ? -s : s; dy = dy < 0 ? -s : s; }
                            temp.X = Math.Min(down.X, down.X + dx); temp.Y = Math.Min(down.Y, down.Y + dy); temp.W = Math.Abs(dx); temp.H = Math.Abs(dy);
                        }
                        break;
                    }
                case Drag.Move:
                    {
                        var it = SelectedItem; if (it == null) break;
                        Begin();
                        float dx = p.X - down.X, dy = p.Y - down.Y;
                        if (shift) { if (Math.Abs(dx) > Math.Abs(dy)) dy = 0; else dx = 0; }
                        ApplyMove(it, start, dx, dy);
                        break;
                    }
                case Drag.Resize: { var it = SelectedItem; if (it == null) break; Begin(); ApplyResize(it, p, shift); break; }
                case Drag.Rotate:
                    {
                        var it = SelectedItem; if (it == null) break; Begin();
                        var c = DrawModel.Centre(start);
                        double ang = Math.Atan2(p.Y - c.Y, p.X - c.X) * 180 / Math.PI + 90;
                        if (shift) ang = Math.Round(ang / 15) * 15;
                        while (ang > 180) ang -= 360; while (ang < -180) ang += 360;
                        it.Rot = (float)ang; break;
                    }
                case Drag.EndPoint:
                    {
                        var it = SelectedItem; if (it == null) break; Begin();
                        float px = p.X, py = p.Y;
                        // the other end, for the angle snap
                        PointF a, b; M.Ends(start, out a, out b);
                        if (shift) { var o = endIndex == 0 ? b : a; SnapAngle(o.X, o.Y, ref px, ref py); }
                        var s = ShapeAt(new PointF(px, py), it.Id);
                        if (endIndex == 0) { it.X = px; it.Y = py; it.From = s == null ? 0 : s.Id; snapId = it.From; }
                        else { it.X2 = px; it.Y2 = py; it.To = s == null ? 0 : s.Id; snapId = it.To; }
                        // keep the other end where it was drawn (it may have been attached; attachment stays)
                        break;
                    }
            }
            last = p;
            if (Redraw != null) Redraw();
        }

        static void SnapAngle(float ox, float oy, ref float x, ref float y)
        {
            double ang = Math.Atan2(y - oy, x - ox), len = Math.Sqrt((x - ox) * (x - ox) + (y - oy) * (y - oy));
            ang = Math.Round(ang / (Math.PI / 12)) * (Math.PI / 12);
            x = (float)(ox + len * Math.Cos(ang)); y = (float)(oy + len * Math.Sin(ang));
        }

        public void MouseUp(Point client, Keys mods)
        {
            var d = drag; drag = Drag.None; snapId = 0;
            switch (d)
            {
                case Drag.Pen:
                    {
                        var t = temp; temp = null;
                        if (t != null && t.Pts.Count > 0)
                        {
                            Begin();
                            t.Pts = DrawModel.Smooth(t.Pts); t.Id = M.NextId(); M.Items.Add(t);
                        }
                        End(); break;
                    }
                case Drag.Create:
                    {
                        var t = temp; temp = null;
                        if (t == null) { End(); break; }
                        bool tiny = t.IsConnector ? Dist(new PointF(t.X, t.Y), new PointF(t.X2, t.Y2)) < 6 : t.W < 4 && t.H < 4;
                        if (tiny && t.IsConnector) { Redraw(); break; }
                        if (tiny) { t.W = t.Type == "ellipse" ? 90 : 110; t.H = t.Type == "ellipse" ? 90 : 70; t.X = down.X - t.W / 2; t.Y = down.Y - t.H / 2; }
                        if (t.IsConnector && t.From != 0 && t.From == t.To) t.To = 0;
                        Begin();
                        t.Id = M.NextId(); M.Items.Add(t); Selected = t.Id; Tool = DrawTool.Select;
                        End(); break;
                    }
                case Drag.Move:
                case Drag.Resize:
                case Drag.Rotate:
                case Drag.EndPoint:
                case Drag.Erase:
                case Drag.Height:
                    End(); break;
                default: if (Redraw != null) Redraw(); break;
            }
            began = false;
        }

        // ----- item transforms -----

        void ApplyMove(DrawItem it, DrawItem s, float dx, float dy)
        {
            if (it.IsStroke) { for (int i = 0; i < it.Pts.Count; i++) it.Pts[i] = new PointF(s.Pts[i].X + dx, s.Pts[i].Y + dy); }
            else if (it.IsConnector) { it.X = s.X + dx; it.Y = s.Y + dy; it.X2 = s.X2 + dx; it.Y2 = s.Y2 + dy; it.From = it.To = 0; }
            else { it.X = s.X + dx; it.Y = s.Y + dy; }
        }

        void ApplyResize(DrawItem it, PointF m, bool keepAspect)
        {
            RectangleF r; float rot;
            var sb = M.Bounds(start);
            // the frame of the item as it was when the drag began
            var saveItem = start; r = sb; rot = start.IsStroke ? 0 : start.Rot;
            int hx, hy; HandleDir(handle, out hx, out hy);
            var c = new PointF(r.X + r.Width / 2, r.Y + r.Height / 2);
            double a = rot * Math.PI / 180, ux = Math.Cos(a), uy = Math.Sin(a), vx = -Math.Sin(a), vy = Math.Cos(a);
            // fixed point: opposite the handle, in world space
            var opp = DrawModel.RotateAround(new PointF(c.X - hx * r.Width / 2, c.Y - hy * r.Height / 2), c, rot);
            double wx = m.X - opp.X, wy = m.Y - opp.Y;
            double lw = wx * ux + wy * uy, lh = wx * vx + wy * vy;
            double nw = hx != 0 ? Math.Max(8, hx * lw) : r.Width, nh = hy != 0 ? Math.Max(8, hy * lh) : r.Height;
            if (keepAspect && hx != 0 && hy != 0)
            {
                double s = Math.Max(nw / r.Width, nh / r.Height); nw = r.Width * s; nh = r.Height * s;
            }
            var nc = new PointF((float)(opp.X + ux * hx * nw / 2 + vx * hy * nh / 2), (float)(opp.Y + uy * hx * nw / 2 + vy * hy * nh / 2));
            if (it.IsStroke)
            {
                // scale the points inside the new box (strokes aren't rotated)
                float nx = (float)(nc.X - nw / 2), ny = (float)(nc.Y - nh / 2);
                for (int i = 0; i < it.Pts.Count; i++)
                {
                    float fx = r.Width < 0.5f ? 0.5f : (start.Pts[i].X - r.X) / r.Width, fy = r.Height < 0.5f ? 0.5f : (start.Pts[i].Y - r.Y) / r.Height;
                    it.Pts[i] = new PointF(nx + fx * (float)nw, ny + fy * (float)nh);
                }
                return;
            }
            it.X = (float)(nc.X - nw / 2); it.Y = (float)(nc.Y - nh / 2); it.W = (float)nw; it.H = (float)nh;
            if (it.Type == "text") it.Fs = Math.Max(8, Math.Min(200, start.Fs * (float)(nh / Math.Max(1, start.H))));
        }

        // ----- erasing, deleting, ordering -----

        void EraseAt(PointF p)
        {
            var hit = M.HitTest(p, 4);
            if (hit == null) return;
            Begin(); Remove(hit);
            if (Redraw != null) Redraw();
        }

        /// <summary>Removes an item; lines attached to it keep the ends where they were drawn.</summary>
        void Remove(DrawItem it)
        {
            foreach (var c in M.Items.Where(i => i.IsConnector && (i.From == it.Id || i.To == it.Id)).ToList())
            {
                PointF a, b; M.Ends(c, out a, out b);
                c.X = a.X; c.Y = a.Y; c.X2 = b.X; c.Y2 = b.Y;
                if (c.From == it.Id) c.From = 0;
                if (c.To == it.Id) c.To = 0;
            }
            M.Items.Remove(it);
            if (Selected == it.Id) Selected = 0;
        }

        public void DeleteSelected()
        {
            var it = SelectedItem; if (it == null) return;
            Begin(); Remove(it); End();
        }

        public void ToFront() { var it = SelectedItem; if (it == null || M.Items.Last() == it) return; Begin(); M.Items.Remove(it); M.Items.Add(it); End(); }
        public void ToBack() { var it = SelectedItem; if (it == null || M.Items.First() == it) return; Begin(); M.Items.Remove(it); M.Items.Insert(0, it); End(); }

        /// <summary>Applies a look to the selected item (and remembers it for the next one).</summary>
        public void SetStyle(string stroke, string fill, float? width)
        {
            if (stroke != null) Colour = stroke;
            if (fill != null) FillColour = fill;
            if (width.HasValue) Width = width.Value;
            var it = SelectedItem;
            if (it == null) { if (Redraw != null) Redraw(); return; }
            Begin();
            if (stroke != null) it.Stroke = stroke;
            if (fill != null && it.IsShape) it.Fill = fill;
            if (width.HasValue)
            {
                it.Sw = width.Value;
                if (it.Type == "text") { it.Fs = TextSize(width.Value); Remeasure(it); }
            }
            End();
        }

        /// <summary>Adds an item through the same undo path as the mouse (also used by tests).</summary>
        public DrawItem Add(DrawItem it)
        {
            Begin(); it.Id = M.NextId(); M.Items.Add(it); End(); return it;
        }

        public void Nudge(DrawItem it, float dx, float dy)
        {
            Begin();
            var s = it.Clone();
            if (it.IsConnector) { PointF a, b; M.Ends(it, out a, out b); s.X = a.X; s.Y = a.Y; s.X2 = b.X; s.Y2 = b.Y; }
            ApplyMove(it, s, dx, dy);
            End();
        }

        // ================= text =================

        void StartTextEdit(DrawItem it) { editId = it.Id; editTemp = false; Selected = it.Id; if (Redraw != null) Redraw(); }

        void Remeasure(DrawItem t)
        {
            var sz = DrawPainter.MeasureText(t.Text, t.Fs);
            t.W = Math.Max(24, sz.Width + 2); t.H = sz.Height;
        }

        public void FinishText()
        {
            if (!Editing) return;
            if (editTemp) { temp = null; editTemp = false; }
            else
            {
                var t = M.Find(editId); editId = 0;
                if (t != null && t.Text.Length == 0) { Begin(); Remove(t); End(); }
            }
            if (Redraw != null) Redraw();
        }

        /// <summary>Esc: ends text typing. False if there was nothing to end (the host then leaves the drawing).</summary>
        public bool Escape() { if (Editing) { FinishText(); return true; } return false; }

        public bool KeyPress(char c)
        {
            if (!Editing || c < ' ' || c == 127) return false;
            TypeText(c.ToString()); return true;
        }

        public void TypeText(string s)
        {
            if (editTemp)
            {
                var t = temp; temp = null; editTemp = false;
                Begin("drawtext"); t.Text = s; Remeasure(t); t.Id = M.NextId(); M.Items.Add(t); editId = t.Id; Selected = t.Id;
                End(); return;
            }
            var it = M.Find(editId); if (it == null) return;
            Begin("drawtext"); it.Text += s; Remeasure(it); End();
        }

        // ================= keys =================

        /// <summary>Keys the canvas takes; the rest go to the note's editor.</summary>
        public bool KeyDown(KeyEventArgs e)
        {
            if (e.Control || e.Alt) return false;
            if (Editing)
            {
                if (e.KeyCode == Keys.Escape) { FinishText(); return true; }
                if (e.KeyCode == Keys.Enter) { TypeText("\n"); return true; }
                if (e.KeyCode == Keys.Back)
                {
                    var it = editTemp ? temp : M.Find(editId);
                    if (it != null && it.Text.Length > 0 && !editTemp)
                    {
                        Begin("drawtext"); it.Text = it.Text.Substring(0, it.Text.Length - 1); Remeasure(it);
                        if (it.Text.Length == 0) { End(); /* stays until finished, so retyping works */ } else End();
                    }
                    return true;
                }
                return e.KeyCode == Keys.Left || e.KeyCode == Keys.Right || e.KeyCode == Keys.Up || e.KeyCode == Keys.Down || e.KeyCode == Keys.Delete;
            }
            var sel = SelectedItem;
            switch (e.KeyCode)
            {
                case Keys.Delete:
                case Keys.Back: if (sel != null) DeleteSelected(); return true;   // never deletes the whole drawing from here
                case Keys.Enter: if (sel != null && sel.Type == "text") { StartTextEdit(sel); return true; } return false;
                case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down:
                    if (sel == null) return false;
                    {
                        float step = e.Shift ? 10 : 1;
                        Nudge(sel, e.KeyCode == Keys.Left ? -step : e.KeyCode == Keys.Right ? step : 0, e.KeyCode == Keys.Up ? -step : e.KeyCode == Keys.Down ? step : 0);
                        return true;
                    }
            }
            return false;
        }

        // ================= toolbar actions =================

        static readonly Color[] Palette =
        {
            Color.FromArgb(220, 38, 38), Color.FromArgb(234, 88, 12), Color.FromArgb(202, 138, 4), Color.FromArgb(22, 163, 74), Color.FromArgb(13, 148, 136),
            Color.FromArgb(37, 99, 235), Color.FromArgb(124, 58, 237), Color.FromArgb(219, 39, 119), Color.FromArgb(107, 114, 128), Color.FromArgb(17, 24, 39), Color.FromArgb(255, 255, 255)
        };
        static readonly string[] PaletteNames = { "Red", "Orange", "Yellow", "Green", "Teal", "Blue", "Purple", "Pink", "Grey", "Black", "White" };

        void BarClick(Btn b)
        {
            if (b.Id.StartsWith("tool:"))
            {
                Tool = (DrawTool)Enum.Parse(typeof(DrawTool), b.Id.Substring(5));
                if (Tool != DrawTool.Select) Selected = 0;
                if (Redraw != null) Redraw();
                return;
            }
            var at = new Point(Area.X + b.R.X, Area.Y + b.R.Bottom + 2);
            switch (b.Id)
            {
                case "front": ToFront(); break;
                case "back": ToBack(); break;
                case "delete": DeleteSelected(); break;
                case "colour": ShowColourMenu(at, false); break;
                case "fill": ShowColourMenu(at, true); break;
                case "width": ShowWidthMenu(at); break;
            }
        }

        void ShowColourMenu(Point at, bool fill)
        {
            if (ShowGrid == null) return;
            var g = new ColourGrid(fill ? "No fill" : "Automatic", Palette, PaletteNames, 6, null);
            var it = SelectedItem;
            string cur = it != null ? (fill ? it.Fill : it.Stroke) : (fill ? FillColour : Colour);
            g.Current = !string.IsNullOrEmpty(cur) && Pal.IsHex(cur) ? (Color?)Pal.Parse(cur, Color.Gray) : null;
            g.Picked += delegate(Color? c)
            {
                if (!c.HasValue) SetStyle(fill ? null : "auto", fill ? "" : null, null);
                else if (fill) SetStyle(null, DrawModel.Hex(c.Value), null); else SetStyle(DrawModel.Hex(c.Value), null, null);
            };
            g.MoreRequested += delegate
            {
                ColourPopup.Dismiss(g);
                var c = PickColour == null ? null : PickColour(); if (!c.HasValue) return;
                if (fill) SetStyle(null, DrawModel.Hex(c.Value), null); else SetStyle(DrawModel.Hex(c.Value), null, null);
            };
            ShowGrid(g, at);
        }

        void ShowWidthMenu(Point at)
        {
            var m = Theme.Menu();
            float cur = SelectedItem != null ? SelectedItem.Sw : Width;
            foreach (var w in new[] { 1f, 2f, 4f, 6f, 10f })
            {
                float ww = w;
                var it = new ToolStripMenuItem(ww + " px   (text " + TextSize(ww) + ")") { Checked = Math.Abs(cur - ww) < 0.01f };
                it.Click += delegate { SetStyle(null, null, ww); };
                m.Items.Add(it);
            }
            if (ShowMenu != null) ShowMenu(m, at);
        }
    }

    static class GraphicsGripExtensions
    {
        /// <summary>The little pill at the bottom of an editing drawing that resizes its height.</summary>
        public static void FillRoundedGrip(this Graphics g, Rectangle r)
        {
            // three short lines, centred in the strip
            using (var p = new Pen(Color.FromArgb(150, 128, 128, 128), 2) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                for (int i = -1; i <= 1; i++) g.DrawLine(p, r.X + r.Width / 2 - 10, r.Y + r.Height / 2 + i * 2.5f, r.X + r.Width / 2 + 10, r.Y + r.Height / 2 + i * 2.5f);
        }
    }
}
